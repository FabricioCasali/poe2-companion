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
    // Domínio de relógio A (parede LOCAL): ev.Ts do Client.txt ≡ DateTime.Now na mesma máquina — alimenta
    // recência (_seenAt, DetectedCharacter.Ts, Known()). NUNCA se compara com o domínio B (UtcNow:
    // _unconfirmedSinceUtc/ApiCurrentAt em GameState, a quarentena/frescor); os dois não são
    // intercambiáveis. Current é last-writer-wins pela ordem do _lock do GameState, não por Ts — sem
    // guard max(Ts) (faria o log, sinal mais preciso, perder pro poll). Ver a INVARIANTE em GameState.
    private readonly Dictionary<string, DateTime> _seenAt = new();
    private string? _lastSaved; // evita reescrever o arquivo quando não mudou

    /// <summary>The player's current character, or null if none seen yet.</summary>
    public DetectedCharacter? Current { get; private set; }

    /// <summary>
    /// Está confirmado que <see cref="Current"/> é o char logado AGORA? Fica falso durante a janela de
    /// relog (após <see cref="MarkUnconfirmed"/>), quando os eventos devem bufferizar em vez de
    /// contaminar a crônica do char anterior. Volta a true no primeiro sinal de identidade: level-up,
    /// morte de char conhecido, ganho de XP na API (<see cref="NoteApiCurrent"/>) ou
    /// <see cref="RestoreLast"/> no boot. Marcar não-confirmado por engano é barato: o buffer drena
    /// pro char certo assim que ele reconfirmar.
    ///
    /// Nasce <b>true</b>: a quarentena é opt-in explícito (só <see cref="MarkUnconfirmed"/>, chamado na
    /// fronteira de relog AO VIVO, a liga). Assim o replay do boot — que nunca marca troca suspeita —
    /// processa tudo na hora, idêntico ao comportamento sem esta feature.
    /// </summary>
    public bool Confirmed { get; private set; } = true;

    /// <summary>
    /// Marca a fronteira de relog: o próximo bloco de eventos fica em quarentena até um sinal de
    /// identidade reconfirmar quem é o char. Chamado pelo caminho AO VIVO ao detectar um vão longo
    /// (provável character select/afk).
    /// </summary>
    public void MarkUnconfirmed() => Confirmed = false;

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
            Confirmed = true; // melhor palpite do boot; sem isso um char maxado nunca drenaria o buffer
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
                Confirmed = true; // só o próprio char loga level-up → sinal inequívoco de "sou eu"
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
                    Confirmed = true; // morte de char conhecido é do próprio jogador → confirma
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
        Confirmed = true; // XP-delta da API é autoritativo sobre quem está em jogo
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
