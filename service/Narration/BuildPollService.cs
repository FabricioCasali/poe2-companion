using Microsoft.Extensions.Options;
using PoeCompanion.Service.Account;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Polls the GGG API for the current character's build and turns any change into diegetic context
/// cues for the narration. Two triggers: a periodic timer (every <c>BuildPollMinutes</c>) and a
/// return-to-town nudge from the engine (<see cref="ReturnToTownSignal"/>) — which is also when
/// completed quests surface (via <c>quest_stats</c>). All rate-limiting lives in
/// <see cref="PoeAccount.GetCharacterAsync"/>, so a rapid town bounce just reuses cache.
///
/// This runs on its own task so the narration engine's single consumer never awaits HTTP: results
/// return through <see cref="GameState.RecordBuildChange"/> → observer → engine, as context.
/// </summary>
public sealed class BuildPollService(
    PoeAccount account,
    BuildSnapshotStore snapshots,
    GameState state,
    QuestStatus questStatus,
    NarrationHub hub,
    ReturnToTownSignal returnToTown,
    PassiveTree passiveTree,
    IOptions<CompanionOptions> options,
    ILogger<BuildPollService> logger) : BackgroundService
{
    private readonly CompanionOptions _opts = options.Value;
    private string? _lastActive; // último char ativo empurrado ao overlay (evita reenviar igual)

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Periodic build poll + on-demand return-to-town poll, concurrently.
        await Task.WhenAll(RunPeriodicAsync(ct), RunOnDemandAsync(ct)).ConfigureAwait(false);
    }

    private async Task RunPeriodicAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _opts.BuildPollMinutes)));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                // Backstop de detecção: a API marca o char atual (pelo ganho de XP) — pega uma troca de
                // personagem mesmo sem level-up recente no log. Ao mudar, empurra pro overlay seguir.
                var chars = await account.ListAsync(ct).ConfigureAwait(false);
                // Estatísticas: amostra o XP de TODOS os chars a cada poll (XP/hora + progresso por char).
                var sampledAt = DateTime.Now;
                foreach (var c in chars) state.RecordXpSample(c.Name, c.Experience, c.Level, sampledAt);
                if (account.ApiCurrent is { } ac)
                {
                    state.NoteApiCurrent(ac.Name, ac.Class);
                    if (!string.Equals(ac.Name, _lastActive, StringComparison.OrdinalIgnoreCase))
                    {
                        _lastActive = ac.Name;
                        await hub.PublishAsync(new { type = "char-detected", name = ac.Name, cls = ac.Class }, ct).ConfigureAwait(false);
                    }
                }
                var ch = state.CurrentCharacter()?.Name;
                if (!string.IsNullOrWhiteSpace(ch)) await PollAsync(ch!, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task RunOnDemandAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var ch in returnToTown.ReadAllAsync(ct).ConfigureAwait(false))
                if (!string.IsNullOrWhiteSpace(ch)) await PollAsync(ch, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task PollAsync(string character, CancellationToken ct)
    {
        try
        {
            var snap = await account.GetCharacterAsync(character, ct).ConfigureAwait(false);
            if (snap is null) return; // no session / nothing cached
            var previous = snapshots.Get(character);
            var changes = BuildDiff.Summarize(previous, snap, questStatus.Completed, passiveTree);
            if (changes.Any) state.RecordBuildChange(character, changes);
            snapshots.Set(character, snap);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { logger.LogDebug(ex, "Poll de build falhou para '{Char}'.", character); }
    }
}
