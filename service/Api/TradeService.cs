using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PoeCompanion.Service.Account;
using PoeCompanion.Service.Stats;

namespace PoeCompanion.Service.Api;

/// <summary>
/// Dados de trade para o painel Trade. Três fontes, todas ToS-safe (leitura sob demanda, sem
/// automação de negociação):
///  • Cotações de moeda: API pública de economia do poe.ninja (poe2), convertida para base Exalted.
///  • Minhas listagens: trade2 do site (POESESSID), filtrando pela própria conta — os itens que EU
///    tenho à venda (o GGG não expõe "vendidos"; listado é o que dá para ler).
///  • Sugestões do assistente: lê o arquivo-ponte last-trade.json que a MCP tool trade_search grava.
/// Falhas degradam para uma mensagem clara — nunca derrubam o socket.
/// </summary>
public sealed class TradeService
{
    private const string TradeApi = "https://www.pathofexile.com/api/trade2";
    private const string NinjaCurrency =
        "https://poe.ninja/poe2/api/economy/exchange/current/overview?league={0}&type=Currency";
    private const string BrowserUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) pob2-companion/1.0 (+price-check; contact: pob2-mcp)";
    private static readonly TimeSpan CurrencyTtl = TimeSpan.FromMinutes(10);
    private static readonly string[] NonChallenge = { "standard", "hardcore", "ruthless", "ssf", "solo self-found" };

    // Moedas principais mostradas na tabela (nome exato do poe.ninja), da mais valiosa p/ a mais comum.
    private static readonly string[] CuratedCurrencies =
    {
        "Mirror of Kalandra", "Divine Orb", "Perfect Jeweller's Orb", "Orb of Annulment", "Chaos Orb",
        "Exalted Orb", "Vaal Orb", "Regal Orb", "Orb of Alchemy", "Gemcutter's Prism", "Artificer's Orb",
        "Orb of Chance", "Orb of Augmentation", "Orb of Transmutation",
    };

    private readonly HttpClient _http;
    private readonly PoeAccount _account;
    private readonly NetWorthStore _netWorth;
    private readonly ILogger<TradeService> _logger;
    private readonly string _configLeague;
    private readonly string _sessidPath;
    private readonly string _lastTradePath;

    private string? _league;
    private object? _currencyCache;
    private DateTime _currencyAtUtc = DateTime.MinValue;
    private DateTime _lastTradeCallUtc = DateTime.MinValue;
    private Dictionary<string, double>? _valueMap; // nome da currency → valor em Exalted (poe.ninja, todos)
    private DateTime _valueMapAtUtc = DateTime.MinValue;
    private object? _netWorthCache;
    private DateTime _netWorthAtUtc = DateTime.MinValue;

    public TradeService(IOptions<CompanionOptions> options, PoeAccount account, NetWorthStore netWorth, ILogger<TradeService> logger)
    {
        _account = account;
        _netWorth = netWorth;
        _logger = logger;
        _configLeague = options.Value.League ?? "";
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _sessidPath = Path.Combine(appData, "pob2-mcp", "poesessid.txt");
        _lastTradePath = Path.Combine(appData, "pob2-mcp", "last-trade.json");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUa);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    // ---- Cotações (poe.ninja, base Exalted) ----------------------------------------------------
    public async Task<object> GetCurrenciesAsync(CancellationToken ct)
    {
        if (_currencyCache is not null && DateTime.UtcNow - _currencyAtUtc < CurrencyTtl) return _currencyCache;
        var league = await ResolveLeagueAsync(ct).ConfigureAwait(false);
        try
        {
            var url = string.Format(NinjaCurrency, Uri.EscapeDataString(league));
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new { type = "trade-currencies", error = $"poe.ninja retornou {(int)resp.StatusCode}." };
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // core.rates.exalted = quantos Exalted valem 1 Divine (base do poe.ninja é Divine).
            double exaltedPerDivine = 0;
            if (root.TryGetProperty("core", out var core) && core.TryGetProperty("rates", out var rates)
                && rates.TryGetProperty("exalted", out var ex) && ex.TryGetDouble(out var exr))
                exaltedPerDivine = exr;

            // id → nome (items[]) e id → valor em Divine (lines[].primaryValue)
            var names = new Dictionary<string, string>();
            if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var it in items.EnumerateArray())
                    if (it.TryGetProperty("id", out var id) && it.TryGetProperty("name", out var nm))
                        names[id.GetString() ?? ""] = nm.GetString() ?? "";

            var list = new List<(string name, double value, double divine)>();
            if (root.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
                foreach (var ln in lines.EnumerateArray())
                {
                    var id = ln.TryGetProperty("id", out var lid) ? lid.GetString() ?? "" : "";
                    if (!names.TryGetValue(id, out var name) || !CuratedCurrencies.Contains(name)) continue;
                    if (!ln.TryGetProperty("primaryValue", out var pv) || !pv.TryGetDouble(out var divineValue)) continue;
                    var exaltedValue = exaltedPerDivine > 0 ? divineValue * exaltedPerDivine : divineValue;
                    list.Add((name, Math.Round(exaltedValue, 2), divineValue));
                }

            list.Sort((a, b) => b.value.CompareTo(a.value));
            _currencyCache = new
            {
                type = "trade-currencies", league, @base = "exalted",
                items = list.Select(x => new { name = x.name, value = x.value, divine = Math.Round(x.divine, 4) }).ToArray(),
            };
            _currencyAtUtc = DateTime.UtcNow;
            return _currencyCache;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao buscar cotações do poe.ninja.");
            return new { type = "trade-currencies", error = "não consegui buscar as cotações agora." };
        }
    }

    // ---- Minhas listagens (trade2, filtro pela própria conta) ----------------------------------
    public async Task<object> GetMyListingsAsync(CancellationToken ct)
    {
        var sessid = ReadSessid();
        if (string.IsNullOrWhiteSpace(sessid))
            return new { type = "trade-listings", error = "Conecte sua conta do trade (botão \"conectar trade\")." };
        var account = await _account.GetAccountNameAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(account))
            return new { type = "trade-listings", error = "Faça login GGG (Assist) para eu saber sua conta." };
        var league = await ResolveLeagueAsync(ct).ConfigureAwait(false);

        // filtro "vendedor = eu", qualquer status (inclui offline), mais barato primeiro
        var query = new
        {
            query = new
            {
                status = new { option = "any" },
                filters = new { trade_filters = new { filters = new { account = new { input = account } } } },
            },
            sort = new { price = "asc" },
        };
        try
        {
            var (ok, err, searchId, ids) = await SearchAsync(league, query, sessid!, ct).ConfigureAwait(false);
            if (!ok) return new { type = "trade-listings", error = err };
            var listings = ids.Count == 0
                ? Array.Empty<object>()
                : await FetchAsync(ids.Take(20).ToList(), searchId!, sessid!, ct).ConfigureAwait(false);
            return new
            {
                type = "trade-listings", league, account, listings,
                searchUrl = $"https://www.pathofexile.com/trade2/search/poe2/{Uri.EscapeDataString(league)}/{searchId}",
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao buscar minhas listagens.");
            return new { type = "trade-listings", error = "não consegui buscar suas listagens agora." };
        }
    }

    // ---- Net worth: currency das abas PÚBLICAS (account=eu, categoria currency) × preços poe.ninja --
    /// <summary>
    /// Soma os stacks de currency listados nas abas públicas da conta (busca account=eu + categoria
    /// currency), valora com os preços do poe.ninja e registra um snapshot para o "ganho". Só enxerga
    /// abas PÚBLICAS — currency em aba privada fica de fora. Cacheado ~5 min (a leitura é pesada:
    /// ~15 fetches). Cap de 100 stacks (limite do result do trade2). Retorna erro claro em qualquer falha.
    /// </summary>
    public async Task<object> GetNetWorthAsync(CancellationToken ct)
    {
        if (_netWorthCache is not null && DateTime.UtcNow - _netWorthAtUtc < TimeSpan.FromMinutes(5)) return _netWorthCache;
        var sessid = ReadSessid();
        if (string.IsNullOrWhiteSpace(sessid))
            return new { type = "networth", error = "Conecte sua conta do trade (botão \"conectar trade\")." };
        var account = await _account.GetAccountNameAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(account))
            return new { type = "networth", error = "Faça login GGG (Assist) para eu saber sua conta." };
        var league = await ResolveLeagueAsync(ct).ConfigureAwait(false);

        // account=eu + categoria currency → só os stacks de currency que estão em aba pública.
        var query = new
        {
            query = new
            {
                status = new { option = "any" },
                filters = new
                {
                    trade_filters = new { filters = new { account = new { input = account } } },
                    type_filters = new { filters = new { category = new { option = "currency" } } },
                },
            },
        };
        try
        {
            var (ok, err, searchId, ids) = await SearchAsync(league, query, sessid!, ct).ConfigureAwait(false);
            if (!ok) return new { type = "networth", error = err };
            var holdings = ids.Count == 0
                ? new Dictionary<string, long>()
                : await FetchCurrencyAsync(ids, searchId!, sessid!, ct).ConfigureAwait(false);
            var values = await GetCurrencyValueMapAsync(ct).ConfigureAwait(false);

            double total = 0;
            var rows = new List<(string name, long qty, double unit, double value)>();
            foreach (var kv in holdings)
            {
                var unit = values.GetValueOrDefault(kv.Key, 0);
                var val = unit * kv.Value;
                total += val;
                rows.Add((kv.Key, kv.Value, unit, val));
            }
            var items = rows.OrderByDescending(r => r.value)
                .Select(r => new { name = r.name, qty = r.qty, unit = Math.Round(r.unit, 3), value = Math.Round(r.value, 2) })
                .ToList();
            var (gained, sinceMin) = _netWorth.Record(total);

            _netWorthCache = new
            {
                type = "networth", league, account,
                totalExalted = Math.Round(total, 1), count = holdings.Count, capped = ids.Count >= 100,
                gainedExalted = Math.Round(gained, 1), sinceMinutes = Math.Round(sinceMin, 0),
                items,
            };
            _netWorthAtUtc = DateTime.UtcNow;
            return _netWorthCache;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao calcular net worth.");
            return new { type = "networth", error = "não consegui ler sua currency agora." };
        }
    }

    // Busca (fetch) os stacks e agrega quantidade por nome de currency (soma stackSize).
    private async Task<Dictionary<string, long>> FetchCurrencyAsync(List<string> ids, string searchId, string sessid, CancellationToken ct)
    {
        var holdings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ids.Count; i += 10)
        {
            var chunk = ids.GetRange(i, Math.Min(10, ids.Count - i));
            await SpaceTradeCallAsync(ct).ConfigureAwait(false);
            var url = $"{TradeApi}/fetch/{string.Join(',', chunk)}?query={Uri.EscapeDataString(searchId)}&realm=poe2";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("Cookie", $"POESESSID={sessid}");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) break;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var res) || res.ValueKind != JsonValueKind.Array) continue;
            foreach (var r in res.EnumerateArray())
            {
                if (!r.TryGetProperty("item", out var it) || it.ValueKind != JsonValueKind.Object) continue;
                var name = it.TryGetProperty("typeLine", out var tl) ? tl.GetString()
                    : it.TryGetProperty("baseType", out var bt) ? bt.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var stack = it.TryGetProperty("stackSize", out var ss) && ss.TryGetInt64(out var sv) ? sv : 1;
                holdings[name!] = holdings.GetValueOrDefault(name!) + stack;
            }
        }
        return holdings;
    }

    // Mapa nome→valor em Exalted de TODAS as currencies do poe.ninja (não só as curadas). Cacheado.
    private async Task<Dictionary<string, double>> GetCurrencyValueMapAsync(CancellationToken ct)
    {
        if (_valueMap is not null && DateTime.UtcNow - _valueMapAtUtc < CurrencyTtl) return _valueMap;
        var league = await ResolveLeagueAsync(ct).ConfigureAwait(false);
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var url = string.Format(NinjaCurrency, Uri.EscapeDataString(league));
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return map;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            double exaltedPerDivine = 0;
            if (root.TryGetProperty("core", out var core) && core.TryGetProperty("rates", out var rates)
                && rates.TryGetProperty("exalted", out var ex) && ex.TryGetDouble(out var exr))
                exaltedPerDivine = exr;
            var names = new Dictionary<string, string>();
            if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var it in items.EnumerateArray())
                    if (it.TryGetProperty("id", out var id) && it.TryGetProperty("name", out var nm))
                        names[id.GetString() ?? ""] = nm.GetString() ?? "";
            if (root.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
                foreach (var ln in lines.EnumerateArray())
                {
                    var id = ln.TryGetProperty("id", out var lid) ? lid.GetString() ?? "" : "";
                    if (!names.TryGetValue(id, out var name) || string.IsNullOrEmpty(name)) continue;
                    if (!ln.TryGetProperty("primaryValue", out var pv) || !pv.TryGetDouble(out var divineValue)) continue;
                    map[name] = exaltedPerDivine > 0 ? divineValue * exaltedPerDivine : divineValue; // base do ninja é Divine
                }
            map["Exalted Orb"] = 1; // a própria base
            _valueMap = map;
            _valueMapAtUtc = DateTime.UtcNow;
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha ao montar mapa de valores de currency."); }
        return map;
    }

    // ---- Sugestões do assistente (arquivo-ponte gravado pela MCP tool trade_search) -------------
    public object GetLatest()
    {
        try
        {
            if (!File.Exists(_lastTradePath)) return new { type = "trade-latest", listings = Array.Empty<object>() };
            var json = File.ReadAllText(_lastTradePath);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? median = null;
            if (r.TryGetProperty("median", out var md) && md.ValueKind == JsonValueKind.Object
                && md.TryGetProperty("amount", out var ma) && md.TryGetProperty("currency", out var mc))
                median = $"{ma} {mc.GetString()}";
            return new
            {
                type = "trade-latest",
                ts = r.TryGetProperty("ts", out var ts) ? ts.GetString() : null,
                searchUrl = r.TryGetProperty("search_url", out var su) ? su.GetString() : null,
                median,
                listings = r.TryGetProperty("listings", out var ls) && ls.ValueKind == JsonValueKind.Array
                    ? ls.EnumerateArray().Select(MapListing).ToArray()
                    : Array.Empty<object>(),
            };
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao ler last-trade.json.");
            return new { type = "trade-latest", listings = Array.Empty<object>() };
        }
    }

    // ---- trade2 low-level -----------------------------------------------------------------------
    private async Task<(bool ok, string? err, string? id, List<string> ids)> SearchAsync(
        string league, object query, string sessid, CancellationToken ct)
    {
        await SpaceTradeCallAsync(ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{TradeApi}/search/poe2/{Uri.EscapeDataString(league)}")
        {
            Content = new StringContent(JsonSerializer.Serialize(query), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("Cookie", $"POESESSID={sessid}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return (false, "Sessão do trade expirada — reconecte (botão \"conectar trade\").", null, new());
        if ((int)resp.StatusCode == 429)
            return (false, "Trade limitou as requisições — tente de novo em instantes.", null, new());
        if (!resp.IsSuccessStatusCode) return (false, $"trade retornou {(int)resp.StatusCode}.", null, new());

        using var doc = JsonDocument.Parse(body);
        var id = doc.RootElement.TryGetProperty("id", out var sid) ? sid.GetString() : null;
        var ids = new List<string>();
        if (doc.RootElement.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Array)
            foreach (var x in res.EnumerateArray()) { var s = x.GetString(); if (s != null) ids.Add(s); }
        return (true, null, id, ids);
    }

    private async Task<object[]> FetchAsync(List<string> ids, string searchId, string sessid, CancellationToken ct)
    {
        var outp = new List<object>();
        for (var i = 0; i < ids.Count; i += 10)
        {
            var chunk = ids.GetRange(i, Math.Min(10, ids.Count - i));
            await SpaceTradeCallAsync(ct).ConfigureAwait(false);
            var url = $"{TradeApi}/fetch/{string.Join(',', chunk)}?query={Uri.EscapeDataString(searchId)}&realm=poe2";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("Cookie", $"POESESSID={sessid}");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) break;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Array)
                foreach (var r in res.EnumerateArray()) outp.Add(MapListing(r));
        }
        return outp.ToArray();
    }

    // aceita tanto o formato cru do trade2 (listing/item) quanto o já-achatado do last-trade.json
    private static object MapListing(JsonElement r)
    {
        if (r.TryGetProperty("item_name", out _) || r.TryGetProperty("whisper", out var w0) && !r.TryGetProperty("listing", out _))
        {
            return new
            {
                price = Str(r, "price"), item_name = Str(r, "item_name"),
                account = Str(r, "account"), whisper = Str(r, "whisper"),
                mods = r.TryGetProperty("mods", out var m) && m.ValueKind == JsonValueKind.Array
                    ? m.EnumerateArray().Select(x => x.GetString()).Where(x => x != null).ToArray() : Array.Empty<string?>(),
            };
        }
        var listing = r.TryGetProperty("listing", out var l) ? l : default;
        var item = r.TryGetProperty("item", out var it) ? it : default;
        string? price = null;
        if (listing.ValueKind == JsonValueKind.Object && listing.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            var amt = p.TryGetProperty("amount", out var a) ? a.ToString() : null;
            var cur = p.TryGetProperty("currency", out var c) ? c.GetString() : null;
            if (amt != null) price = $"{amt} {cur}";
        }
        var mods = new List<string>();
        if (item.ValueKind == JsonValueKind.Object)
            foreach (var key in new[] { "explicitMods", "runeMods", "implicitMods" })
                if (item.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var mm in arr.EnumerateArray())
                    {
                        // PoE2 trade2: um mod pode vir como string OU como objeto {description, hash, mods}.
                        var s = mm.ValueKind switch
                        {
                            JsonValueKind.String => mm.GetString(),
                            JsonValueKind.Object => mm.TryGetProperty("description", out var d) ? d.GetString() : null,
                            _ => null,
                        };
                        if (!string.IsNullOrEmpty(s)) mods.Add(s!);
                    }
        return new
        {
            price,
            item_name = item.ValueKind == JsonValueKind.Object
                ? (item.TryGetProperty("name", out var nm) && !string.IsNullOrEmpty(nm.GetString()) ? nm.GetString()
                   : item.TryGetProperty("typeLine", out var tl) ? tl.GetString() : "?")
                : "?",
            account = listing.ValueKind == JsonValueKind.Object && listing.TryGetProperty("account", out var ac)
                && ac.TryGetProperty("name", out var an) ? an.GetString() : null,
            whisper = listing.ValueKind == JsonValueKind.Object && listing.TryGetProperty("whisper", out var wp) ? wp.GetString() : null,
            mods = mods.Take(6).ToArray(),
        };
    }

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // intervalo mínimo entre chamadas ao trade2 (respeito básico ao rate-limit do GGG)
    private async Task SpaceTradeCallAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow - _lastTradeCallUtc;
        if (since < TimeSpan.FromMilliseconds(1300))
            await Task.Delay(TimeSpan.FromMilliseconds(1300) - since, ct).ConfigureAwait(false);
        _lastTradeCallUtc = DateTime.UtcNow;
    }

    private string? ReadSessid()
    {
        try { return File.Exists(_sessidPath) ? File.ReadAllText(_sessidPath).Trim() : null; }
        catch { return null; }
    }

    private async Task<string> ResolveLeagueAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_configLeague)) return _configLeague;
        if (!string.IsNullOrWhiteSpace(_league)) return _league!;
        try
        {
            using var resp = await _http.GetAsync($"{TradeApi}/data/leagues", ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var lg in arr.EnumerateArray())
                    {
                        var id = lg.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                        if (id.Length > 0 && !NonChallenge.Any(t => id.ToLowerInvariant().Contains(t))) { _league = id; return id; }
                    }
            }
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha ao resolver liga; usando Standard."); }
        _league = "Standard";
        return _league;
    }
}
