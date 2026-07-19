using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Persists, per character, the set of notable-area codes the hero has already reached — so the
/// "Pela primeira vez, adentrou X" cue fires ONCE and never re-announces after a restart (before,
/// this lived in an in-memory HashSet on the engine, contradicting the whole point of the durable
/// build snapshots). Small JSON map under %LOCALAPPDATA%. Thread-safe. Mirrors
/// <see cref="BuildSnapshotStore"/> in shape.
/// </summary>
public sealed class VisitedAreasStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, HashSet<string>> _map;

    public VisitedAreasStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "visited-areas.json");
        _map = Load();
    }

    /// <summary>Records the first arrival; returns true only the FIRST time this char reaches this code.</summary>
    public bool MarkVisited(string charKey, string areaCode)
    {
        if (string.IsNullOrWhiteSpace(charKey) || string.IsNullOrWhiteSpace(areaCode)) return false;
        lock (_lock)
        {
            if (!_map.TryGetValue(charKey, out var set)) _map[charKey] = set = new(StringComparer.Ordinal);
            if (!set.Add(areaCode)) return false; // já visitado
            Save();
            return true;
        }
    }

    private Dictionary<string, HashSet<string>> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, HashSet<string>>>(File.ReadAllText(_path));
                if (raw is not null)
                    return new(raw, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { /* corrupt/old-format/missing → start fresh */ }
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
