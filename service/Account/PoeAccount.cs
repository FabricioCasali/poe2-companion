using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace PoeCompanion.Service.Account;

/// <summary>One character on the player's account, from the official GGG API.</summary>
public sealed record AccountCharacter(string Name, int Level, string Class, string League, long Experience = 0);

/// <summary>
/// Reads the account's PoE2 character list from the official GGG API — the same source the
/// pob_mcp uses, reusing its cached OAuth token at %LOCALAPPDATA%/pob2-mcp/token.json. This is
/// how we learn about characters the Client.txt can't name: a brand-new level-1 char shows up
/// here instantly. If the cached access token is near expiry we refresh it ourselves with the
/// public client_id "pob" (Path of Building's registered GGG client) and write it back.
///
/// ToS-safe: official OAuth API only, no memory reading. Results are cached to respect GGG's
/// rate limits; any failure (no login, expired session, network) degrades to an empty list, so
/// callers fall back to log-derived detection.
/// </summary>
public sealed class PoeAccount
{
    private const string ApiBase = "https://api.pathofexile.com";
    private const string TokenUrl = "https://www.pathofexile.com/oauth/token";
    private const string ClientId = "pob";
    // GGG wants a descriptive UA with contact info — match the pob_mcp's exactly.
    private const string UserAgent = "OAuth pob/1.0 (contact: pob2-mcp) StrictMode";
    // i18n — PRESSUPOSTO: não enviamos Accept-Language, então a API GGG responde em INGLÊS
    // (nomes de gema, TAGS e quest_stats). É por isso que o cruzamento com o catálogo (GemCatalog,
    // em inglês) e com os templates de quest funciona INDEPENDENTE do idioma do jogo. Se um dia a
    // GGG localizar essas respostas, gem-tags E quest-status quebram juntos — sem o jogo mudar de
    // idioma. Mantido em inglês de propósito; não adicione Accept-Language sem revisar esse acoplamento.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(120);

    private readonly string _tokenPath;
    private readonly HttpClient _http;
    private readonly ILogger<PoeAccount> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _detailGate = new(1, 1);
    private readonly SemaphoreSlim _tokenGate = new(1, 1); // serializa o refresh do token OAuth (single-use)
    private readonly TimeSpan _detailMinSpacing;
    private readonly TimeSpan _detailCacheTtl;

    private IReadOnlyList<AccountCharacter> _cache = Array.Empty<AccountCharacter>();
    private DateTime _cachedAtUtc = DateTime.MinValue;
    private readonly Dictionary<string, (BuildSnapshot Snap, DateTime AtUtc)> _detailCache = new();
    private DateTime _lastDetailCallUtc = DateTime.MinValue;

    // Orçamento de rate limit, lido dos headers X-Rate-Limit-*-State da última resposta (GGG aplica o
    // limite por conta/IP/cliente). _rateRemaining = a MENOR folga (limite − usado) entre todas as
    // regras; _rateRestrictedUntilUtc = quando uma restrição ativa termina. Usado por HasRateBudget
    // pra decidir se dá pra fazer um poll imediato ao suspeitar de troca de char.
    private int _rateRemaining = int.MaxValue;
    private DateTime _rateRestrictedUntilUtc = DateTime.MinValue;

    public PoeAccount(IOptions<CompanionOptions> options, ILogger<PoeAccount> logger)
    {
        _logger = logger;
        var opts = options.Value;
        _tokenPath = string.IsNullOrWhiteSpace(opts.PoeTokenPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "pob2-mcp", "token.json")
            : opts.PoeTokenPath;
        _detailMinSpacing = TimeSpan.FromSeconds(Math.Max(1, opts.BuildPollMinSpacingSeconds));
        _detailCacheTtl = TimeSpan.FromSeconds(Math.Max(1, opts.CharacterDetailCacheSeconds));
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    /// <summary>
    /// One character's full build snapshot, for diffing. Rate-limit-guarded: a fresh cached snapshot
    /// (&lt; CharacterDetailCacheSeconds) is returned as-is, and a real network call is skipped if the
    /// last one was under BuildPollMinSpacingSeconds ago (the bounce-in/out-of-town guard). Returns
    /// null only when there is no session and nothing cached.
    /// </summary>
    public async Task<BuildSnapshot?> GetCharacterAsync(string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (_detailCache)
            if (_detailCache.TryGetValue(name, out var hit) && DateTime.UtcNow - hit.AtUtc < _detailCacheTtl)
                return hit.Snap;

        await _detailGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BuildSnapshot? cached = null;
            lock (_detailCache)
                if (_detailCache.TryGetValue(name, out var hit))
                {
                    if (DateTime.UtcNow - hit.AtUtc < _detailCacheTtl) return hit.Snap;
                    cached = hit.Snap;
                }

            // Rate-limit guard: too soon since the last real call → reuse what we have.
            if (DateTime.UtcNow - _lastDetailCallUtc < _detailMinSpacing) return cached;

            var token = await GetValidTokenAsync(ct).ConfigureAwait(false);
            if (token is null) return cached;

            _lastDetailCallUtc = DateTime.UtcNow;
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/character/poe2/{Uri.EscapeDataString(name)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogInformation("Detalhe do personagem retornou {Status}.", (int)resp.StatusCode);
                return cached;
            }
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var el = doc.RootElement.TryGetProperty("character", out var ce) ? ce : doc.RootElement;
            var snap = BuildSnapshot.Parse(el);
            lock (_detailCache) _detailCache[name] = (snap, DateTime.UtcNow);
            return snap;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha ao buscar detalhe do personagem."); return null; }
        finally { _detailGate.Release(); }
    }

    private readonly Dictionary<string, (IReadOnlyList<EquippedItem> Items, DateTime AtUtc)> _equipCache = new();

    /// <summary>Os itens EQUIPADOS do personagem (para comparar com um item copiado). Cacheado ~1 min.
    /// Flasks/charms são omitidos. Lista vazia sem sessão/erro.</summary>
    public async Task<IReadOnlyList<EquippedItem>> GetEquipmentAsync(string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) return Array.Empty<EquippedItem>();
        lock (_equipCache)
            if (_equipCache.TryGetValue(name, out var hit) && DateTime.UtcNow - hit.AtUtc < _detailCacheTtl)
                return hit.Items;
        try
        {
            var token = await GetValidTokenAsync(ct).ConfigureAwait(false);
            if (token is null) return Array.Empty<EquippedItem>();
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/character/poe2/{Uri.EscapeDataString(name)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return Array.Empty<EquippedItem>();
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var c = doc.RootElement.TryGetProperty("character", out var ce) ? ce : doc.RootElement;
            var items = new List<EquippedItem>();
            if (c.TryGetProperty("equipment", out var eq) && eq.ValueKind == JsonValueKind.Array)
                foreach (var it in eq.EnumerateArray())
                {
                    var slot = it.TryGetProperty("inventoryId", out var iv) ? iv.GetString() : null;
                    if (string.IsNullOrEmpty(slot) || slot == "Flask") continue; // flasks/charms fora
                    items.Add(EquippedItem.Parse(it));
                }
            lock (_equipCache) _equipCache[name] = (items, DateTime.UtcNow);
            return items;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha ao buscar equipamento."); return Array.Empty<EquippedItem>(); }
    }

    private readonly Dictionary<string, (IReadOnlyList<BuildGem> Gems, DateTime AtUtc)> _skillCache = new();

    /// <summary>As gemas de habilidade ATIVAS da build (com seus suportes), para a ficha do Assist.
    /// Cacheado ~1 min. Lista vazia sem sessão/erro.</summary>
    public async Task<IReadOnlyList<BuildGem>> GetSkillsAsync(string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) return Array.Empty<BuildGem>();
        lock (_skillCache)
            if (_skillCache.TryGetValue(name, out var hit) && DateTime.UtcNow - hit.AtUtc < _detailCacheTtl)
                return hit.Gems;
        try
        {
            var token = await GetValidTokenAsync(ct).ConfigureAwait(false);
            if (token is null) return Array.Empty<BuildGem>();
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/character/poe2/{Uri.EscapeDataString(name)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return Array.Empty<BuildGem>();
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var c = doc.RootElement.TryGetProperty("character", out var ce) ? ce : doc.RootElement;
            var gems = new List<BuildGem>();
            if (c.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
                foreach (var g in sk.EnumerateArray())
                {
                    if (g.TryGetProperty("support", out var sup) && sup.ValueKind == JsonValueKind.True) continue; // só gemas ativas
                    gems.Add(BuildGem.Parse(g));
                }
            lock (_skillCache) _skillCache[name] = (gems, DateTime.UtcNow);
            return gems;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha ao buscar gemas."); return Array.Empty<BuildGem>(); }
    }

    private string? _accountName;

    /// <summary>
    /// The GGG account name (for the trade "seller = me" filter). From the OAuth profile endpoint
    /// (scope account:profile), cached for the process. Null if not logged in / on failure.
    /// </summary>
    public async Task<string?> GetAccountNameAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_accountName)) return _accountName;
        try
        {
            var token = await GetValidTokenAsync(ct).ConfigureAwait(false);
            if (token is null) return null;
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/profile");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) { _logger.LogInformation("Perfil retornou {Status}.", (int)resp.StatusCode); return null; }
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("name", out var n)) _accountName = n.GetString();
            return _accountName;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha ao buscar o nome da conta."); return null; }
    }

    /// <summary>The account's PoE2 characters (cached ~2 min). Empty if not logged in or on failure.</summary>
    public async Task<IReadOnlyList<AccountCharacter>> ListAsync(CancellationToken ct)
    {
        if (DateTime.UtcNow - _cachedAtUtc < CacheTtl) return _cache;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (DateTime.UtcNow - _cachedAtUtc < CacheTtl) return _cache; // filled while we waited
            var token = await GetValidTokenAsync(ct).ConfigureAwait(false);
            if (token is null) return _cache; // not logged in / refresh failed → keep last-known
            var list = await FetchAsync(token, ct).ConfigureAwait(false);
            if (list is not null) { _cache = list; _cachedAtUtc = DateTime.UtcNow; }
            return _cache;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha ao listar personagens da conta."); return _cache; }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Como <see cref="ListAsync"/>, mas IGNORA o cache de 120s — força um fetch novo pra atualizar o
    /// baseline de XP (e assim o <see cref="ApiCurrent"/>) na hora. Usado pelo poll imediato ao suspeitar
    /// de troca de char. Continua serializado pelo <c>_gate</c> e atualiza o orçamento de rate; o
    /// chamador DEVE checar <see cref="HasRateBudget"/> antes de chamar, pra não furar o rate limit.
    /// </summary>
    public async Task<IReadOnlyList<AccountCharacter>> ListNowAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var token = await GetValidTokenAsync(ct).ConfigureAwait(false);
            if (token is null) return _cache;
            var list = await FetchAsync(token, ct).ConfigureAwait(false);
            if (list is not null) { _cache = list; _cachedAtUtc = DateTime.UtcNow; }
            return _cache;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Falha no ListNow de personagens."); return _cache; }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Há folga no rate limit da API de personagens pra uma chamada IMEDIATA (fora do poll periódico)?
    /// Baseado nos headers X-Rate-Limit-*-State da última resposta. Conservador: exige uma margem
    /// (<paramref name="margin"/>) sobre o limite e nenhuma restrição ativa. Se nunca vimos headers
    /// (_rateRemaining = MaxValue), assume que há folga — a 1ª chamada ainda revela o estado real.
    /// </summary>
    public bool HasRateBudget(int margin = 2) =>
        DateTime.UtcNow >= _rateRestrictedUntilUtc && _rateRemaining > margin;

    /// <summary>Lê os headers X-Rate-Limit-*-State (conta/IP/cliente) e guarda a menor folga + qualquer
    /// restrição ativa. Cada header é "regra1,regra2,…", cada regra "usado:período:restritoPor". O limite
    /// (máximo) vem do header par sem "-State", no formato "máx:período:restrição".</summary>
    private void UpdateRateLimit(HttpResponseMessage resp)
    {
        var minRemaining = int.MaxValue;
        var restrictUntil = DateTime.MinValue;
        foreach (var policy in new[] { "Account", "Ip", "Client" })
        {
            var limits = ParseRules(resp, $"X-Rate-Limit-{policy}");
            var state = ParseRules(resp, $"X-Rate-Limit-{policy}-State");
            for (var i = 0; i < state.Count; i++)
            {
                var (used, _, activeRestrict) = state[i];
                if (activeRestrict > 0)
                {
                    var until = DateTime.UtcNow.AddSeconds(activeRestrict);
                    if (until > restrictUntil) restrictUntil = until;
                }
                var max = i < limits.Count ? limits[i].Max : 0;
                if (max > 0) minRemaining = Math.Min(minRemaining, max - used);
            }
        }
        if (minRemaining != int.MaxValue) _rateRemaining = minRemaining;
        _rateRestrictedUntilUtc = restrictUntil; // limpa quando não há restrição ativa
    }

    private static List<(int Max, int Period, int Restrict)> ParseRules(HttpResponseMessage resp, string header)
    {
        var rules = new List<(int, int, int)>();
        if (!resp.Headers.TryGetValues(header, out var values)) return rules;
        foreach (var raw in values)
            foreach (var rule in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = rule.Split(':');
                if (parts.Length >= 3
                    && int.TryParse(parts[0], out var a) && int.TryParse(parts[1], out var b) && int.TryParse(parts[2], out var c))
                    rules.Add((a, b, c));
            }
        return rules;
    }

    private async Task<IReadOnlyList<AccountCharacter>?> FetchAsync(string token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/character/poe2");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        UpdateRateLimit(resp); // atualiza o orçamento de rate a cada resposta (inclusive em 429)
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogInformation("API de personagens retornou {Status} — usando detecção pelo log.", (int)resp.StatusCode);
            return null;
        }
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("characters", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<AccountCharacter>();
        var result = new List<AccountCharacter>();
        foreach (var c in arr.EnumerateArray())
        {
            var name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;
            var level = c.TryGetProperty("level", out var l) && l.TryGetInt32(out var lv) ? lv : 0;
            var cls = c.TryGetProperty("class", out var cl) ? cl.GetString() ?? "" : "";
            var league = c.TryGetProperty("league", out var lg) ? lg.GetString() ?? "" : "";
            var xp = c.TryGetProperty("experience", out var ex) && ex.TryGetInt64(out var xv) ? xv : 0;
            result.Add(new AccountCharacter(name!, level, cls, league, xp));
        }

        // A API NÃO marca o char "atual" (campos: id,name,realm,class,league,level,experience). Mas o
        // char que você está JOGANDO é o que ganha XP entre dois fetches — sinal confiável, independe de
        // level-up. Comparamos com o snapshot anterior; quem mais subiu de XP é o ativo.
        long bestDelta = 0; string? active = null;
        foreach (var c in result)
        {
            if (_lastXp.TryGetValue(c.Name, out var prev) && c.Experience - prev > bestDelta)
            {
                bestDelta = c.Experience - prev;
                active = c.Name;
            }
            _lastXp[c.Name] = c.Experience;
        }
        if (active is not null)
        {
            _activeAtUtc = DateTime.UtcNow;                 // delta de XP visto AGORA → atividade fresca
            if (active != _activeName)
            {
                _activeName = active;
                _logger.LogInformation("[diag] char ativo pela API (ganho de XP): {Name}", active);
            }
        }
        return result;
    }

    private readonly Dictionary<string, long> _lastXp = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeName;
    private DateTime _activeAtUtc;

    /// <summary>O personagem que a API indica estar em jogo — aquele que ganhou XP no último fetch.</summary>
    public AccountCharacter? ApiCurrent =>
        _activeName is not null ? _cache.FirstOrDefault(c => string.Equals(c.Name, _activeName, StringComparison.OrdinalIgnoreCase)) : null;

    /// <summary>Quando o delta de XP que originou o <see cref="ApiCurrent"/> foi observado (UTC). Sticky junto
    /// com o ApiCurrent: se nenhum char ganha XP num fetch, NÃO é atualizado — o frescor envelhece de propósito.</summary>
    public DateTime? ApiCurrentAt => _activeName is not null ? _activeAtUtc : null;

    // ---- token: read cache, refresh if near expiry (like poe_oauth.get_valid_token), write back ----
    private sealed record TokenFile(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expiry")] double Expiry);

    private async Task<string?> GetValidTokenAsync(CancellationToken ct)
    {
        var tok = LoadToken();
        if (tok is null) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (tok.Expiry - now >= 30) return tok.AccessToken;

        // Refresh serializado: o refresh_token do OAuth é single-use. Sem o gate, chamadas
        // concorrentes (assist-status + trade na subida, cada uma por um lock diferente) gastam o
        // MESMO refresh_token — a 2ª volta 400 ("faça login") — e os dois SaveToken se atropelam no
        // token.json compartilhado com o pob_mcp. Re-checa após adquirir (outro caller pode ter renovado).
        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            tok = LoadToken();
            if (tok is null) return null;
            now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (tok.Expiry - now >= 30) return tok.AccessToken;

            var refreshed = await RefreshAsync(tok, ct).ConfigureAwait(false);
            if (refreshed is null) return null;
            SaveToken(refreshed);
            return refreshed.AccessToken;
        }
        finally { _tokenGate.Release(); }
    }

    private TokenFile? LoadToken()
    {
        try
        {
            return File.Exists(_tokenPath)
                ? JsonSerializer.Deserialize<TokenFile>(File.ReadAllText(_tokenPath))
                : null;
        }
        catch { return null; }
    }

    private void SaveToken(TokenFile t)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_tokenPath)!);
            File.WriteAllText(_tokenPath, JsonSerializer.Serialize(t));
        }
        catch { /* best-effort; the pob_mcp will re-auth if needed */ }
    }

    private async Task<TokenFile?> RefreshAsync(TokenFile tok, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tok.RefreshToken)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = ClientId,
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = tok.RefreshToken!,
                }),
            };
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogInformation("Refresh do token OAuth retornou {Status} — faça login pelo Assist.", (int)resp.StatusCode);
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("access_token", out var at)) return null;
            var access = at.GetString()!;
            var refresh = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : tok.RefreshToken;
            var expiresIn = root.TryGetProperty("expires_in", out var ei) && ei.TryGetInt32(out var e) ? e : 600;
            var expiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn;
            return new TokenFile(access, refresh, expiry);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Refresh do token falhou."); return null; }
    }
}
