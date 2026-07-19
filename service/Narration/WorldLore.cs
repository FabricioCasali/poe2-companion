using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Curated world lore (acts/regions of Path of Exile 2), loaded from <c>lore/world.json</c>. Turns
/// the player's current frontier label ("Ato 2 Normal", "Endgame / mapas") into an in-world "where
/// you are now" line, so the chronicle can weave the character's saga into the game's actual arc
/// instead of generic "novas terras". Spoiler-safe by construction: the file only describes what is
/// already lived at that point. Missing/broken file → no place line (falls back to nothing). Molde:
/// <see cref="NpcLore"/>.
/// </summary>
public sealed partial class WorldLore
{
    private readonly record struct Region(string Name, string Situation, string? Monsters);
    private readonly record struct Area(string Name, string Flavor, string? Monsters);
    private readonly Dictionary<string, Region> _acts;        // "1".."3","endgame" -> região (ato)
    private readonly Dictionary<string, Area> _areas;         // código de área -> flavor + monstros

    public WorldLore(string? worldPath = null, string? areasPath = null)
    {
        _acts = LoadWorld(worldPath);
        _areas = LoadAreas(areasPath);
    }

    /// <summary>
    /// A diegetic "onde está agora" line. Prefers the specific area flavor (areas.json, by código);
    /// falls back to the act/region (world.json, by frontier label). Null if nothing known.
    /// </summary>
    public string? PlaceLine(string? areaCode, string? frontierLabel)
    {
        if (!string.IsNullOrWhiteSpace(areaCode) && _areas.TryGetValue(areaCode!, out var a))
            return WithMonsters(a.Flavor, a.Monsters);
        var key = KeyFor(frontierLabel);
        if (key is null || !_acts.TryGetValue(key, out var r)) return null;
        var cruel = frontierLabel is not null && frontierLabel.Contains("Cruel", StringComparison.OrdinalIgnoreCase);
        var line = $"{r.Name} — {r.Situation}";
        if (cruel) line += " (o herói cruza de novo estas terras, agora sob uma sombra mais pesada)";
        return WithMonsters(line, r.Monsters);
    }

    private static string WithMonsters(string line, string? monsters) =>
        string.IsNullOrWhiteSpace(monsters) ? line : $"{line} Criaturas que espreitam por aqui: {monsters!.Trim()}";

    /// <summary>True se este código de área é um lugar notável (tem flavor curado em areas.json).</summary>
    public bool HasArea(string? code) => !string.IsNullOrWhiteSpace(code) && _areas.ContainsKey(code!);

    /// <summary>Nome legível de um lugar notável (ex.: "O Conclave"), ou o próprio código se sem nome.</summary>
    public string AreaName(string code) => _areas.TryGetValue(code, out var a) && a.Name.Length > 0 ? a.Name : code;

    /// <summary>Região + situação de um ato ("1".."3" | "endgame"), para a Cronologia. Null se sem dado.</summary>
    public (string Name, string Situation)? Arc(string key) =>
        _acts.TryGetValue(key, out var r) ? (r.Name, r.Situation) : null;

    /// <summary>Just the region name for a frontier label (for the saga digest), or null.</summary>
    public string? RegionName(string? frontierLabel)
    {
        var key = KeyFor(frontierLabel);
        return key is not null && _acts.TryGetValue(key, out var r) && r.Name.Length > 0 ? r.Name : null;
    }

    /// <summary>Maps a frontier label to a world.json key: "endgame" or the act number.</summary>
    private static string? KeyFor(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        if (label.Contains("Endgame", StringComparison.OrdinalIgnoreCase)
            || label.Contains("mapas", StringComparison.OrdinalIgnoreCase)) return "endgame";
        var m = ActRe().Match(label);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static Dictionary<string, Region> LoadWorld(string? path)
    {
        var map = new Dictionary<string, Region>(StringComparer.OrdinalIgnoreCase);
        var file = Resolve(path, "world.json");
        if (file is null) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.StartsWith('_') || prop.Value.ValueKind != JsonValueKind.Object) continue;
                var regiao = prop.Value.TryGetProperty("regiao", out var r) ? r.GetString() : null;
                var situacao = prop.Value.TryGetProperty("situacao", out var s) ? s.GetString() : null;
                var monstros = prop.Value.TryGetProperty("monstros", out var mo) ? mo.GetString() : null;
                if (string.IsNullOrWhiteSpace(regiao) && string.IsNullOrWhiteSpace(situacao)) continue;
                map[prop.Name] = new Region(regiao ?? "", situacao ?? "", monstros);
            }
        }
        catch { /* missing/corrupt → no lore */ }
        return map;
    }

    // areas.json: código de área -> { flavor, monstros } (o "onde está" específico, ex.: O Conclave).
    private static Dictionary<string, Area> LoadAreas(string? path)
    {
        var map = new Dictionary<string, Area>(StringComparer.OrdinalIgnoreCase);
        var file = Resolve(path, "areas.json");
        if (file is null) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.StartsWith('_') || prop.Value.ValueKind != JsonValueKind.Object) continue;
                var flavor = prop.Value.TryGetProperty("flavor", out var f) ? f.GetString() : null;
                if (string.IsNullOrWhiteSpace(flavor)) continue;
                var monstros = prop.Value.TryGetProperty("monstros", out var mo) ? mo.GetString() : null;
                var nome = prop.Value.TryGetProperty("nome", out var nm) ? nm.GetString() : null;
                map[prop.Name] = new Area(nome ?? "", flavor!.Trim(), monstros);
            }
        }
        catch { /* missing/corrupt → no area flavor */ }
        return map;
    }

    private static string? Resolve(string? path, string defaultFile)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", defaultFile));
        return candidates.FirstOrDefault(File.Exists);
    }

    [GeneratedRegex(@"Ato\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ActRe();
}
