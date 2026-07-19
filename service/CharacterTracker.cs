using PoeCompanion.Service.Logging;

namespace PoeCompanion.Service;

/// <summary>The player's own character, detected from the log.</summary>
public sealed record DetectedCharacter(string Name, string Class, DateTime Ts);

/// <summary>
/// Detects which character the player is on, from the Client.txt event stream.
///
/// The log has no "current character" record (PoE2 keeps that server-side), but it
/// leaks the name through two events the parser already produces:
///   • <c>level_up</c> — carries <c>char</c> + <c>cls</c>. Only the player's OWN
///     character logs level-ups, so these are unambiguous "mine" signals.
///   • <c>death</c> — carries <c>char</c>, but party members' deaths log too. We only
///     trust a death whose name we've already seen level up (∈ <see cref="_knownMine"/>).
///
/// <see cref="Current"/> is the most recent such signal. It can go stale (a maxed
/// character that doesn't level or die emits nothing this session), so callers should
/// treat it as a best guess and allow an override. Not thread-safe on its own — guarded
/// by <see cref="GameState"/>, matching <see cref="LoreGate"/>/<see cref="Chronicle"/>.
/// </summary>
public sealed class CharacterTracker(string? lastCharPath = null)
{
    // char name -> class, learned from level-up lines (the player's own characters).
    private readonly Dictionary<string, string> _knownMine = new();
    // char name -> last time we saw it level up or die (to order the picker by recency).
    private readonly Dictionary<string, DateTime> _seenAt = new();
    private string? _lastSaved; // evita reescrever o arquivo quando não mudou

    /// <summary>The player's current character, or null if none seen yet.</summary>
    public DetectedCharacter? Current { get; private set; }

    private sealed record LastChar(string Name, string Cls);

    /// <summary>
    /// Restaura o ÚLTIMO personagem jogado (persistido pela detecção por XP) como o char atual —
    /// chamado após o replay do log. Sem isso, o boot cairia no char do último level-up (que pode não
    /// ser quem você está jogando: um char de campanha às vezes nunca loga level-up mais recente que
    /// um char de endgame). A detecção ao vivo (level-up/XP) assume a partir daí.
    /// </summary>
    public void RestoreLast()
    {
        if (string.IsNullOrWhiteSpace(lastCharPath) || !File.Exists(lastCharPath)) return;
        try
        {
            var last = System.Text.Json.JsonSerializer.Deserialize<LastChar>(File.ReadAllText(lastCharPath));
            if (last is null || string.IsNullOrWhiteSpace(last.Name)) return;
            _knownMine[last.Name] = last.Cls;
            _seenAt[last.Name] = DateTime.Now;
            Current = new DetectedCharacter(last.Name, last.Cls, DateTime.Now);
            _lastSaved = last.Name;
        }
        catch { /* corrupt/missing → ignora */ }
    }

    private void SaveLast(string name, string cls)
    {
        if (string.IsNullOrWhiteSpace(lastCharPath) || string.Equals(name, _lastSaved, StringComparison.OrdinalIgnoreCase)) return;
        _lastSaved = name;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lastCharPath)!);
            File.WriteAllText(lastCharPath, System.Text.Json.JsonSerializer.Serialize(new LastChar(name, cls)));
        }
        catch { /* best-effort */ }
    }

    public void Feed(LogEvent ev)
    {
        switch (ev.Kind)
        {
            case "level_up":
            {
                var name = ev.GetString("char");
                if (string.IsNullOrEmpty(name)) return;
                var cls = ev.GetString("cls") ?? _knownMine.GetValueOrDefault(name) ?? "";
                _knownMine[name] = cls;
                _seenAt[name] = ev.Ts;
                Current = new DetectedCharacter(name, cls, ev.Ts);
                break;
            }
            case "death":
            {
                var name = ev.GetString("char");
                // A death only identifies the player if we've seen this name level up —
                // otherwise it's likely a party member.
                if (!string.IsNullOrEmpty(name) && _knownMine.TryGetValue(name, out var cls))
                {
                    _seenAt[name] = ev.Ts;
                    Current = new DetectedCharacter(name, cls, ev.Ts);
                }
                break;
            }
        }
    }

    /// <summary>
    /// Registra o personagem que a API marca como ATUAL (selecionado/em jogo). Autoritativo: não
    /// depende de um level-up recente no log — resolve o caso de você jogar um char cujo último
    /// level-up é mais antigo que o de outro (ex.: um char de campanha vs. um de endgame).
    /// </summary>
    public void NoteApiCurrent(string name, string cls, DateTime ts)
    {
        if (string.IsNullOrEmpty(name)) return;
        _knownMine[name] = string.IsNullOrEmpty(cls) ? _knownMine.GetValueOrDefault(name) ?? "" : cls;
        _seenAt[name] = ts;
        Current = new DetectedCharacter(name, _knownMine[name], ts);
        SaveLast(name, _knownMine[name]); // persiste o "último jogado" p/ restaurar no próximo boot
    }

    /// <summary>Every character we've seen belong to the player, most-recently-active first.</summary>
    public IReadOnlyList<DetectedCharacter> Known() =>
        _knownMine
            .Select(kv => new DetectedCharacter(kv.Key, kv.Value, _seenAt.GetValueOrDefault(kv.Key)))
            .OrderByDescending(c => c.Ts)
            .ToList();

    /// <summary>Resolve a name to a known character (with its class), or a bare one if unseen.</summary>
    public DetectedCharacter Resolve(string name) =>
        _knownMine.TryGetValue(name, out var cls)
            ? new DetectedCharacter(name, cls, _seenAt.GetValueOrDefault(name))
            : new DetectedCharacter(name, "", DateTime.MinValue);
}
