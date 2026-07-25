using System.Text.RegularExpressions;
using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Lore;
using PoeCompanion.Service.Narration;
using PoeCompanion.Service.Scars;
using PoeCompanion.Service.Stats;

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
public sealed class GameState(
    LoreGate gate, Chronicle chronicle, CharacterTracker tracker, BossLore? bossLore = null, ScarBook? scars = null,
    WorldAreas? worldAreas = null, StatsStore? stats = null, ILogger<GameState>? logger = null)
{
    private readonly object _lock = new();
    private readonly List<Action<ChronicleEvent>> _observers = new();
    // Sem pin manual: o personagem atual é SEMPRE o detectado (o que está logado/jogando), via
    // level-up no log e ganho de XP na API. Isso evita misturar a jornada de chars diferentes.

    // Quarentena de atribuição: durante uma troca de char suspeita (relog sem level-up), os eventos
    // ficam aqui até um sinal de identidade reconfirmar quem é o char, e então drenam pra ele (FIFO).
    // Marcar não-confirmado por engano é grátis — o buffer drena pro MESMO char ao reconfirmar.
    //
    // INVARIANTE — dois domínios de relógio que NUNCA se comparam entre si (ver também CharacterTracker):
    //   • Domínio A (relógio de parede LOCAL): ev.Ts do Client.txt ≡ DateTime.Now na mesma máquina.
    //     Alimenta recência (_pendingSince aqui; _seenAt/DetectedCharacter.Ts/Known() no tracker).
    //   • Domínio B (UtcNow): _unconfirmedSinceUtc aqui / ApiCurrentAt (observedAtUtc no NoteApiCurrent) —
    //     é a quarentena/frescor, comparado só contra outro UtcNow.
    // Os dois domínios NÃO são intercambiáveis (fusos/DST divergem). Current é last-writer-wins pela ordem
    // do _lock, NÃO por Ts — não introduzir guard max(Ts), que faria o log (sinal mais preciso) perder
    // sistematicamente pro poll. Campos do domínio B carregam o sufixo Utc.
    private readonly List<LogEvent> _pending = new();
    private DateTime _pendingSince;                                      // Ts do mais antigo em quarentena (domínio A)
    private DateTime _unconfirmedSinceUtc;                               // quando a quarentena atual ligou (domínio B, UTC) — gate de frescor do ApiCurrent
    private const int PendingCap = 200;                                  // teto de eventos (char maxado)
    private static readonly TimeSpan PendingMaxAge = TimeSpan.FromMinutes(3); // teto de tempo (backstop real)

    /// <summary>
    /// Register a cheap, non-blocking callback fired once per NEW chronicle milestone (outside the
    /// state lock). The Story engine uses this to enqueue events for narration — the callback MUST
    /// only enqueue and return; it must never do LLM/async work or it would stall the log pipeline.
    /// Call at startup, before events flow.
    /// </summary>
    public void Observe(Action<ChronicleEvent> callback) => _observers.Add(callback);

    public void Feed(LogEvent ev)
    {
        var notify = new List<(ChronicleEntry entry, DetectedCharacter? who)>();
        lock (_lock)
        {
            tracker.Feed(ev); // pode reconfirmar o char via level-up/morte conhecida

            if (!tracker.Confirmed)
            {
                // Troca de char suspeita: quem é o char ainda é incerto → põe em quarentena em vez de
                // contaminar a crônica do char anterior. Drena pro char certo ao reconfirmar.
                if (_pending.Count == 0) _pendingSince = ev.Ts;
                _pending.Add(ev);

                // Salvaguarda contra buffer infinito (char maxado que não sobe XP nem level): ao passar do
                // teto de eventos OU de tempo, drena pro Current atual (melhor palpite) pra não perder nada.
                var tooOld = ev.Ts != default && _pendingSince != default && ev.Ts - _pendingSince > PendingMaxAge;
                if (_pending.Count >= PendingCap || tooOld)
                {
                    logger?.LogWarning(
                        "Buffer de atribuição estourou ({Count} eventos, mais antigo há {Age}) sem reconfirmar o " +
                        "char — drenando pro palpite atual '{Char}'.", _pending.Count,
                        _pendingSince == default ? TimeSpan.Zero : ev.Ts - _pendingSince, tracker.Current?.Name);
                    // Palpite, não confirmação: marca INCERTO. A narração pula esses eventos e a
                    // cicatriz não é forjada (não colamos uma morte no char errado). O playtime ainda credita.
                    DrainPending(notify, uncertain: true);
                }
            }
            else
            {
                // Confirmado: os eventos em quarentena entram ANTES (FIFO, com o char agora confirmado),
                // e só então o evento corrente é processado.
                DrainPending(notify);
                var r = Apply(ev);
                if (r.entry is not null) notify.Add((r.entry, r.who));
            }
        }

        Notify(notify); // fora do lock
    }

    /// <summary>
    /// Aplica um evento à fronteira de lore, à Cronologia, ao tempo de jogo e às cicatrizes, atribuindo
    /// tudo ao <see cref="CharacterTracker.Current"/> — o char detectado. Chamado sob o lock, tanto no
    /// evento corrente quanto ao drenar a quarentena. Retorna o marco produzido (se houver) + o char.
    /// </summary>
    private (ChronicleEntry? entry, DetectedCharacter? who) Apply(LogEvent ev, bool uncertain = false)
    {
        var current = tracker.Current;
        gate.Feed(ev, current?.Name);
        var entry = chronicle.Feed(ev, current?.Name, uncertain);

        // Tempo de jogo: cada evento é um tique de atividade do char atual → janelas de sessão. Credita
        // mesmo incerto: quem está jogando gastou o tempo (o "quem" pode escorregar, o playtime não).
        if (stats is not null && current is not null && ev.Ts != default)
            stats.RecordActivity(current.Name, ev.Ts);

        // Cicatrizes: cada morte pode forjar um traço permanente. O log só diz "X morreu", então o
        // algoz é inferido por proximidade — o último chefe conhecido cuja fala foi capturada perto
        // daqui. Idempotente contra o replay (ScarBook guarda o Ts da última morte contada). Atribuição
        // INCERTA (drenagem pela salvaguarda) PULA a cicatriz — não gravamos uma morte permanente no palpite.
        if (!uncertain && scars is not null && ev.Kind == "death" && current is not null)
        {
            var boss = bossLore?.FirstKnown(chronicle.RecentCharacters(4, current.Name));
            var code = chronicle.LastAreaCode;
            scars.OnDeath(new DeathContext(
                current.Name, gate.FrontierLabelFor(current.Name),
                code, AreaDisplayName(code, chronicle.CurrentLocation), boss, ev.Ts));
        }
        return (entry, current);
    }

    /// <summary>Drena a quarentena em ordem (FIFO) pelo caminho normal, acumulando os marcos a notificar.
    /// Chamado sob o lock.</summary>
    private void DrainPending(List<(ChronicleEntry entry, DetectedCharacter? who)> notify, bool uncertain = false)
    {
        if (_pending.Count == 0) return;
        foreach (var pev in _pending)
        {
            var r = Apply(pev, uncertain);
            if (r.entry is not null) notify.Add((r.entry, r.who));
        }
        _pending.Clear();
        _pendingSince = default;
    }

    /// <summary>Dispara os observers (fora do lock) para cada marco novo produzido.</summary>
    private void Notify(IReadOnlyList<(ChronicleEntry entry, DetectedCharacter? who)> items)
    {
        if (_observers.Count == 0) return;
        for (var j = 0; j < items.Count; j++)
        {
            var msg = new ChronicleEvent(items[j].entry, items[j].who);
            for (var i = 0; i < _observers.Count; i++) _observers[i](msg);
        }
    }

    /// <summary>
    /// Suspeita de troca de char (vão longo desde o último evento ao vivo → provável character
    /// select/afk): põe a atribuição em quarentena até um sinal de identidade reconfirmar. Marcar por
    /// engano é grátis — o buffer drena pro MESMO char ao reconfirmar (level-up, morte conhecida ou XP).
    /// </summary>
    public void MarkSwitchSuspected()
    {
        lock (_lock)
        {
            _unconfirmedSinceUtc = DateTime.UtcNow;
            tracker.MarkUnconfirmed();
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
                // Arco de redenção: se este chefe já foi sua nêmese, a cicatriz vira "Vingança Consumada".
                if (boss is not null) scars?.OnBossKilled(character, boss);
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
    public void NoteApiCurrent(string? name, string? cls, DateTime? observedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var notify = new List<(ChronicleEntry entry, DetectedCharacter? who)>();
        lock (_lock)
        {
            // Dentro da quarentena, só um dado de API COMPROVADAMENTE fresco (observado depois que a suspeita
            // ligou) pode reconfirmar/drenar. ApiCurrent é sticky — pode apontar o char ANTERIOR por minutos
            // após um relog; reconfirmar com ele contamina a crônica/stats/cicatrizes do char velho (BUG-0002).
            if (!tracker.Confirmed && (observedAtUtc is null || observedAtUtc.Value <= _unconfirmedSinceUtc))
                return; // stale → mantém a quarentena; espera sinal fresco (level-up/morte/XP novo) ou a salvaguarda
            tracker.NoteApiCurrent(name!.Trim(), cls ?? "", DateTime.Now); // confirma o char
            DrainPending(notify); // eventos em quarentena drenam pro char que a API confirmou
        }
        Notify(notify); // fora do lock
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
        lock (_lock)
        {
            var name = tracker.Current?.Name;
            var prompt = gate.BuildPrompt(question, name);
            // Cicatrizes colorem a voz do Lore: mais uma seção no contexto (dentro da mesma fronteira).
            var block = scars?.LoreBlock(name);
            return string.IsNullOrEmpty(block) ? prompt : prompt with { Context = prompt.Context + "\n\n" + block };
        }
    }

    /// <summary>Viés de coaching das cicatrizes para o Assist (padrões de morte). "" se não houver.
    /// Aceita override de personagem (o Assist permite escolher outro char no dropdown).</summary>
    public string ScarAssistBlock(string? character)
    {
        lock (_lock) return scars?.AssistBlock(character) ?? "";
    }

    /// <summary>As cicatrizes de um personagem (para a UI/Agora). Char atual se <paramref name="character"/> vazio.</summary>
    public IReadOnlyList<Scar> ScarsFor(string? character = null)
    {
        lock (_lock) return scars?.For(string.IsNullOrWhiteSpace(character) ? tracker.Current?.Name : character) ?? Array.Empty<Scar>();
    }

    /// <summary>Registra uma amostra de XP (do poll da API) para o coletor de estatísticas.</summary>
    public void RecordXpSample(string character, long xp, int level, DateTime ts) => stats?.RecordXp(character, xp, level, ts);

    /// <summary>Estatísticas (tempo de jogo, XP/hora) de um personagem. Char atual se vazio.</summary>
    public StatsSummary StatsFor(string? character = null)
    {
        lock (_lock)
        {
            var who = string.IsNullOrWhiteSpace(character) ? tracker.Current?.Name : character;
            return stats?.Summary(who) ?? new StatsSummary(who ?? "", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }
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
        lock (_lock)
        {
            var entries = chronicle.Timeline(limit, character);
            // Todo exilado tem um começo: o cadafalso. Semeia um item de ORIGEM por personagem para a
            // Cronologia nunca nascer vazia (um char de endgame cujos level-ups já saíram da janela do
            // Client.txt não tem marco 'act' no replay). Os marcos reais do log se acumulam a partir dele.
            // A timeline global (sem char, usada pelo Lore) fica literal — sem semear.
            if (string.IsNullOrWhiteSpace(character) || entries.Any(e => e.Kind == "origin"))
                return entries;
            var seeded = new List<ChronicleEntry>(entries.Count + 1) { OriginEntry(character!) };
            seeded.AddRange(entries);
            return seeded;
        }
    }

    /// <summary>O item de origem da saga: o cadafalso onde todo exilado começa. Ts mínimo → encabeça a
    /// Cronologia e ancora o Ato 1; os marcos reais vêm depois. Sem spoiler (é o início canônico do jogo).</summary>
    private static ChronicleEntry OriginEntry(string character) =>
        new("origin", DateTime.MinValue, "No cadafalso, o laço se rompeu — e a jornada começou.",
            "Ato 1 Normal", null, null, character);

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

    /// <summary>Nome legível da área para exibir na cicatriz (ex.: "Ogham Manor", "Vaal Factory") em vez
    /// do rótulo genérico "Ato 1 Normal (área nível 15)". Campanha vem do <see cref="WorldAreas"/>;
    /// mapas (sem nome curado) são embelezados do próprio código; senão, cai no rótulo de fronteira.</summary>
    private string AreaDisplayName(string? code, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            var name = worldAreas?.Guide(code)?.Name;
            if (!string.IsNullOrWhiteSpace(name)) return name!;
            if (code!.StartsWith("Map", StringComparison.Ordinal)) return PrettifyCode(code[3..]);
        }
        return fallback;
    }

    /// <summary>"UniqueReactor_03" → "Unique Reactor"; "VaalFactory" → "Vaal Factory"; "Woodland" → "Woodland".</summary>
    private static string PrettifyCode(string s)
    {
        s = Regex.Replace(s, @"_\d+$", "");                    // tira o sufixo de instância (_03)
        s = s.Replace('_', ' ');
        s = Regex.Replace(s, @"(?<=[a-z0-9])(?=[A-Z])", " ");  // camelCase → espaços
        return s.Trim();
    }
}
