using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Curated combat lore for named bosses/fearsome foes (their role + how they fight — powers, arts,
/// mechanics), from <c>lore/bosses.json</c>. When one of these appears among a passage's speakers,
/// its note is injected so the narration gives the fight real weight instead of a vague "inimigo".
/// Molde de <see cref="NpcLore"/>: case-insensitive, casa "Nome, o título" pelo prefixo.
/// </summary>
public sealed class BossLore
{
    private readonly Dictionary<string, string> _notes; // nome -> "Nome: papel — ameaça"

    public BossLore(string? path = null) => _notes = Load(path);

    public string? Note(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (_notes.TryGetValue(name.Trim(), out var n)) return n;
        var comma = name.IndexOf(',');
        return comma > 0 && _notes.TryGetValue(name[..comma].Trim(), out var n2) ? n2 : null;
    }

    /// <summary>O nome do chefe se este locutor for um chefe conhecido (casa "Nome, o título" pelo
    /// prefixo); senão null. Usado para NOMEAR uma queda-de-chefe detectada pela API a partir do log.</summary>
    public string? MatchName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var t = name.Trim();
        if (_notes.ContainsKey(t)) return t;
        var comma = t.IndexOf(',');
        if (comma > 0)
        {
            var head = t[..comma].Trim();
            if (_notes.ContainsKey(head)) return head;
        }
        return null;
    }

    /// <summary>O primeiro locutor da lista que é um chefe conhecido (nome), ou null.</summary>
    public string? FirstKnown(IEnumerable<string> speakers)
    {
        foreach (var s in speakers)
            if (MatchName(s) is { } n) return n;
        return null;
    }

    /// <summary>Distinct boss notes for a set of speakers (skips the ones we have nothing on).</summary>
    public IReadOnlyList<string> Notes(IEnumerable<string> speakers)
    {
        var seen = new HashSet<string>();
        var result = new List<string>();
        foreach (var s in speakers)
        {
            var n = Note(s);
            if (n is not null && seen.Add(n)) result.Add(n);
        }
        return result;
    }

    private static Dictionary<string, string> Load(string? path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = Resolve(path);
        if (file is null) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.StartsWith('_') || prop.Value.ValueKind != JsonValueKind.Object) continue;
                var papel = prop.Value.TryGetProperty("papel", out var p) ? p.GetString() : null;
                var ameaca = prop.Value.TryGetProperty("ameaca", out var a) ? a.GetString() : null;
                if (string.IsNullOrWhiteSpace(papel) && string.IsNullOrWhiteSpace(ameaca)) continue;
                var body = string.Join(" — ", new[] { papel, ameaca }.Where(x => !string.IsNullOrWhiteSpace(x)));
                map[prop.Name] = $"{prop.Name}: {body}";
            }
        }
        catch { /* missing/corrupt → no boss notes */ }
        return map;
    }

    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", "bosses.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
