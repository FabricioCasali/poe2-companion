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
    // Sem pin manual: o personagem atual é SEMPRE o detectado (o que está logado/jogando), via
    // level-up no log e ganho de XP na API. Isso evita misturar a jornada de chars diferentes.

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
            tracker.Feed(ev);
            // O char atual é o detectado. Atribui a fronteira de lore E a entrada da timeline a ele,
            // para o gate de spoiler, o recap e a Cronologia não misturarem jornadas de chars diferentes.
            current = tracker.Current;
            gate.Feed(ev, current?.Name);
            entry = chronicle.Feed(ev, current?.Name);
        }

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
                events.Add(new ChronicleEvent(chronicle.AddBuild(DateTime.Now, string.Join("; ", changes.Cues), character), who));

            // Ascensão → sempre um MARCO próprio (momento grande, campanha ou não).
            if (changes.Ascension)
                events.Add(new ChronicleEvent(
                    chronicle.AddFeat(DateTime.Now, "atendeu a um chamado maior e trilhou uma nova senda de poder", character), who));

            // Quests de recompensa recém-concluídas (decompostas do quest_stats) → MARCOS NOMEADOS: o
            // "Info" da quest é o chefe/objetivo; se for um chefe conhecido, nomeia a queda. Só ocorrem
            // na campanha, então são sempre marcos próprios.
            foreach (var q in changes.Quests)
            {
                var boss = bossLore?.MatchName(q.Info);
                var text = boss is not null
                    ? $"derrotou {boss} e cumpriu a provação de {q.Area}"
                    : $"cumpriu a provação de {q.Area} ({q.Label})";
                events.Add(new ChronicleEvent(chronicle.AddFeat(DateTime.Now, text, character), who));
            }

            // Contador de chefes (REST): confirma que chefes tombaram; o NOME vem das quests acima ou dos
            // beats do log. Vira cue de contexto (dobra na prosa) — evita headline duplicada e spam em mapas.
            if (changes.BossKills > 0)
                events.Add(new ChronicleEvent(
                    chronicle.AddBuild(DateTime.Now, endgame ? "mais um chefe tombou nas terras selvagens" : "mais um chefe tombou", character), who));
        }
        foreach (var msg in events)
            for (var i = 0; i < _observers.Count; i++) _observers[i](msg);
    }

    /// <summary>O personagem que a API indica estar em jogo (ganho de XP), autoritativo e independente
    /// de level-up no log. Alimenta a detecção — que é a única fonte do char atual.</summary>
    public void NoteApiCurrent(string? name, string? cls)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (_lock) tracker.NoteApiCurrent(name!.Trim(), cls ?? "", DateTime.Now);
    }

    /// <summary>Restaura o último personagem jogado como o char atual (chamado após o replay do log).</summary>
    public void RestoreLastCharacter()
    {
        lock (_lock) tracker.RestoreLast();
    }

    /// <summary>All characters we've seen belong to the player (for the picker list).</summary>
    public IReadOnlyList<DetectedCharacter> KnownCharacters()
    {
        lock (_lock) return tracker.Known();
    }

    public LorePrompt BuildPrompt(string question)
    {
        lock (_lock) return gate.BuildPrompt(question, tracker.Current?.Name);
    }

    public StateSnapshot Snapshot()
    {
        lock (_lock)
        {
            var cur = tracker.Current?.Name;
            return new StateSnapshot(gate.FrontierLabelFor(cur), gate.CharactersMetFor(cur));
        }
    }

    /// <summary>Chronological journey entries. Com <paramref name="character"/>, só os daquele char
    /// (recap/Cronologia por personagem); sem, a timeline global (Lore).</summary>
    public IReadOnlyList<ChronicleEntry> Timeline(int limit = 40, string? character = null)
    {
        lock (_lock) return chronicle.Timeline(limit, character);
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
        {
            var cur = tracker.Current?.Name;
            return new ContextSnapshot(
                chronicle.CurrentLocation, chronicle.RecentDeaths(cur), chronicle.RecentCharacters(5, cur));
        }
    }

    /// <summary>The player's current character — always the detected one (log level-up + API XP gain).</summary>
    public DetectedCharacter? CurrentCharacter()
    {
        lock (_lock) return tracker.Current;
    }
}
