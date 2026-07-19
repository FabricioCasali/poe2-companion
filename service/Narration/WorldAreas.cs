using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>Guia de uma área da campanha: nome legível, ato/nível, se é cidade, flavor e objetivos.</summary>
public sealed record AreaGuide(
    string Code, string Name, int Act, int Level, bool Town, string? Desc,
    IReadOnlyList<string> Bosses, IReadOnlyList<string> Monsters);

/// <summary>
/// Mapa código-de-área → guia, de <c>lore/world-areas.json</c> (gerado do GGPK via
/// <c>fork/src/Data/WorldAreas.lua</c>). É a base do "Guia da área": ao entrar num mapa, o overlay
/// mostra nome + descrição + os chefes a derrotar ali. Dado do próprio jogo — nada inventado.
/// </summary>
public sealed class WorldAreas
{
    private readonly Dictionary<string, AreaGuide> _areas;

    public WorldAreas(string? path = null) => _areas = Load(path);

    public int Count => _areas.Count;

    /// <summary>O guia da área pelo código do log (ex.: "G1_1"), ou null se desconhecido.</summary>
    public AreaGuide? Guide(string? code) =>
        !string.IsNullOrWhiteSpace(code) && _areas.TryGetValue(code!, out var g) ? g : null;

    private static Dictionary<string, AreaGuide> Load(string? path)
    {
        var map = new Dictionary<string, AreaGuide>(StringComparer.Ordinal);
        var file = Resolve(path);
        if (file is null) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("areas", out var areas) || areas.ValueKind != JsonValueKind.Object)
                return map;
            foreach (var prop in areas.EnumerateObject())
            {
                var v = prop.Value;
                var name = v.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (name.Length == 0) continue;
                var act = v.TryGetProperty("act", out var a) && a.TryGetInt32(out var ai) ? ai : 0;
                var level = v.TryGetProperty("level", out var l) && l.TryGetInt32(out var li) ? li : 0;
                var town = v.TryGetProperty("town", out var t) && t.ValueKind == JsonValueKind.True;
                var desc = v.TryGetProperty("desc", out var d) ? d.GetString() : null;
                map[prop.Name] = new AreaGuide(prop.Name, name, act, level, town, desc,
                    Strings(v, "bosses"), Strings(v, "monsters"));
            }
        }
        catch { /* missing/corrupt → sem guia */ }
        return map;
    }

    private static IReadOnlyList<string> Strings(JsonElement v, string key)
    {
        if (!v.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        var list = new List<string>();
        foreach (var e in arr.EnumerateArray())
            if (e.GetString() is { Length: > 0 } s) list.Add(s);
        return list;
    }

    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", "world-areas.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
