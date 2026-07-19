using System.Text.Json;

namespace PoeCompanion.Service.Usage;

/// <summary>Totais de uso por fonte (lore/assist/narração), acumulados desde sempre.</summary>
public sealed class SourceUsage
{
    public long Input { get; set; }
    public long Output { get; set; }
    public long CacheCreation { get; set; }
    public long CacheRead { get; set; }
    public double Cost { get; set; }
    public int Runs { get; set; }
}

/// <summary>Totais de um dia (todas as fontes juntas), para o histórico diário.</summary>
public sealed class DayUsage
{
    public long Input { get; set; }
    public long Output { get; set; }
    public double Cost { get; set; }
    public int Runs { get; set; }
}

/// <summary>
/// Contabiliza os tokens que a aplicação gasta chamando o <c>claude</c> CLI (Lore, Assist, Narração).
/// Cada run reporta o <c>usage</c> do <c>result</c> do stream-json (input/output + cache) e o custo
/// estimado. Guardamos totais por FONTE e por DIA (persistidos) + um total da SESSÃO (em memória).
/// Thread-safe. Molde dos outros stores. Números do CLI de assinatura: tokens são reais; o custo é a
/// estimativa que o próprio CLI reporta (equivalente de API), útil como ordem de grandeza.
/// </summary>
public sealed class UsageStore
{
    private sealed class Persisted
    {
        public Dictionary<string, SourceUsage> BySource { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DayUsage> ByDay { get; set; } = new(StringComparer.Ordinal);
        // buckets por HORA ("yyyy-MM-dd HH") → janela rolante de 24h que SOBREVIVE a restarts.
        public Dictionary<string, DayUsage> ByHour { get; set; } = new(StringComparer.Ordinal);
    }

    private const int MaxDays = 90;   // mantém ~3 meses de histórico diário
    private const int MaxHours = 72;  // ~3 dias de buckets horários (cobre a janela de 24h com folga)
    private const string HourFmt = "yyyy-MM-dd HH";

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Persisted _data;

    // sessão (desde o boot do serviço) — não persistida
    private long _sInput, _sOutput;
    private double _sCost;
    private int _sRuns;

    public UsageStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "usage.json");
        _data = Load();
    }

    /// <summary>Registra o uso de um run do CLI, atribuído à fonte (lore/assist/narration).</summary>
    public void Record(string source, long input, long output, long cacheCreation, long cacheRead, double cost)
    {
        if (string.IsNullOrWhiteSpace(source)) source = "outro";
        // ignora um result sem nenhum token (nada a contar)
        if (input == 0 && output == 0 && cacheCreation == 0 && cacheRead == 0 && cost == 0) return;
        lock (_lock)
        {
            if (!_data.BySource.TryGetValue(source, out var s)) _data.BySource[source] = s = new SourceUsage();
            s.Input += input; s.Output += output; s.CacheCreation += cacheCreation; s.CacheRead += cacheRead;
            s.Cost += cost; s.Runs++;

            var now = DateTime.Now;
            var day = now.ToString("yyyy-MM-dd");
            if (!_data.ByDay.TryGetValue(day, out var d)) _data.ByDay[day] = d = new DayUsage();
            d.Input += input; d.Output += output; d.Cost += cost; d.Runs++;
            PruneDays();

            var hour = now.ToString(HourFmt);
            if (!_data.ByHour.TryGetValue(hour, out var h)) _data.ByHour[hour] = h = new DayUsage();
            h.Input += input; h.Output += output; h.Cost += cost; h.Runs++;
            PruneHours();

            _sInput += input; _sOutput += output; _sCost += cost; _sRuns++;
            Save();
        }
    }

    /// <summary>Resumo para a UI: por fonte, total geral, hoje e a sessão atual.</summary>
    public object Summary()
    {
        lock (_lock)
        {
            var bySource = _data.BySource
                .OrderByDescending(kv => kv.Value.Input + kv.Value.Output)
                .Select(kv => new
                {
                    source = kv.Key,
                    input = kv.Value.Input, output = kv.Value.Output,
                    cacheCreation = kv.Value.CacheCreation, cacheRead = kv.Value.CacheRead,
                    cost = Math.Round(kv.Value.Cost, 4), runs = kv.Value.Runs,
                }).ToList();

            var total = new
            {
                input = _data.BySource.Values.Sum(v => v.Input),
                output = _data.BySource.Values.Sum(v => v.Output),
                cacheCreation = _data.BySource.Values.Sum(v => v.CacheCreation),
                cacheRead = _data.BySource.Values.Sum(v => v.CacheRead),
                cost = Math.Round(_data.BySource.Values.Sum(v => v.Cost), 4),
                runs = _data.BySource.Values.Sum(v => v.Runs),
            };

            var todayKey = DateTime.Now.ToString("yyyy-MM-dd");
            var td = _data.ByDay.GetValueOrDefault(todayKey) ?? new DayUsage();
            var today = new { input = td.Input, output = td.Output, cost = Math.Round(td.Cost, 4), runs = td.Runs };

            var session = new { input = _sInput, output = _sOutput, cost = Math.Round(_sCost, 4), runs = _sRuns };

            // Janela rolante de 24h (PERSISTIDA — sobrevive a restarts): soma dos buckets da última hora×24.
            var cutoff = DateTime.Now.AddHours(-24).ToString(HourFmt);
            long h24In = 0, h24Out = 0; double h24Cost = 0; int h24Runs = 0;
            foreach (var kv in _data.ByHour)
                if (string.CompareOrdinal(kv.Key, cutoff) >= 0)
                {
                    h24In += kv.Value.Input; h24Out += kv.Value.Output; h24Cost += kv.Value.Cost; h24Runs += kv.Value.Runs;
                }
            var last24h = new { input = h24In, output = h24Out, cost = Math.Round(h24Cost, 4), runs = h24Runs };

            var days = _data.ByDay.OrderByDescending(kv => kv.Key).Take(14)
                .Select(kv => new { day = kv.Key, input = kv.Value.Input, output = kv.Value.Output, cost = Math.Round(kv.Value.Cost, 4), runs = kv.Value.Runs })
                .ToList();

            return new { type = "usage", bySource, total, today, last24h, session, days };
        }
    }

    private void PruneDays()
    {
        if (_data.ByDay.Count <= MaxDays) return;
        foreach (var old in _data.ByDay.Keys.OrderByDescending(k => k).Skip(MaxDays).ToList())
            _data.ByDay.Remove(old);
    }

    private void PruneHours()
    {
        if (_data.ByHour.Count <= MaxHours) return;
        foreach (var old in _data.ByHour.Keys.OrderByDescending(k => k).Skip(MaxHours).ToList())
            _data.ByHour.Remove(old);
    }

    private Persisted Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var raw = JsonSerializer.Deserialize<Persisted>(File.ReadAllText(_path));
                if (raw is not null)
                    return new Persisted
                    {
                        BySource = new(raw.BySource ?? new(), StringComparer.OrdinalIgnoreCase),
                        ByDay = new(raw.ByDay ?? new(), StringComparer.Ordinal),
                        ByHour = new(raw.ByHour ?? new(), StringComparer.Ordinal),
                    };
            }
        }
        catch { /* corrupt/missing → começa do zero */ }
        return new Persisted();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_data));
        }
        catch { /* best-effort */ }
    }
}
