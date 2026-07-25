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
    private readonly Dictionary<string, string> _facts;    // canonical name -> fact line
    private readonly Dictionary<string, string> _aliases;  // localized alias -> canonical name

    public NpcLore(string? path = null)
    {
        (_facts, _aliases) = Load(path);
    }

    /// <summary>An in-world fact line for a speaker, or null if we have nothing curated.</summary>
    public string? Fact(string speaker)
    {
        var canon = Canonical(speaker);
        return canon is not null && _facts.TryGetValue(canon, out var f) ? f : null;
    }

    /// <summary>Nome canônico (inglês) do locutor: direto, via alias localizado, ou pelo prefixo antes
    /// da vírgula ("Una, a menestrel" → "Una"). Null se não for um NPC conhecido.</summary>
    private string? Canonical(string? speaker)
    {
        if (string.IsNullOrWhiteSpace(speaker)) return null;
        var t = speaker.Trim();
        if (_facts.ContainsKey(t)) return t;
        if (_aliases.TryGetValue(t, out var c)) return c;
        var comma = t.IndexOf(',');
        if (comma > 0)
        {
            var head = t[..comma].Trim();
            if (_facts.ContainsKey(head)) return head;
            if (_aliases.TryGetValue(head, out var c2)) return c2;
        }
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

    private static (Dictionary<string, string> Facts, Dictionary<string, string> Aliases) Load(string? path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = Resolve(path);
        if (file is null) return (map, aliases);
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
                LoadAliases(prop.Value, prop.Name, aliases);
            }
        }
        catch { /* missing/corrupt → no facts */ }
        return (map, aliases);
    }

    /// <summary>Registra os nomes localizados ("aliases": [...]) de uma entrada → seu nome canônico,
    /// para que um nome traduzido no log case a lore chaveada em inglês. Suporte a outros idiomas.</summary>
    internal static void LoadAliases(JsonElement entry, string canonical, Dictionary<string, string> aliases)
    {
        if (!entry.TryGetProperty("aliases", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var a in arr.EnumerateArray())
        {
            var alias = a.GetString();
            if (!string.IsNullOrWhiteSpace(alias)) aliases[alias.Trim()] = canonical;
        }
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
