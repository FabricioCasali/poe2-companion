using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Lore;

namespace PoeCompanion.Service;

/// <summary>One chronological entry in the player's journey.</summary>
/// <param name="Kind">area | act | endgame | level | death | beat | build</param>
/// <param name="Ts">When it happened (from the log line).</param>
/// <param name="Text">Human-readable summary.</param>
/// <param name="Location">Where the player was at that moment (frontier-style label).</param>
/// <param name="AreaKind">On area transitions only: town | hideout | campaign | map | league | other.
/// The Story engine reads it as a segment control signal (town-group vs field-group).</param>
/// <param name="Uncertain">Atribuição incerta: a entrada foi drenada pela SALVAGUARDA do buffer de
/// quarentena (estouro de cap/tempo sem reconfirmar o char), então o "quem" é só o melhor palpite. A
/// narração pula esses eventos e a Cronologia pode marcá-los. Aditivo — ausente no JSON antigo = false.</param>
public sealed record ChronicleEntry(
    string Kind, DateTime Ts, string Text, string Location, string? AreaKind = null, string? AreaCode = null,
    string? Character = null, bool Uncertain = false);

/// <summary>Compact live context for the "Agora" strip.</summary>
public sealed record ContextSnapshot(
    string Location, int RecentDeaths, IReadOnlyList<string> RecentCharacters);

/// <summary>
/// Accumulates a chronological timeline of the run from log events: act
/// transitions, endgame arrival, level milestones, deaths, and witnessed
/// boss/NPC beats. Feeds the Lore "timeline" now and the Story chronicle later.
///
/// Unlike <see cref="LoreGate"/> (a monotonic spoiler ceiling), this keeps the
/// literal, ordered history and the *current* location (which can move backwards,
/// e.g. porting to town). Not thread-safe on its own — guarded by <see cref="GameState"/>.
/// </summary>
public sealed class Chronicle
{
    private const int DeathWindowMinutes = 10;

    private readonly List<ChronicleEntry> _entries = new();
    private readonly HashSet<(string, string)> _seenBeats = new();

    private string _location = new Frontier().Label();
    private (int act, string diff)? _lastActKey;
    private string? _lastAreaKind;
    private string? _lastAreaCode;
    private string? _curChar; // personagem atual no momento do Feed (atribui cada entrada a um char)
    private bool _uncertain;  // atribuição incerta no Feed atual (drenagem pela salvaguarda) → carimba na entrada
    private bool _seenEndgame;
    private DateTime _latestTs = DateTime.MinValue;

    public string CurrentLocation => _location;

    /// <summary>The kind (town/hideout/map/campaign/…) of the most recent area, or null if none yet.
    /// Lets the narration engine start in the right segment after the replay, so the first
    /// return-to-town narrates instead of being absorbed as segment-init.</summary>
    public string? LastAreaKind => _lastAreaKind;

    /// <summary>Código da área atual (ex.: "G1_1"), para o Guia da área. Null se nenhuma ainda.</summary>
    public string? LastAreaCode => _lastAreaCode;

    /// <summary>Se o jogador já chegou ao endgame (mapas). Molda a intensidade dos marcos do poll:
    /// quedas de chefe/recompensas viram marco na campanha e cue leve no endgame (evita spam em mapas).</summary>
    public bool SeenEndgame => _seenEndgame;

    /// <summary>
    /// Ingest one log event. Returns the chronicle entry it produced (an act transition, endgame
    /// arrival, level milestone, death, or a fresh NPC beat), or null when the event adds nothing
    /// new. The Story narration engine watches this return value to narrate only real milestones.
    /// </summary>
    public ChronicleEntry? Feed(LogEvent ev, string? character = null, bool uncertain = false)
    {
        _curChar = character;
        _uncertain = uncertain;
        if (ev.Ts > _latestTs) _latestTs = ev.Ts;

        switch (ev.Kind)
        {
            case "area":
                return FeedArea(ev);
            case "level_up":
                // Every level now (context for the narration + a full timeline). The engine treats
                // levels as context, so this doesn't add LLM calls.
                var lvl = ev.Get<int>("level");
                return lvl > 0 ? Add("level", ev.Ts, $"Nível {lvl}") : null;
            case "death":
                return Add("death", ev.Ts, "Morreu");
            case "dialogue" when ev.Get<bool>("likely_npc"):
                var speaker = ev.GetString("speaker") ?? "";
                var text = ev.GetString("text") ?? "";
                if (_seenBeats.Add((speaker, text)))
                    return Add("beat", ev.Ts, $"{speaker}: {text}");
                return null;
        }
        return null;
    }

    private ChronicleEntry? FeedArea(LogEvent ev)
    {
        var d = ev.Data;
        var kind = d.GetValueOrDefault("kind") as string ?? "other";
        var diff = d.GetValueOrDefault("difficulty") as string ?? "normal";
        var act = d.GetValueOrDefault("act") as int?;
        var areaLevel = ev.Get<int>("area_level");
        var code = d.GetValueOrDefault("code") as string;
        if (!string.IsNullOrEmpty(code)) _lastAreaCode = code;

        // Literal current location (non-monotonic) for the "Agora" readout.
        _location = new Frontier(diff, act ?? 1, areaLevel, code, kind).Label();

        // Any change in area KIND is a segment boundary the narration engine needs (town↔field).
        // Whichever entry we emit below carries that kind as AreaKind; exactly one per FeedArea.
        var kindChanged = _lastAreaKind != kind;
        _lastAreaKind = kind;

        // Endgame arrival, once.
        if (kind == "map" && !_seenEndgame)
        {
            _seenEndgame = true;
            return Add("endgame", ev.Ts, "Chegou ao endgame (mapas)", kind, code);
        }

        // Act transition (campaign/town areas only).
        if (act is int a && (kind == "campaign" || kind == "town"))
        {
            var key = (a, diff);
            if (_lastActKey != key)
            {
                _lastActKey = key;
                return Add("act", ev.Ts, $"Ato {a} {DiffLabel(diff)}", kind, code);
            }
        }

        // Otherwise, still emit a bare area transition when the kind changed (e.g. map→town,
        // town→map same act, →hideout) so the engine can open/close segments.
        return kindChanged ? Add("area", ev.Ts, $"→ {kind}", kind, code) : null;
    }

    /// <summary>Record a build-change milestone (from the GGG API poll) into the timeline.</summary>
    public ChronicleEntry AddBuild(DateTime ts, string text, string? character) { _curChar = character; _uncertain = false; return Add("build", ts, text); }

    /// <summary>Record a FEAT milestone (boss/quest defeated, ascension — from the GGG API) — its own
    /// beat that triggers a passage and shows on the Cronologia.</summary>
    public ChronicleEntry AddFeat(DateTime ts, string text, string? character) { _curChar = character; _uncertain = false; return Add("feat", ts, text); }

    private ChronicleEntry Add(string kind, DateTime ts, string text, string? areaKind = null, string? areaCode = null)
    {
        var entry = new ChronicleEntry(kind, ts, text, _location, areaKind, areaCode, _curChar, _uncertain);
        _entries.Add(entry);
        return entry;
    }

    private static string DiffLabel(string diff) => diff switch
    {
        "normal" => "Normal",
        "cruel" => "Cruel",
        _ => diff,
    };

    /// <summary>The most recent <paramref name="limit"/> entries, oldest first. Com
    /// <paramref name="character"/>, só as entradas atribuídas àquele personagem (recap/Cronologia
    /// não misturam a jornada de outros chars).</summary>
    public IReadOnlyList<ChronicleEntry> Timeline(int limit = 40, string? character = null)
    {
        List<ChronicleEntry> src = string.IsNullOrWhiteSpace(character)
            ? _entries
            : _entries.Where(e => string.Equals(e.Character, character, StringComparison.OrdinalIgnoreCase)).ToList();
        return src.Count <= limit ? src.ToList() : src.GetRange(src.Count - limit, limit);
    }

    /// <summary>Deaths within the last few log-minutes of the latest event (do char, se informado).</summary>
    public int RecentDeaths(string? character = null)
    {
        // No events fed yet (cold-start race: a client asks for context before the initial
        // replay lands) → _latestTs is still MinValue and subtracting the window would overflow.
        if (_latestTs == DateTime.MinValue) return 0;
        var cutoff = _latestTs.AddMinutes(-DeathWindowMinutes);
        return _entries.Count(e => e.Kind == "death" && e.Ts >= cutoff
            && (character is null || string.Equals(e.Character, character, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Distinct NPC/boss speakers most recently witnessed, newest first (do char, se informado).</summary>
    public IReadOnlyList<string> RecentCharacters(int n = 5, string? character = null)
    {
        var seen = new HashSet<string>();
        var result = new List<string>();
        for (var i = _entries.Count - 1; i >= 0 && result.Count < n; i--)
        {
            if (_entries[i].Kind != "beat") continue;
            if (character is not null && !string.Equals(_entries[i].Character, character, StringComparison.OrdinalIgnoreCase)) continue;
            var speaker = _entries[i].Text.Split(':', 2)[0];
            if (seen.Add(speaker)) result.Add(speaker);
        }
        return result;
    }
}
