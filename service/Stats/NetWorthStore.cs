using System.Text.Json;

namespace PoeCompanion.Service.Stats;

/// <summary>
/// Guarda uma série de snapshots de net worth (valor total de currency em Exalted) para calcular o
/// "ganho" ao longo do tempo. Global (não por char — currency é da conta). Persistido em JSON pequeno,
/// thread-safe. Amostrado quando o net worth é consultado (on-demand), então o diff é "desde a
/// referência mais antiga na janela".
/// </summary>
public sealed class NetWorthStore
{
    private const int MaxSnaps = 1000;
    private const int WindowMinutes = 120; // referência do "ganho": snapshot mais antigo dentro disso

    public sealed record Snap(DateTime Ts, double Total);

    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<Snap> _snaps;

    public NetWorthStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "networth.json");
        _snaps = Load();
    }

    /// <summary>Registra o total atual e devolve (ganho, minutos) desde a referência mais antiga da janela.</summary>
    public (double Gained, double SinceMinutes) Record(double total)
    {
        lock (_lock)
        {
            var now = DateTime.Now;
            // referência: o snapshot mais antigo ainda dentro da janela (pra "ganho na última ~2h"); se
            // não houver nenhum tão recente, usa o mais antigo que temos.
            var cutoff = now.AddMinutes(-WindowMinutes);
            var reference = _snaps.FirstOrDefault(s => s.Ts >= cutoff) ?? _snaps.FirstOrDefault();

            _snaps.Add(new Snap(now, total));
            if (_snaps.Count > MaxSnaps) _snaps.RemoveRange(0, _snaps.Count - MaxSnaps);
            Save();

            if (reference is null) return (0, 0);
            return (total - reference.Total, (now - reference.Ts).TotalMinutes);
        }
    }

    private List<Snap> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var raw = JsonSerializer.Deserialize<List<Snap>>(File.ReadAllText(_path));
                if (raw is not null) return raw;
            }
        }
        catch { /* corrupt/missing → começa do zero */ }
        return new();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_snaps));
        }
        catch { /* best-effort */ }
    }
}
