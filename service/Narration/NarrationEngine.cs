using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using PoeCompanion.Service.Assist;
using PoeCompanion.Service.Llm;

namespace PoeCompanion.Service.Narration;

/// <summary>The MCP-less assist provider dedicated to narration (distinct DI type from coaching).</summary>
public sealed record NarrationProvider(IAssistProvider Inner);

/// <summary>
/// Turns the live stream of chronicle milestones into a written saga, pushed to the overlay as it
/// happens — but paced by a SEGMENT/EXCURSION state machine rather than a time debounce, so passages
/// are cohesive and LLM calls are few:
///
/// • In a <b>town/hideout</b> segment, all interactions accumulate and narrate as ONE passage when the
///   player leaves the town.
/// • In a <b>field</b> segment (map/campaign/dungeon), the passage fires on a <b>death</b> (major event)
///   and on <b>returning to a town</b> (the excursion's end — the proxy for "finished the content",
///   since boss-kills and quest-completions are NOT in the log). Dialogues/kills are context, not
///   triggers.
/// • On returning to town, a throttled GGG API poll is nudged; its build-change + completed-quest cues
///   (which arrive async) are folded into that return passage within a short grace window.
///
/// Preserved from before: GoLive/replay guard, recency filter, per-char tone HOLD + onboarding,
/// session-resume continuous voice, character-switch, ChronicleStore append, NarrationHub push.
/// </summary>
public sealed class NarrationEngine(
    NarrationProvider provider,
    NarrationGate gate,
    NarrationSessions sessions,
    NarrationPrefs prefs,
    NpcLore npcLore,
    WorldLore worldLore,
    BossLore bossLore,
    BuildSnapshotStore builds,
    VisitedAreasStore visited,
    ChronicleStore store,
    NarrationHub hub,
    ReturnToTownSignal returnToTown,
    NarrationCheckpoint checkpoint,
    GameState state,
    IOptions<CompanionOptions> options,
    ILogger<NarrationEngine> logger) : BackgroundService
{
    private const int RecencyMinutes = 30;      // events older than this vs. wall-clock are backlog
    private const int ReturnGraceSeconds = 8;   // wait this long on return-to-town for the async poll cues
    private const int CatchupMaxEvents = 200;   // teto da cauda não-sincronizada recuperada no boot
    private const int CatchupMaxAgeMinutes = 180; // além disso não é "gap de restart" — não recupera

    private enum SegKind { Town, Field }

    private readonly CompanionOptions _opts = options.Value;
    private readonly Channel<NMsg> _channel =
        Channel.CreateUnbounded<NMsg>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private volatile bool _live;

    // Buffer state — only ever touched by the single consumer loop, so no locking needed.
    private readonly List<string> _townBuf = new();       // interactions gathered in a town/hideout
    private readonly List<string> _fieldBuf = new();       // context gathered out in the world
    private readonly List<string> _pendingBuildCues = new(); // build/quest cues from the poll (context)
    private readonly HashSet<string> _bufSpeakers = new();
    private readonly HashSet<string> _prompted = new();
    private SegKind _seg = SegKind.Field;
    private bool _segInit;
    private string? _bufChar, _bufCls, _bufLocation;
    private string? _bufAreaCode; // código da última área de CAMPO (mapa) da excursão, p/ o flavor do lugar
    private DateTime _returnDeadlineUtc = DateTime.MaxValue; // != Max while a return passage awaits the poll
    private DateTime _lastFlushUtc = DateTime.MinValue;

    // Recuperação pós-restart: a cauda de eventos com ts > checkpoint que ainda não virou passagem.
    private readonly DateTime _checkpointTs = checkpoint.Get(); // carregado no boot (antes de qualquer evento)
    private readonly List<ChronicleEvent> _catchup = new();
    private bool _catchingUp;                                   // durante a re-injeção: acumula, NÃO chama a LLM
    private DateTime _lastLiveTs = DateTime.MinValue;           // ts do último evento roteado (vira o novo checkpoint ao salvar)

    // ---- producer-side entry points (thread-safe) ----

    /// <summary>Registered as a <see cref="GameState"/> observer — cheap enqueue only.</summary>
    public void Enqueue(ChronicleEvent ev)
    {
        // Atribuição incerta (drenagem pela salvaguarda do buffer): o "quem" é só palpite — não deixamos
        // um evento incerto virar prosa canônica no char errado. Pula no seam do enqueue, antes da máquina
        // de segmentos, para não perturbar o estado do consumidor.
        if (ev.Entry.Uncertain) return;
        _channel.Writer.TryWrite(new EvMsg(ev));
    }

    /// <summary>Called after the initial replay. Enfileira um marcador que o consumidor processa
    /// EM ORDEM, depois de já ter visto todos os eventos do replay (e coletado a cauda não-sincronizada).
    /// Não drena mais o canal: os eventos do replay são processados (coletados/descartados) até aqui.</summary>
    public void GoLive() => _channel.Writer.TryWrite(new GoLiveMsg());

    /// <summary>The player finished onboarding a character (tone + origin) — save it and release the hold.</summary>
    public void OnOnboard(string character, string tone, string? background)
    {
        if (string.IsNullOrWhiteSpace(character) || string.IsNullOrWhiteSpace(tone)) return;
        prefs.Set(character, tone, background);
        _channel.Writer.TryWrite(new ToneMsg(character));
    }

    // ---- consumer loop ----

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var reader = _channel.Reader;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_returnDeadlineUtc == DateTime.MaxValue)
                {
                    // No pending return: just block for the next event.
                    await HandleAsync(await reader.ReadAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                    continue;
                }

                // A return passage is pending: wait for more cues OR the grace deadline, whichever first.
                var remaining = _returnDeadlineUtc - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) { await FlushReturnAsync(ct).ConfigureAwait(false); continue; }

                using var grace = CancellationTokenSource.CreateLinkedTokenSource(ct);
                grace.CancelAfter(remaining);
                try
                {
                    await HandleAsync(await reader.ReadAsync(grace.Token).ConfigureAwait(false), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await FlushReturnAsync(ct).ConfigureAwait(false); // grace elapsed → close the return passage
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Erro no loop de narração; seguindo.");
                _townBuf.Clear(); _fieldBuf.Clear(); _pendingBuildCues.Clear(); _bufSpeakers.Clear();
                _returnDeadlineUtc = DateTime.MaxValue;
            }
        }
    }

    private List<string> ActiveBuf => _seg == SegKind.Town ? _townBuf : _fieldBuf;
    private static SegKind KindOf(string? areaKind) => areaKind is "town" or "hideout" ? SegKind.Town : SegKind.Field;

    private async Task HandleAsync(NMsg msg, CancellationToken ct)
    {
        switch (msg)
        {
            case ToneMsg(var character):
                _bufChar ??= character;
                // Onboarding concluído → libera a passagem que estava retida. Só força se houver
                // conteúdo acumulado; senão o forceFirst gravaria uma passagem vazia ("segue sua jornada").
                if (_bufChar == character)
                    await FlushAsync(ActiveBuf, SegTag(_seg), forceFirst: ActiveBuf.Count > 0, applyFloor: false, ct).ConfigureAwait(false);
                return;

            case EvMsg(var ev):
                if (!_live)
                {
                    // Ainda em replay: recupera só a CAUDA não-sincronizada (ts > checkpoint, recente, com char)
                    // para republicar na próxima sync. 1º boot (sem checkpoint) → não recupera nada.
                    if (_checkpointTs > DateTime.MinValue
                        && ev.Entry.Ts > _checkpointTs
                        && ev.Entry.Ts >= DateTime.Now.AddMinutes(-CatchupMaxAgeMinutes)
                        && !string.IsNullOrWhiteSpace(ev.Character?.Name))
                    {
                        _catchup.Add(ev);
                        if (_catchup.Count > CatchupMaxEvents) _catchup.RemoveRange(0, _catchup.Count - CatchupMaxEvents);
                    }
                    return;                                                           // pre-live / replay
                }
                // Durante a recuperação (catchup) NÃO derruba eventos "velhos" — é justamente o que republicamos.
                if (!_catchingUp && ev.Entry.Ts < DateTime.Now.AddMinutes(-RecencyMinutes))
                {
                    logger.LogInformation("[diag] narração drop STALE: {Kind} ts={Ts:HH:mm:ss} agora={Now:HH:mm:ss}", ev.Entry.Kind, ev.Entry.Ts, DateTime.Now);
                    return;                                                           // stale backlog → drop
                }
                var name = ev.Character?.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    logger.LogInformation("[diag] narração drop SEM PERSONAGEM: {Kind} '{Text}'", ev.Entry.Kind, ev.Entry.Text);
                    return;                                                           // nobody to attribute to
                }
                logger.LogDebug("[diag] narração evento: {Kind} char='{Char}' seg={Seg} loc='{Loc}'", ev.Entry.Kind, name, _seg, ev.Entry.Location);

                // Character switch: close out the old character's passages first.
                if (_bufChar is not null && _bufChar != name)
                {
                    if (_returnDeadlineUtc != DateTime.MaxValue) await FlushReturnAsync(ct).ConfigureAwait(false);
                    await FlushAsync(_townBuf, "town", false, false, ct).ConfigureAwait(false);
                    await FlushAsync(_fieldBuf, "field", false, false, ct).ConfigureAwait(false);
                }
                _bufChar = name;
                _bufCls = ev.Character?.Class;
                _bufLocation = ev.Entry.Location;
                // guarda o código do mapa em exploração (não sobrescreve com cidade/hideout), p/ o flavor
                if (!string.IsNullOrEmpty(ev.Entry.AreaCode) && ev.Entry.AreaKind is not ("town" or "hideout"))
                {
                    _bufAreaCode = ev.Entry.AreaCode;
                    // 1ª chegada a um lugar notável (curado em areas.json) → cue de chegada na passagem.
                    // Persistido por personagem (VisitedAreasStore): não re-anuncia após reinício.
                    if (worldLore.HasArea(ev.Entry.AreaCode) && !string.IsNullOrWhiteSpace(name)
                        && visited.MarkVisited(name!, ev.Entry.AreaCode!))
                        AddCue($"Pela primeira vez, adentrou {worldLore.AreaName(ev.Entry.AreaCode!)}.");
                }

                // New character with no tone yet → ask once; passages HOLD until onboarding.
                if (prefs.Get(name) is null && _prompted.Add(name))
                    await hub.PublishAsync(new { type = "story-new-character", character = name, cls = _bufCls ?? "" }, ct)
                        .ConfigureAwait(false);

                _lastLiveTs = ev.Entry.Ts; // avança o candidato a novo checkpoint (persistido ao salvar a passagem)
                await RouteAsync(ev.Entry, ct).ConfigureAwait(false);
                return;

            case GoLiveMsg:
                // Fim do replay (enfileirado DEPOIS de todos os eventos históricos): vira ao vivo e
                // re-injeta a cauda não-sincronizada, acumulando no buffer SEM chamar a LLM — publica na
                // próxima sync natural (morte/volta à cidade), já com o contexto atual.
                _live = true;
                var goLiveKind = state.CurrentAreaKind();
                if (goLiveKind is not null) { _seg = KindOf(goLiveKind); _segInit = true; }
                logger.LogInformation("Narração ao vivo (segmento {Seg}). Recuperando {N} evento(s) desde o checkpoint {Cp:yyyy-MM-dd HH:mm:ss}.", _seg, _catchup.Count, _checkpointTs);
                if (_catchup.Count > 0)
                {
                    _catchingUp = true;
                    try { foreach (var cev in _catchup) await HandleAsync(new EvMsg(cev), ct).ConfigureAwait(false); }
                    finally { _catchingUp = false; _catchup.Clear(); }
                }
                return;
        }
    }

    private async Task RouteAsync(ChronicleEntry entry, CancellationToken ct)
    {
        switch (entry.Kind)
        {
            case "area":
                await HandleAreaAsync(entry.AreaKind, ct).ConfigureAwait(false);
                break;

            case "act":
            case "endgame":
                await HandleAreaAsync(entry.AreaKind, ct).ConfigureAwait(false); // may flip segment first
                AddCue(NarrationGate.Diegetic(entry));                            // then cue lands in the new segment
                break;

            case "death":
                if (_returnDeadlineUtc != DateTime.MaxValue) await FlushReturnAsync(ct).ConfigureAwait(false);
                AddCue(NarrationGate.Diegetic(entry));
                await FlushAsync(ActiveBuf, SegTag(_seg), forceFirst: false, applyFloor: true, ct).ConfigureAwait(false);
                break;

            case "beat":
                AddCue(NarrationGate.Diegetic(entry));
                var speaker = entry.Text.Split(':', 2)[0].Trim();
                if (speaker.Length > 0) _bufSpeakers.Add(speaker);
                break;

            case "build":
                _pendingBuildCues.Add(entry.Text); // context only — folds into the next flush
                break;

            case "feat":
                // Marco (queda de chefe/quest/ascensão via API REST). Chega pelo poll, quase sempre
                // disparado no RETORNO à cidade — mas o feito aconteceu na EXCURSÃO. Se há uma passagem
                // de retorno pendente, dobra o marco no buffer de CAMPO e fecha a excursão (a jornada
                // culmina no feito), em vez de narrá-lo com moldura de cidade ("de volta a um refúgio
                // seguro") e ANTES da própria excursão que o gerou.
                if (_returnDeadlineUtc != DateTime.MaxValue)
                {
                    _fieldBuf.Add(NarrationGate.Diegetic(entry));
                    await FlushReturnAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    AddCue(NarrationGate.Diegetic(entry));
                    await FlushAsync(ActiveBuf, SegTag(_seg), forceFirst: true, applyFloor: true, ct).ConfigureAwait(false);
                }
                break;

            default: // level, and anything else with a diegetic cue → context
                AddCue(NarrationGate.Diegetic(entry));
                break;
        }
    }

    private void AddCue(string cue)
    {
        if (string.IsNullOrEmpty(cue)) return;
        var buf = ActiveBuf;
        buf.Add(cue);
        if (buf.Count > _opts.NarrationMaxBufferEvents)
            buf.RemoveRange(0, buf.Count - _opts.NarrationMaxBufferEvents);
    }

    private async Task HandleAreaAsync(string? areaKind, CancellationToken ct)
    {
        var newSeg = KindOf(areaKind);
        // Durante a recuperação pós-restart: só atualiza o segmento (sem flush/nudge/deadline) — os cues
        // ficam acumulados no buffer e são publicados na próxima sync ao vivo.
        if (_catchingUp) { _seg = newSeg; _segInit = true; return; }
        if (!_segInit) { _segInit = true; _seg = newSeg; return; } // first area just sets the segment
        if (_returnDeadlineUtc != DateTime.MaxValue) await FlushReturnAsync(ct).ConfigureAwait(false);
        if (newSeg == _seg) return; // same group (map→map, town→hideout): keep accumulating

        if (_seg == SegKind.Town) // leaving a safe haven → narrate the town interlude
        {
            await FlushAsync(_townBuf, "town", false, false, ct).ConfigureAwait(false);
            _seg = SegKind.Field;
        }
        else // returning to a safe haven → nudge the poll, then close the excursion after a grace window
        {
            if (_bufChar is not null) returnToTown.Nudge(_bufChar);
            _seg = SegKind.Town;
            _returnDeadlineUtc = DateTime.UtcNow.AddSeconds(ReturnGraceSeconds);
        }
    }

    // Close the pending return passage: the field excursion + whatever build/quest cues the poll posted.
    private Task FlushReturnAsync(CancellationToken ct)
    {
        _returnDeadlineUtc = DateTime.MaxValue;
        return FlushAsync(_fieldBuf, "field", forceFirst: false, applyFloor: false, ct);
    }

    private static string SegTag(SegKind seg) => seg == SegKind.Town ? "town" : "field";

    private async Task FlushAsync(List<string> buf, string segTag, bool forceFirst, bool applyFloor, CancellationToken ct)
    {
        // Recuperação pós-restart: NÃO narra nem drena — mantém os cues acumulados p/ a próxima sync ao vivo.
        if (_catchingUp) return;
        if (_bufChar is not string ch) { buf.Clear(); return; }

        var profile = prefs.Get(ch);
        if (profile is null)
        {
            logger.LogInformation("[diag] narração HOLD (sem tom/onboarding): '{Char}' — abra o Story e escolha o tom.", ch);
            return; // onboarding not done → HOLD (keep buffers so cues survive until tone)
        }

        var events = new List<string>(buf);
        events.AddRange(_pendingBuildCues); // build/quest cues fold into whatever passage flushes next
        buf.Clear();
        _pendingBuildCues.Clear();
        var speakers = _bufSpeakers.ToList();
        _bufSpeakers.Clear();
        if (events.Count == 0 && !forceFirst) return; // nothing to narrate
        logger.LogInformation("[diag] narração FLUSH: seg={Seg} char='{Char}' eventos={N}", segTag, ch, events.Count);

        // Coalesce a rapid death-loop into one passage (floor only applies to death flushes).
        if (applyFloor)
        {
            var since = DateTime.UtcNow - _lastFlushUtc;
            var floor = TimeSpan.FromSeconds(_opts.NarrationMinIntervalSeconds);
            if (since < floor) await Task.Delay(floor - since, ct).ConfigureAwait(false);
        }

        var isFirst = sessions.Get(ch) is null;
        var seed = isFirst ? SeedBeats() : Array.Empty<string>();
        var npcFacts = npcLore.Facts(speakers);
        var bossNotes = bossLore.Notes(speakers);
        var location = _bufLocation ?? state.Context().Location;

        await NarrateAsync(ch, profile, location, seed, events, npcFacts, bossNotes, segTag, isFirst, ct).ConfigureAwait(false);
        _lastFlushUtc = DateTime.UtcNow;
    }

    private async Task NarrateAsync(string ch, CharProfile profile, string location,
        IReadOnlyList<string> seed, IReadOnlyList<string> events, IReadOnlyList<string> npcFacts,
        IReadOnlyList<string> bossNotes, string segTag, bool isFirst, CancellationToken ct)
    {
        // Onde está no mundo (ancora no arco do jogo) + memória durável da saga (sobrevive a perder
        // a sessão do resume; vai na Question, que é sempre enviada — inclusive no fallback fresh).
        var placeLine = worldLore.PlaceLine(_bufAreaCode, location);
        var sagaDigest = SagaDigest.Build(state.Timeline(300, ch), worldLore);
        var combat = CombatIdentity.Describe(builds.Get(ch)); // como o herói luta (arma/artes/classe)
        var prompt = gate.BuildPrompt(profile.Tone, ch, profile.Background, seed, events, npcFacts,
            segTag, isFirst, placeLine, sagaDigest, combat, bossNotes);
        var resumeId = isFirst ? null : sessions.Get(ch);

        await hub.PublishAsync(new { type = "story-start", character = ch }, ct).ConfigureAwait(false);
        var sb = new StringBuilder();

        var ok = await TryStreamAsync(prompt, resumeId, ch, sb, ct).ConfigureAwait(false);
        if (!ok && resumeId is not null)
        {
            logger.LogWarning("Narração: falha ao resumir sessão de '{Char}', refazendo do zero.", ch);
            ok = await TryStreamAsync(prompt, null, ch, sb, ct).ConfigureAwait(false);
        }

        await hub.PublishAsync(new { type = "story-done" }, ct).ConfigureAwait(false);
        if (ok && sb.Length > 0)
        {
            store.Append(ch, DateTime.Now, location, sb.ToString());
            // Passagem salva → avança o checkpoint até o último evento roteado (cobre o buffer flushado).
            // Um restart depois disto NÃO re-narra o que já virou passagem; só a cauda posterior.
            if (_lastLiveTs > DateTime.MinValue) checkpoint.Set(_lastLiveTs);
            logger.LogInformation("[diag] narração SALVA: '{Char}' ({Len} chars) em {Loc}; checkpoint={Cp:HH:mm:ss}.", ch, sb.Length, location, _lastLiveTs);
        }
        else
        {
            logger.LogWarning("[diag] narração NÃO salvou (ok={Ok}, len={Len}) — o LLM (claude CLI) falhou?", ok, sb.Length);
        }
    }

    private async Task<bool> TryStreamAsync(
        AssistPrompt prompt, string? resumeId, string ch, StringBuilder sb, CancellationToken ct)
    {
        try
        {
            await foreach (var evt in provider.Inner.StreamAsync(prompt, _opts.NarrationModel, resumeId, ct: ct)
                               .ConfigureAwait(false))
            {
                switch (evt.Kind)
                {
                    case AssistEventKind.Text:
                        sb.Append(evt.Text);
                        await hub.PublishAsync(new { type = "story-chunk", text = evt.Text }, ct).ConfigureAwait(false);
                        break;
                    case AssistEventKind.Session:
                        sessions.Set(ch, evt.Text);
                        break;
                }
            }
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (LlmException ex)
        {
            logger.LogWarning(ex, "Provedor de narração falhou.");
            return false;
        }
    }

    // Recent journey used to open a saga (so the first passage has something to stand on).
    private string[] SeedBeats() =>
        state.Timeline(8).Select(NarrationGate.Diegetic).Where(s => s.Length > 0).ToArray();

    // ---- internal channel messages ----
    private abstract record NMsg;
    private sealed record EvMsg(ChronicleEvent Event) : NMsg;
    private sealed record ToneMsg(string Character) : NMsg;
    private sealed record GoLiveMsg : NMsg; // marcador de fim de replay (processado em ordem pelo consumidor)
}
