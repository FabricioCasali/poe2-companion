using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>One canonical world story beat, anchored to an act (or the endgame) and ordered within it.</summary>
public sealed record StoryBeat(int ActOrder, int Order, string Title, string Text)
{
    public const int EndgameActOrder = 99;
}

/// <summary>
/// Curated, ordered canonical story beats of PoE2 (<c>lore/story-beats.json</c>), for the Cronologia
/// timeline that weaves the game's arc with the player's journey. Spoiler-safe: <see cref="Upto"/>
/// only returns beats up to the act the player has actually reached. Molde de <see cref="WorldLore"/>.
/// </summary>
public sealed class StoryBeats
{
    private readonly List<StoryBeat> _beats;

    public StoryBeats(string? path = null) => _beats = Load(path);

    /// <summary>Beats revealed so far: acts up to <paramref name="maxAct"/>, plus the endgame if reached.</summary>
    public IReadOnlyList<StoryBeat> Upto(int maxAct, bool endgameReached)
    {
        return _beats
            .Where(b => b.ActOrder == StoryBeat.EndgameActOrder ? endgameReached : b.ActOrder <= maxAct)
            .OrderBy(b => b.ActOrder).ThenBy(b => b.Order)
            .ToList();
    }

    private static List<StoryBeat> Load(string? path)
    {
        var list = new List<StoryBeat>();
        var file = Resolve(path);
        if (file is null) return list;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("beats", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var b in arr.EnumerateArray())
            {
                var title = b.TryGetProperty("titulo", out var t) ? t.GetString() : null;
                var text = b.TryGetProperty("texto", out var x) ? x.GetString() : null;
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(text)) continue;
                var order = b.TryGetProperty("ordem", out var o) && o.TryGetInt32(out var ord) ? ord : 0;
                var actOrder = ParseActOrder(b);
                list.Add(new StoryBeat(actOrder, order, title ?? "", text ?? ""));
            }
        }
        catch { /* missing/corrupt → no beats */ }
        return list;
    }

    private static int ParseActOrder(JsonElement b)
    {
        if (!b.TryGetProperty("ato", out var a)) return StoryBeat.EndgameActOrder;
        if (a.ValueKind == JsonValueKind.Number && a.TryGetInt32(out var n)) return n;
        return StoryBeat.EndgameActOrder; // "endgame" (string) ou desconhecido
    }

    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", "story-beats.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
