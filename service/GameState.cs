using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Lore;

namespace PoeCompanion.Service;

/// <summary>Point-in-time view of the player's progress for the UI.</summary>
public sealed record StateSnapshot(string Frontier, IReadOnlyList<string> Characters);

/// <summary>A fresh chronicle milestone plus who it belongs to — the seam the Story engine watches.</summary>
public sealed record ChronicleEvent(ChronicleEntry Entry, DetectedCharacter? Character);

/// <summary>
/// Thread-safe home for the <see cref="LoreGate"/> and <see cref="Chronicle"/>. The
/// log watcher feeds events from a background task while WebSocket requests read the
/// frontier / timeline / build prompts concurrently, so every access is serialized
/// under one lock. (LoreGate and Chronicle are intentionally not thread-safe on their
/// own, matching the Python port style.)
/// </summary>
public sealed class GameState(LoreGate gate, Chronicle chronicle, CharacterTracker tracker)
{
    private readonly object _lock = new();
    private readonly List<Action<ChronicleEvent>> _observers = new();
    private string? _charOverride; // manual "I'm on this char" pick from the UI (wins over detection)

    /// <summary>
    /// Register a cheap, non-blocking callback fired once per NEW chronicle milestone (outside the
    /// state lock). The Story engine uses this to enqueue events for narration — the callback MUST
    /// only enqueue and return; it must never do LLM/async work or it would stall the log pipeline.
    /// Call at startup, before events flow.
    /// </summary>
    public void Observe(Action<ChronicleEvent> callback) => _observers.Add(callback);

    public void Feed(LogEvent ev)
    {
        ChronicleEntry? entry;
        DetectedCharacter? current;
        lock (_lock)
        {
            gate.Feed(ev);
            entry = chronicle.Feed(ev);
            tracker.Feed(ev);
            current = tracker.Current;
        }

        // A manual pick wins over log detection (e.g. a fresh char that hasn't leveled yet).
        if (_charOverride is not null) current = tracker.Resolve(_charOverride);

        // Notify observers outside the lock, only when a real milestone was produced.
        if (entry is not null && _observers.Count > 0)
        {
            var msg = new ChronicleEvent(entry, current);
            for (var i = 0; i < _observers.Count; i++) _observers[i](msg);
        }
    }

    /// <summary>
    /// Record a build-change milestone from the GGG API poll (skills/passives/gear diffs). Appends a
    /// "build" entry to the timeline and notifies observers through the SAME seam as log milestones,
    /// so the Story engine folds it in as context. Attributed to the polled character.
    /// </summary>
    public void RecordBuildChange(string character, IReadOnlyList<string> cues, IReadOnlyList<string>? feats = null)
    {
        if (string.IsNullOrWhiteSpace(character)) return;
        var events = new List<ChronicleEvent>();
        lock (_lock)
        {
            var who = tracker.Resolve(character);
            if (cues is { Count: > 0 })
                events.Add(new ChronicleEvent(chronicle.AddBuild(DateTime.Now, string.Join("; ", cues)), who));
            // Feats (quedas de chefe/quests/ascensão via API) viram MARCOS próprios: um evento cada,
            // para o engine narrar uma passagem e a Cronologia listar como feito.
            if (feats is not null)
                foreach (var f in feats)
                    events.Add(new ChronicleEvent(chronicle.AddFeat(DateTime.Now, f), who));
        }
        foreach (var msg in events)
            for (var i = 0; i < _observers.Count; i++) _observers[i](msg);
    }

    /// <summary>All characters we've seen belong to the player (for the manual picker).</summary>
    public IReadOnlyList<DetectedCharacter> KnownCharacters()
    {
        lock (_lock) return tracker.Known();
    }

    /// <summary>Manually pin the current character (null/empty clears it back to auto-detect).</summary>
    public void SetCharacterOverride(string? name)
    {
        lock (_lock) _charOverride = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    public LorePrompt BuildPrompt(string question)
    {
        lock (_lock) return gate.BuildPrompt(question);
    }

    public StateSnapshot Snapshot()
    {
        lock (_lock) return new StateSnapshot(gate.Frontier.Label(), gate.CharactersMet());
    }

    /// <summary>Chronological journey entries for the Lore timeline / Story.</summary>
    public IReadOnlyList<ChronicleEntry> Timeline(int limit = 40)
    {
        lock (_lock) return chronicle.Timeline(limit);
    }

    /// <summary>Kind of the current area (town/hideout/map/…), for the narration segment init.</summary>
    public string? CurrentAreaKind()
    {
        lock (_lock) return chronicle.LastAreaKind;
    }

    /// <summary>Live situational context for the "Agora" strip.</summary>
    public ContextSnapshot Context()
    {
        lock (_lock)
            return new ContextSnapshot(
                chronicle.CurrentLocation, chronicle.RecentDeaths(), chronicle.RecentCharacters());
    }

    /// <summary>The player's current character: the manual pick if set, else the log's best guess.</summary>
    public DetectedCharacter? CurrentCharacter()
    {
        lock (_lock) return _charOverride is not null ? tracker.Resolve(_charOverride) : tracker.Current;
    }
}
