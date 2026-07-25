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
    private readonly Dictionary<string, string> _notes;   // nome canônico -> "Nome: papel — ameaça"
    private readonly Dictionary<string, string> _aliases; // nome localizado -> nome canônico

    public BossLore(string? path = null) => (_notes, _aliases) = Load(path);

    public string? Note(string name)
    {
        var canon = MatchName(name);
        return canon is not null && _notes.TryGetValue(canon, out var n) ? n : null;
    }

    /// <summary>O nome CANÔNICO (inglês) do chefe se este locutor for um chefe conhecido — direto, via
    /// alias localizado, ou pelo prefixo antes da vírgula; senão null. Usado para NOMEAR uma
    /// queda-de-chefe detectada pela API a partir do log (normaliza o nome mesmo em outro idioma).</summary>
    public string? MatchName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var t = name.Trim();
        if (_notes.ContainsKey(t)) return t;
        if (_aliases.TryGetValue(t, out var c)) return c;
        var comma = t.IndexOf(',');
        if (comma > 0)
        {
            var head = t[..comma].Trim();
            if (_notes.ContainsKey(head)) return head;
            if (_aliases.TryGetValue(head, out var c2)) return c2;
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

    private static (Dictionary<string, string> Notes, Dictionary<string, string> Aliases) Load(string? path)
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
                if (prop.Name.StartsWith('_') || prop.Value.ValueKind != JsonValueKind.Object) continue;
                var papel = prop.Value.TryGetProperty("papel", out var p) ? p.GetString() : null;
                var ameaca = prop.Value.TryGetProperty("ameaca", out var a) ? a.GetString() : null;
                if (string.IsNullOrWhiteSpace(papel) && string.IsNullOrWhiteSpace(ameaca)) continue;
                var body = string.Join(" — ", new[] { papel, ameaca }.Where(x => !string.IsNullOrWhiteSpace(x)));
                map[prop.Name] = $"{prop.Name}: {body}";
                NpcLore.LoadAliases(prop.Value, prop.Name, aliases); // "aliases": [...] localizados
            }
        }
        catch { /* missing/corrupt → no boss notes */ }
        return (map, aliases);
    }

    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", "bosses.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
