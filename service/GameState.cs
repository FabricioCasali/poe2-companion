using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Lore;
using PoeCompanion.Service.Narration;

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
public sealed class GameState(LoreGate gate, Chronicle chronicle, CharacterTracker tracker, BossLore? bossLore = null)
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
            // Um level-up de OUTRO personagem = o jogador está jogando esse char agora → solta o pin
            // manual (que pode ser de uma sessão antiga) para a detecção assumir a troca.
            if (ev.Kind == "level_up" && _charOverride is not null && tracker.Current is { } c
                && !string.Equals(c.Name, _charOverride, StringComparison.OrdinalIgnoreCase))
                _charOverride = null;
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
    /// Record a build-change milestone from the GGG API poll. Notifies observers through the SAME seam
    /// as log milestones, so the Story engine narrates/folds them. Framing por decisão do jogador:
    /// <b>campanha</b> → marcos próprios (kind "feat", entram na Cronologia); <b>endgame</b> → cues
    /// leves (kind "build", só dobram na próxima passagem, sem encher a Cronologia em mapas). A queda de
    /// chefe é confirmada pela REST (contador) mas NOMEADA pelo log (beat recente ∈ bosses.json).
    /// </summary>
    public void RecordBuildChange(string character, BuildChanges changes)
    {
        if (string.IsNullOrWhiteSpace(character) || changes is null || !changes.Any) return;
        var events = new List<ChronicleEvent>();
        lock (_lock)
        {
            var who = tracker.Resolve(character);
            var endgame = chronicle.SeenEndgame;

            // Contexto (artes/arma/maestria) → dobra na próxima passagem.
            if (changes.Cues.Count > 0)
                events.Add(new ChronicleEvent(chronicle.AddBuild(DateTime.Now, string.Join("; ", changes.Cues)), who));

            // Ascensão → sempre um MARCO próprio (momento grande, campanha ou não).
            if (changes.Ascension)
                events.Add(new ChronicleEvent(
                    chronicle.AddFeat(DateTime.Now, "atendeu a um chamado maior e trilhou uma nova senda de poder"), who));

            // Quests de recompensa recém-concluídas (decompostas do quest_stats) → MARCOS NOMEADOS: o
            // "Info" da quest é o chefe/objetivo; se for um chefe conhecido, nomeia a queda. Só ocorrem
            // na campanha, então são sempre marcos próprios.
            foreach (var q in changes.Quests)
            {
                var boss = bossLore?.MatchName(q.Info);
                var text = boss is not null
                    ? $"derrotou {boss} e cumpriu a provação de {q.Area}"
                    : $"cumpriu a provação de {q.Area} ({q.Label})";
                events.Add(new ChronicleEvent(chronicle.AddFeat(DateTime.Now, text), who));
            }

            // Contador de chefes (REST): confirma que chefes tombaram; o NOME vem das quests acima ou dos
            // beats do log. Vira cue de contexto (dobra na prosa) — evita headline duplicada e spam em mapas.
            if (changes.BossKills > 0)
                events.Add(new ChronicleEvent(
                    chronicle.AddBuild(DateTime.Now, endgame ? "mais um chefe tombou nas terras selvagens" : "mais um chefe tombou"), who));
        }
        foreach (var msg in events)
            for (var i = 0; i < _observers.Count; i++) _observers[i](msg);
    }

    /// <summary>
    /// O personagem que a API diz ser o atual — sinal autoritativo (não depende de level-up no log).
    /// Só alimenta a detecção; um pick MANUAL explícito continua vencendo (ver <see cref="CurrentCharacter"/>).
    /// </summary>
    public void NoteApiCurrent(string? name, string? cls)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (_lock)
        {
            tracker.NoteApiCurrent(name!.Trim(), cls ?? "", DateTime.Now);
            // A API (ganho de XP) é sinal FORTE de "estou jogando esse char". Se um pin — possivelmente
            // de uma sessão antiga — apontar pra outro, solta-o: o char que ganha XP vence.
            if (_charOverride is not null && !string.Equals(_charOverride, name!.Trim(), StringComparison.OrdinalIgnoreCase))
                _charOverride = null;
        }
    }

    /// <summary>All characters we've seen belong to the player (for the manual picker).</summary>
    public IReadOnlyList<DetectedCharacter> KnownCharacters()
    {
        lock (_lock) return tracker.Known();
    }

    /// <summary>
    /// Pin the current character (null/empty clears it back to auto-detect). <paramref name="manual"/>
    /// distingue um pick EXPLÍCITO do usuário (sempre honrado) de um re-pin automático na conexão: um
    /// re-pin OBSOLETO — o char pinado é menos recente que o char que o log mostra ativo agora — é
    /// ignorado, para não travar a Story num char antigo quando você já começou outro.
    /// </summary>
    public void SetCharacterOverride(string? name, bool manual = true)
    {
        lock (_lock)
        {
            var trimmed = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            if (!manual && trimmed is not null && tracker.Current is { } cur
                && !string.Equals(cur.Name, trimmed, StringComparison.OrdinalIgnoreCase)
                && tracker.Resolve(trimmed).Ts < cur.Ts)
                trimmed = null; // re-pin de char obsoleto → segue a detecção
            _charOverride = trimmed;
        }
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

    /// <summary>Código da área atual (ex.: "G1_1"), para o Guia da área.</summary>
    public string? CurrentAreaCode()
    {
        lock (_lock) return chronicle.LastAreaCode;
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
