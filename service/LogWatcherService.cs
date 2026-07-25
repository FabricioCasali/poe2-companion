using Microsoft.Extensions.Options;
using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Narration;

namespace PoeCompanion.Service;

/// <summary>
/// Background service that keeps <see cref="GameState"/> current. On boot it replays
/// the existing Client.txt once to reconstruct the player's frontier and past story
/// beats, then follows the file for new events.
/// </summary>
public sealed class LogWatcherService(
    GameState state,
    NarrationEngine narration,
    WorldAreas worldAreas,
    NarrationHub hub,
    SwitchSuspectedSignal switchSuspected,
    IOptions<CompanionOptions> options,
    ILogger<LogWatcherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Idioma do jogo → frases localizadas do Client.txt (level-up/morte/sussurro). EN entra sempre
        // como fallback. Configurado ANTES do replay para que o histórico já seja parseado no idioma certo.
        LogParser.Configure(options.Value.GameLanguage);
        logger.LogInformation("Parser do Client.txt no idioma '{Lang}' (+ inglês como fallback).",
            LogParser.ActiveLanguage);

        var path = options.Value.ClientTxtPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            logger.LogWarning("Companion:ClientTxtPath não configurado — o watcher de log está ocioso. " +
                              "Aponte para o Client.txt do PoE2 em appsettings.json.");
            return;
        }

        // Seed from history so the frontier/journal reflect current progress immediately.
        if (File.Exists(path))
        {
            try
            {
                var seeded = 0;
                foreach (var ev in LogWatcher.Replay(path))
                {
                    state.Feed(ev);
                    seeded++;
                }
                logger.LogInformation("Replay inicial: {Count} eventos de {Path}.", seeded, path);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha no replay inicial de {Path}.", path);
            }
        }
        else
        {
            logger.LogWarning("Client.txt não encontrado em {Path} (ainda). Vou seguir quando aparecer.", path);
        }

        // O replay deixa o char atual no do último level-up (que pode não ser quem você joga agora, se
        // ele nunca logou level-up). Restaura o ÚLTIMO jogado (persistido pela detecção por XP).
        state.RestoreLastCharacter();

        // Replay done: from here on, events are live and eligible for narration.
        narration.GoLive();

        // Follow new lines from the end (history already seeded above). O callback LIVE também empurra
        // o "Guia da área" ao trocar de mapa (só ao vivo — o replay acima usa state.Feed direto).
        var watcher = new LogWatcher(path);
        var lastLiveTs = default(DateTime);
        try
        {
            await watcher.RunAsync(ev =>
            {
                // Fronteira de troca de char: um vão longo entre eventos ao vivo + uma mudança de área é o
                // sintoma de character select/afk (o log não tem sinal de logout). Põe a atribuição em
                // quarentena até um sinal de identidade reconfirmar o char — evita contaminar a crônica do
                // char anterior. Só AO VIVO; o replay do boot acima usa state.Feed direto (não bufferiza).
                if (lastLiveTs != default && ev.Ts != default && ev.Kind is "area" or "instance"
                    && ev.Ts - lastLiveTs > TimeSpan.FromSeconds(45))
                {
                    state.MarkSwitchSuspected();
                    switchSuspected.Nudge(); // se houver folga de rate, o poll confirma o char na hora
                }
                if (ev.Ts != default) lastLiveTs = ev.Ts;

                state.Feed(ev);
                if (ev.Kind == "area") PublishGuide(ev.GetString("code"), ct);
            }, fromStart: false, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
    }

    // Empurra o guia da área atual pra todos os overlays. Fire-and-forget; o hub isola falhas por-socket.
    private void PublishGuide(string? code, CancellationToken ct)
    {
        var guide = worldAreas.Guide(code);
        _ = hub.PublishAsync(new { type = "area-guide", guide }, ct);
    }
}
