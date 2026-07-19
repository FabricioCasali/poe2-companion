using System.Text;
using System.Text.Json;

namespace PoeCompanion.Service.Scars;

/// <summary>
/// Livro de cicatrizes: acumula, por personagem e de forma PERMANENTE, os traços forjados pelas
/// mortes, e monta os blocos que enviesam o Lore (voz) e o Assist (coaching). Espelha o
/// <c>VisitedAreasStore</c> em forma: mapa JSON pequeno sob %LOCALAPPDATA%, thread-safe.
///
/// Idempotência contra o replay: o serviço relê o Client.txt inteiro a cada boot, então as mortes
/// passam de novo por aqui. Guardamos o timestamp da última morte contada por char e só avançamos
/// contadores para mortes com Ts ESTRITAMENTE maior — um personagem não morre duas vezes no mesmo
/// segundo (o respawn leva mais que isso), então nenhuma morte real é perdida.
/// </summary>
public sealed class ScarBook
{
    private sealed class CharScars
    {
        public List<Scar> Scars { get; set; } = new();
        public Dictionary<string, int> DeathsByBoss { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> DeathsByArea { get; set; } = new(StringComparer.Ordinal);
        public int TotalDeaths { get; set; }
        public List<long> RecentDeathTicks { get; set; } = new();
        public long LastDeathTicks { get; set; }
    }

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, CharScars> _map;

    public ScarBook(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "scars.json");
        _map = Load();
    }

    /// <summary>Registra uma morte e retorna as cicatrizes recém-forjadas (para narração/UI futura).
    /// Idempotente: ignora mortes já contadas (replay/restart).</summary>
    public IReadOnlyList<Scar> OnDeath(DeathContext ctx)
    {
        if (string.IsNullOrWhiteSpace(ctx.Character)) return Array.Empty<Scar>();
        lock (_lock)
        {
            var cs = Get(ctx.Character);
            if (ctx.Ts.Ticks <= cs.LastDeathTicks) return Array.Empty<Scar>(); // replay/dup
            cs.LastDeathTicks = ctx.Ts.Ticks;
            cs.TotalDeaths++;

            var born = new List<Scar>();

            // Primeiro Sangue — a primeira morte do personagem (marco, sempre memorável).
            if (cs.TotalDeaths == 1 && !Has(cs, "first-blood", ""))
                born.Add(new Scar("first-blood", "", "", ctx.BornAt, ctx.Ts));

            // Nêmese — mortes repetidas ao MESMO chefe (inferido pela fala capturada perto da morte).
            if (!string.IsNullOrWhiteSpace(ctx.NearbyBoss))
            {
                var boss = ctx.NearbyBoss!;
                var n = cs.DeathsByBoss[boss] = cs.DeathsByBoss.GetValueOrDefault(boss) + 1;
                if (n >= ScarCatalog.NemesisAt && !Has(cs, "nemesis", boss))
                    born.Add(new Scar("nemesis", boss, boss, ctx.BornAt, ctx.Ts));
            }

            // Solo Amaldiçoado — mortes concentradas na mesma área (dedupe por código; rótulo p/ exibir).
            var areaKey = !string.IsNullOrWhiteSpace(ctx.AreaCode) ? ctx.AreaCode! : ctx.AreaLabel;
            if (!string.IsNullOrWhiteSpace(areaKey))
            {
                var n = cs.DeathsByArea[areaKey] = cs.DeathsByArea.GetValueOrDefault(areaKey) + 1;
                if (n >= ScarCatalog.CursedAt && !Has(cs, "cursed-ground", areaKey))
                    born.Add(new Scar("cursed-ground", ctx.AreaLabel, areaKey, ctx.BornAt, ctx.Ts));
            }

            // Espiral — várias mortes numa janela curta (death-spiral). Permanente uma vez forjada.
            cs.RecentDeathTicks.Add(ctx.Ts.Ticks);
            var cutoff = ctx.Ts.AddMinutes(-ScarCatalog.SpiralWindowMinutes).Ticks;
            cs.RecentDeathTicks.RemoveAll(t => t < cutoff);
            if (cs.RecentDeathTicks.Count >= ScarCatalog.SpiralCount && !Has(cs, "spiral", ""))
                born.Add(new Scar("spiral", "", "", ctx.BornAt, ctx.Ts));

            if (born.Count > 0)
            {
                cs.Scars.AddRange(born);
                Save();
            }
            return born;
        }
    }

    /// <summary>Arco de redenção: o chefe que te marcou tombou → a nêmese vira "Vingança Consumada".
    /// Retorna a cicatriz convertida, ou null se não havia nêmese ativa para aquele chefe.</summary>
    public Scar? OnBossKilled(string character, string bossName)
    {
        if (string.IsNullOrWhiteSpace(character) || string.IsNullOrWhiteSpace(bossName)) return null;
        lock (_lock)
        {
            var cs = Get(character);
            var i = cs.Scars.FindIndex(s =>
                s.Id == "nemesis" && !s.Avenged && string.Equals(s.CauseKey, bossName, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return null;
            var avenged = cs.Scars[i] with { Avenged = true };
            cs.Scars[i] = avenged;
            Save();
            return avenged;
        }
    }

    /// <summary>As cicatrizes de um personagem (mais recentes por último), para UI/Agora.</summary>
    public IReadOnlyList<Scar> For(string? character)
    {
        if (string.IsNullOrWhiteSpace(character)) return Array.Empty<Scar>();
        lock (_lock)
            return _map.TryGetValue(character!, out var cs) ? cs.Scars.ToList() : Array.Empty<Scar>();
    }

    /// <summary>Bloco de contexto para o prompt do LORE (coloração da voz). "" quando não há cicatrizes.</summary>
    public string LoreBlock(string? character)
    {
        var scars = For(character);
        if (scars.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("CICATRIZES DO PERSONAGEM (memórias permanentes que devem COLORIR a voz — sutis, ")
          .Append("nunca o assunto principal, e sempre dentro da fronteira de progresso):");
        foreach (var s in scars)
            sb.Append("\n  - ").Append(s.Title).Append(" — ").Append(ScarCatalog.LoreLine(s));
        return sb.ToString();
    }

    /// <summary>Bloco de contexto para o prompt do ASSIST (viés de coaching). "" quando não há viés.</summary>
    public string AssistBlock(string? character)
    {
        var lines = For(character).Select(ScarCatalog.AssistLine).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("PADRÕES DE MORTE DO JOGADOR (use como VIÉS ao priorizar sugestões; não invente números):");
        foreach (var l in lines) sb.Append("\n  - ").Append(l);
        return sb.ToString();
    }

    private CharScars Get(string character)
    {
        if (!_map.TryGetValue(character, out var cs)) _map[character] = cs = new CharScars();
        return cs;
    }

    private static bool Has(CharScars cs, string id, string causeKey) =>
        cs.Scars.Any(s => s.Id == id && string.Equals(s.CauseKey, causeKey, StringComparison.OrdinalIgnoreCase));

    private Dictionary<string, CharScars> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, CharScars>>(File.ReadAllText(_path));
                if (raw is not null) return new(raw, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { /* corrupt/old-format/missing → começa do zero */ }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_map));
        }
        catch { /* best-effort */ }
    }
}
