using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Marca durável de até QUE PONTO a narração já sincronizou/publicou — o timestamp do último evento
/// coberto por uma passagem salva. Persistido para que, após um restart no meio de uma excursão, os
/// eventos ainda não narrados (ts &gt; checkpoint) sejam recuperados no replay do <c>Client.txt</c> e
/// publicados na PRÓXIMA sync, em vez de sumirem junto com o buffer em memória. Thread-safe.
/// </summary>
public sealed class NarrationCheckpoint
{
    private sealed record Data(DateTime Ts);

    private readonly string _path;
    private readonly object _lock = new();
    private DateTime _ts;

    public NarrationCheckpoint(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "narration-checkpoint.json");
        _ts = Load();
    }

    /// <summary>O último ponto sincronizado (DateTime.MinValue se nunca sincronizou / primeiro boot).</summary>
    public DateTime Get() { lock (_lock) return _ts; }

    /// <summary>Avança o checkpoint (monotônico — nunca retrocede) e persiste.</summary>
    public void Set(DateTime ts)
    {
        lock (_lock)
        {
            if (ts <= _ts) return;
            _ts = ts;
            Save();
        }
    }

    private DateTime Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var d = JsonSerializer.Deserialize<Data>(File.ReadAllText(_path));
                if (d is not null) return d.Ts;
            }
        }
        catch { /* corrupt/missing → começa do zero (primeiro boot) */ }
        return DateTime.MinValue;
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Data(_ts)));
        }
        catch { /* best-effort */ }
    }
}
