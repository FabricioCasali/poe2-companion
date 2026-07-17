using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// A tiny, curated fact sheet for the named NPCs the chronicle runs into (gender + a one-line
/// in-world role, no spoilers). It exists to stop the narrator guessing wrong — e.g. calling
/// Doryani "a exilada". Facts are injected into the prompt ONLY for the people who actually appear
/// in a passage; anyone not in the file falls back to the model's own knowledge. Loaded once from
/// <c>lore/npcs.json</c>; missing/broken file just means "no facts". Case-insensitive; a speaker
/// like "Una, the Songstress" also matches the key "Una" by its pre-comma prefix.
/// </summary>
public sealed class NpcLore
{
    private readonly Dictionary<string, string> _facts; // canonical name -> fact line

    public NpcLore(string? path = null)
    {
        _facts = Load(path);
    }

    /// <summary>An in-world fact line for a speaker, or null if we have nothing curated.</summary>
    public string? Fact(string speaker)
    {
        if (string.IsNullOrWhiteSpace(speaker)) return null;
        if (_facts.TryGetValue(speaker.Trim(), out var f)) return f;
        var comma = speaker.IndexOf(',');
        if (comma > 0 && _facts.TryGetValue(speaker[..comma].Trim(), out var f2)) return f2;
        return null;
    }

    /// <summary>Distinct fact lines for a set of speakers (skips the unknown ones).</summary>
    public IReadOnlyList<string> Facts(IEnumerable<string> speakers)
    {
        var seen = new HashSet<string>();
        var result = new List<string>();
        foreach (var s in speakers)
        {
            var f = Fact(s);
            if (f is not null && seen.Add(f)) result.Add(f);
        }
        return result;
    }

    private static Dictionary<string, string> Load(string? path)
    {
        var file = Resolve(path);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (file is null) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.StartsWith('_')) continue; // "_comment" etc.
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                var gender = prop.Value.TryGetProperty("gender", out var g) ? g.GetString() : null;
                var role = prop.Value.TryGetProperty("role", out var r) ? r.GetString() : null;
                if (string.IsNullOrWhiteSpace(gender) && string.IsNullOrWhiteSpace(role)) continue;
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(gender)) parts.Add($"é {gender}");
                if (!string.IsNullOrWhiteSpace(role)) parts.Add(role!);
                map[prop.Name] = $"{prop.Name} {string.Join(", ", parts)}";
            }
        }
        catch { /* missing/corrupt → no facts */ }
        return map;
    }

    // Try the configured path (cwd-relative), then next to the binary.
    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", "npcs.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
