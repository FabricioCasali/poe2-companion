using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PoeCompanion.Service.Gems;

/// <summary>Uma gema do catálogo do jogo: nome, kind (active|support), tipo (Spell/Attack/Support) e tags.</summary>
public sealed record CatalogGem(string Name, string Kind, string Type, IReadOnlyList<string> Tags);

/// <summary>
/// Catálogo COMPLETO de gemas do PoE2 (todas as skills + suportes, com tags), parseado de
/// <c>fork/src/Data/Gems.lua</c> — o mesmo dado que o pob_mcp lê. Carregado uma vez no boot, igual
/// ao <see cref="PoeCompanion.Service.Narration.PassiveTree"/>. Alimenta a sinergia por tags sem
/// depender do MCP em runtime.
///
/// Nota: o <c>tagString</c> do arquivo OMITE o tipo base (Spell/Attack) e atributos; por isso a tag
/// list combina <c>gemType</c> + <c>tagString</c>, casando com o conjunto de tags que a API GGG
/// devolve por gema equipada (BuildGem.Tags).
/// </summary>
public sealed partial class GemCatalog
{
    private readonly IReadOnlyList<CatalogGem> _gems;
    private readonly Dictionary<string, CatalogGem> _bySlug;

    public GemCatalog(string? path = null)
    {
        _gems = Load(path);
        _bySlug = new(StringComparer.OrdinalIgnoreCase);
        foreach (var g in _gems) _bySlug.TryAdd(Slug(g.Name), g);
    }

    public IReadOnlyList<CatalogGem> Gems => _gems;
    public int Count => _gems.Count;

    /// <summary>A gema com este id-slug, ou null.</summary>
    public CatalogGem? Find(string idSlug) =>
        !string.IsNullOrWhiteSpace(idSlug) && _bySlug.TryGetValue(idSlug, out var g) ? g : null;

    [GeneratedRegex("^\\s*\\[\"Metadata/Items/Gems/[^\"]*\"\\]\\s*=\\s*\\{")] private static partial Regex KeyRe();
    [GeneratedRegex("^\\s*name\\s*=\\s*\"(.+?)\"")] private static partial Regex NameRe();
    [GeneratedRegex("^\\s*gemType\\s*=\\s*\"(.+?)\"")] private static partial Regex TypeRe();
    [GeneratedRegex("^\\s*tagString\\s*=\\s*\"(.*?)\"")] private static partial Regex TagStrRe();
    [GeneratedRegex("^\\s*support\\s*=\\s*true")] private static partial Regex SupportRe();
    [GeneratedRegex("^\\s*grants_active_skill\\s*=\\s*true")] private static partial Regex ActiveRe();

    private static IReadOnlyList<CatalogGem> Load(string? path)
    {
        var list = new List<CatalogGem>();
        var file = Resolve(path);
        if (file is null) return list;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? name = null, type = null, tagStr = null;
        bool isSup = false, isAct = false, inBlock = false;

        void Flush()
        {
            if (!inBlock || string.IsNullOrWhiteSpace(name) || !(isSup || isAct)) return;
            if (!seen.Add(name!)) return; // primeira variante do nome ganha
            var tags = BuildTags(type, tagStr);
            if (tags.Count > 0) list.Add(new CatalogGem(name!, isSup ? "support" : "active", type ?? "", tags));
            else seen.Remove(name!); // sem tags úteis → não bloqueia uma variante posterior
        }

        try
        {
            foreach (var raw in File.ReadLines(file))
            {
                if (KeyRe().IsMatch(raw))
                {
                    Flush();
                    name = type = tagStr = null; isSup = isAct = false; inBlock = true;
                    continue;
                }
                if (!inBlock) continue;

                Match m;
                if (name is null && (m = NameRe().Match(raw)).Success) { name = m.Groups[1].Value; continue; }
                if ((m = TypeRe().Match(raw)).Success) { type = m.Groups[1].Value; continue; }
                if ((m = TagStrRe().Match(raw)).Success) { tagStr = m.Groups[1].Value; continue; }
                if (SupportRe().IsMatch(raw)) { isSup = true; continue; }
                if (ActiveRe().IsMatch(raw)) { isAct = true; }
            }
            Flush();
        }
        catch { /* arquivo faltando/corrompido → o que já leu vale; painel cai no hint */ }
        return list;
    }

    /// <summary>gemType (Spell/Attack, menos "Support") + as tags do tagString, sem repetir.</summary>
    private static List<string> BuildTags(string? type, string? tagStr)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(type) &&
            !type!.Equals("Support", StringComparison.OrdinalIgnoreCase) && seen.Add(type))
            tags.Add(type);
        if (!string.IsNullOrWhiteSpace(tagStr))
            foreach (var t in tagStr!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (seen.Add(t)) tags.Add(t);
        return tags;
    }

    /// <summary>
    /// Id estável (kebab-case, sem acento) do nome canônico de uma gema — usado no front e nos
    /// tokens {{id}} do Assist. Ex.: "Cold Penetration" → "cold-penetration".
    /// </summary>
    public static string Slug(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string stripped;
        try
        {
            var d = name.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (var ch in d)
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(ch);
            stripped = sb.ToString().Normalize(NormalizationForm.FormC);
        }
        catch { stripped = name; } // normalização indisponível → segue com o nome cru
        stripped = stripped.ToLowerInvariant();

        var outSb = new StringBuilder(stripped.Length);
        var hyphen = false;
        foreach (var ch in stripped)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) { outSb.Append(ch); hyphen = false; }
            else if (!hyphen && outSb.Length > 0) { outSb.Append('-'); hyphen = true; }
        }
        return outSb.ToString().Trim('-');
    }

    private static string? Resolve(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
        var candidate = Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "fork", "src", "Data", "Gems.lua");
        return File.Exists(candidate) ? candidate : null;
    }
}
