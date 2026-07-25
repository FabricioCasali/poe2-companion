using System.Text.Json;

namespace PoeCompanion.Service.Gems;

/// <summary>
/// Mapa bilíngue de nomes de gema: id-slug ↔ nome inglês ↔ nome português. O inglês é sempre conhecido
/// (do <see cref="GemCatalog"/> / Gems.lua); o português é curado em <c>gems/gem-names.json</c> e cai
/// no inglês enquanto não estiver preenchido. Complementa o i18n — permite exibir/casar gemas no
/// idioma do jogo. Resolve nos dois sentidos: dá o nome no idioma pedido, e normaliza um nome (EN ou
/// PT) de volta pro inglês canônico (pra casar com o catálogo, que é em inglês).
/// </summary>
public sealed class GemNames
{
    private readonly Dictionary<string, (string En, string Pt)> _byId;  // slug -> (en, pt)
    private readonly Dictionary<string, string> _toId;                  // nome (en OU pt) -> slug

    public GemNames(GemCatalog catalog, string? path = null)
    {
        var pt = LoadPt(path); // slug -> nome PT curado (só os preenchidos)
        _byId = new(StringComparer.OrdinalIgnoreCase);
        _toId = new(StringComparer.OrdinalIgnoreCase);

        // O EN vem SEMPRE do catálogo (fresco do Gems.lua) — então gemas novas do fork já aparecem,
        // mesmo antes de entrarem no gem-names.json. O JSON só carrega o PT curado.
        foreach (var g in catalog.Gems)
        {
            var id = GemCatalog.Slug(g.Name);
            if (_byId.ContainsKey(id)) continue;
            var ptName = pt.TryGetValue(id, out var p) ? p : "";
            _byId[id] = (g.Name, ptName);
            _toId[g.Name] = id;
            if (!string.IsNullOrWhiteSpace(ptName)) _toId[ptName] = id;
        }
    }

    public int Count => _byId.Count;
    public int PtCount => _byId.Values.Count(v => !string.IsNullOrWhiteSpace(v.Pt));

    /// <summary>Nome pra exibir no idioma pedido (PT se preenchido e <paramref name="preferPt"/>; senão
    /// EN). Aceita id-slug, nome inglês ou nome português. Desconhecido → devolve a entrada crua.</summary>
    public string Display(string idOrName, bool preferPt)
    {
        var id = ToId(idOrName);
        if (id is null || !_byId.TryGetValue(id, out var v)) return idOrName;
        return preferPt && !string.IsNullOrWhiteSpace(v.Pt) ? v.Pt : v.En;
    }

    /// <summary>Nome canônico EM INGLÊS de um nome em qualquer idioma — pra casar com o catálogo (EN).
    /// Null se a gema for desconhecida.</summary>
    public string? ToEnglish(string name)
    {
        var id = ToId(name);
        return id is not null && _byId.TryGetValue(id, out var v) ? v.En : null;
    }

    /// <summary>Id-slug de um nome em qualquer idioma (ou o próprio, se já for um id), ou null.</summary>
    public string? ToId(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var t = name.Trim();
        if (_byId.ContainsKey(t)) return t;
        return _toId.TryGetValue(t, out var id) ? id : null;
    }

    private static Dictionary<string, string> LoadPt(string? path)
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
                var pt = prop.Value.TryGetProperty("pt", out var p) ? p.GetString() : null;
                if (!string.IsNullOrWhiteSpace(pt)) map[prop.Name] = pt.Trim();
            }
        }
        catch { /* faltando/corrompido → sem PT, cai tudo no inglês */ }
        return map;
    }

    private static string? Resolve(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
        var candidate = Path.Combine(AppContext.BaseDirectory, "gems", "gem-names.json");
        return File.Exists(candidate) ? candidate : null;
    }
}
