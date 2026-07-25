using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoeCompanion.Service.Gems;

/// <summary>
/// Descrição (tooltip) de uma gema, POR IDIOMA, buscada SOB DEMANDA do poe2db.tw e cacheada em disco.
/// A regra "sem rede pra catálogo" vale pro dado estrutural; a descrição é texto de EXIBIÇÃO, buscada
/// só quando o jogador passa o mouse numa gema — e cacheada, então os hovers seguintes são offline e
/// instantâneos. TTL de 30 dias pra se refrescar após patch. Fonte: a página /{lang}/{Nome_Ingles}
/// (a descrição vem no &lt;div class="secDescrText"&gt;, que é o que o site mostra na tooltip).
/// </summary>
public sealed partial class GemDescriptions
{
    private static readonly TimeSpan Ttl = TimeSpan.FromDays(30);
    private static readonly TimeSpan NegTtl = TimeSpan.FromDays(1); // não achou → só re-tenta em 1 dia

    private readonly GemNames _names;
    private readonly GemCatalog _catalog;
    private readonly ILogger<GemDescriptions> _logger;
    private readonly HttpClient _http;
    private readonly string _cachePath;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _cache;

    private sealed record Entry(string? Text, DateTime AtUtc);

    public GemDescriptions(GemNames names, GemCatalog catalog, ILogger<GemDescriptions> logger)
    {
        _names = names;
        _catalog = catalog;
        _logger = logger;
        _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        _cachePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "gem-desc.json");
        _cache = Load();
    }

    [GeneratedRegex("<div class=\"secDescrText\">(.*?)</div>", RegexOptions.Singleline)]
    private static partial Regex SecDescrRe();
    [GeneratedRegex("<[^>]+>")] private static partial Regex TagRe();
    [GeneratedRegex(@"\s+")] private static partial Regex WsRe();

    public int CachedCount { get { lock (_lock) return _cache.Count; } }

    /// <summary>Dados da tooltip: nome (no idioma), kind/type/tags (do catálogo) e a descrição.</summary>
    public sealed record GemTooltip(
        string Id, string Name, string Kind, string Type, IReadOnlyList<string> Tags, string? Text);

    /// <summary>
    /// Tooltip da gema (aceita id-slug OU nome em qualquer idioma) no idioma pedido (BCP-47). Nome e
    /// tags vêm do catálogo (offline); a descrição é buscada sob demanda do poe2db e cacheada (30d).
    /// Null só quando a gema é desconhecida.
    /// </summary>
    public async Task<GemTooltip?> GetAsync(string gem, string lang, CancellationToken ct)
    {
        var id = _names.ToId(gem);
        var en = _names.ToEnglish(gem); // nome inglês → vira o slug de página do poe2db
        if (id is null || string.IsNullOrWhiteSpace(en)) return null;

        var code = LangCode(lang);
        var text = await FetchDescriptionAsync(id, en!, code, gem, ct).ConfigureAwait(false);
        var cat = _catalog.Find(id);
        var name = _names.Display(id, code == "pt"); // nome no idioma do jogo (cai no inglês se não houver PT)
        return new GemTooltip(id, name, cat?.Kind ?? "", cat?.Type ?? "", cat?.Tags ?? Array.Empty<string>(), text);
    }

    // Descrição do poe2db, com cache (inclusive "não achou", por 1 dia, pra não bater no site à toa).
    private async Task<string?> FetchDescriptionAsync(string id, string en, string code, string gem, CancellationToken ct)
    {
        var key = id + "|" + code;
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var e))
            {
                var age = DateTime.UtcNow - e.AtUtc;
                if ((e.Text is not null && age < Ttl) || (e.Text is null && age < NegTtl))
                    return e.Text;
            }
        }

        string? text = null;
        try
        {
            var url = $"https://poe2db.tw/{code}/{PageSlug(en)}";
            var html = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
            text = Extract(html);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "gem-desc: fetch falhou para '{Gem}'.", gem); }

        lock (_lock) { _cache[key] = new Entry(text, DateTime.UtcNow); }
        Save();
        return text;
    }

    /// <summary>Pega o 1º div.secDescrText, tira as tags (links de keyword) e decodifica entidades.</summary>
    private static string? Extract(string html)
    {
        var m = SecDescrRe().Match(html);
        if (!m.Success) return null;
        var text = WebUtility.HtmlDecode(TagRe().Replace(m.Groups[1].Value, ""));
        text = WsRe().Replace(text, " ").Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    // "pt-BR"/"pt" → "pt"; qualquer outro → "us" (código do inglês no poe2db).
    private static string LangCode(string? lang) =>
        !string.IsNullOrWhiteSpace(lang) && lang.StartsWith("pt", StringComparison.OrdinalIgnoreCase) ? "pt" : "us";

    // Nome inglês → slug de página do poe2db: espaço→"_", descarta apóstrofo/vírgula/etc.
    private static string PageSlug(string enName)
    {
        var sb = new StringBuilder(enName.Length);
        foreach (var ch in enName)
        {
            if (ch == ' ') sb.Append('_');
            else if (char.IsLetterOrDigit(ch) || ch == '_') sb.Append(ch);
        }
        return sb.ToString();
    }

    private Dictionary<string, Entry> Load()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_cachePath));
                if (d is not null) return new(d, StringComparer.Ordinal);
            }
        }
        catch { /* cache corrompido → começa vazio */ }
        return new(StringComparer.Ordinal);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            Dictionary<string, Entry> snap;
            lock (_lock) { snap = new(_cache); }
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(snap));
        }
        catch { /* best-effort */ }
    }
}
