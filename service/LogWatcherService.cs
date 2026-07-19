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
    IOptions<CompanionOptions> options,
    ILogger<LogWatcherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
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
        try
        {
            await watcher.RunAsync(ev =>
            {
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
