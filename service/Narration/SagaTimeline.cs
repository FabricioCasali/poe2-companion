using System.Text.RegularExpressions;
using PoeCompanion.Service;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Weaves the game's canonical story beats (<see cref="StoryBeats"/>) with the player's own journey
/// (the <see cref="Chronicle"/> timeline + optionally the written chronicle passages) into one
/// chronological "Cronologia". World beats are anchored to the moment the player first reached that
/// act, so the lore unfolds alongside the player's progress — and only up to where they've reached
/// (spoiler-safe). Kinds: "world" (lore), "you" (your milestones), "chronicle" (your prose passages).
/// </summary>
/// <summary>Um item da cronologia mesclada. Kind: "world" | "you" | "chronicle".</summary>
public sealed record SagaItem(string Kind, DateTime Ts, string? Title, string Text);

public static partial class SagaTimeline
{
    public static IReadOnlyList<SagaItem> Build(
        IReadOnlyList<ChronicleEntry> timeline, StoryBeats beats,
        IReadOnlyList<ChroniclePassage>? passages, bool detail)
    {
        // Quando o jogador PRIMEIRO alcançou cada ato (para ancorar os beats do mundo).
        var actFirstTs = new Dictionary<int, DateTime>();
        DateTime? endgameTs = null;
        foreach (var e in timeline)
        {
            if (e.Kind == "act") { var a = ActOf(e); if (a > 0 && !actFirstTs.ContainsKey(a)) actFirstTs[a] = e.Ts; }
            else if (e.Kind == "endgame") endgameTs ??= e.Ts;
        }
        var maxAct = actFirstTs.Count > 0 ? actFirstTs.Keys.Max() : 0;
        var endgameReached = endgameTs is not null;

        var items = new List<(DateTime ts, int rank, int order, SagaItem obj)>();

        // Trilha do MUNDO — beats revelados até onde o jogador chegou, ancorados no 1º alcance do ato.
        foreach (var b in beats.Upto(maxAct, endgameReached))
        {
            DateTime? anchor = b.ActOrder == StoryBeat.EndgameActOrder
                ? endgameTs
                : actFirstTs.TryGetValue(b.ActOrder, out var t) ? t : null;
            if (anchor is null) continue;
            items.Add((anchor.Value, 0, b.Order, new SagaItem("world", anchor.Value, b.Title, b.Text)));
        }

        // Trilha do JOGADOR — marcos (act/endgame/death/beat). Rank 1 → aparece após o beat do ato.
        foreach (var e in timeline)
        {
            string? text = e.Kind switch
            {
                "act" => $"Você chegou: {e.Text}",
                "endgame" => "Você cruzou para além das fronteiras do mundo conhecido",
                "death" => "Você tombou em combate e se reergueu",
                "feat" => $"★ {e.Text}",   // marco: queda de chefe / quest concluída / ascensão
                "beat" => e.Text,
                _ => null,
            };
            if (text is null) continue;
            items.Add((e.Ts, 1, 0, new SagaItem("you", e.Ts, null, text)));
        }

        // Trilha da CRÔNICA (prosa) — só no modo "marcos + crônica".
        if (detail && passages is not null)
            foreach (var p in passages)
                items.Add((p.Ts, 2, 0, new SagaItem("chronicle", p.Ts, null, p.Text)));

        return items.OrderBy(x => x.ts).ThenBy(x => x.rank).ThenBy(x => x.order)
            .Select(x => x.obj).ToList();
    }

    private static int ActOf(ChronicleEntry e)
    {
        var m = ActRe().Match(e.Location ?? "");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    [GeneratedRegex(@"Ato\s+(\d+)")]
    private static partial Regex ActRe();
}
