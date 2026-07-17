using System.Text.Json;
using PoeCompanion.Service.Account;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Persists the last <see cref="BuildSnapshot"/> per character so the build poll can diff between
/// runs — and, crucially, across restarts (so the first poll after a restart doesn't narrate the
/// whole build as "newly learned"). Small JSON map under %LOCALAPPDATA%. Thread-safe. Mirrors
/// <see cref="Assist.AssistSessions"/> in shape.
/// </summary>
public sealed class BuildSnapshotStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, BuildSnapshot> _map;

    public BuildSnapshotStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "build-snapshots.json");
        _map = Load();
    }

    public BuildSnapshot? Get(string charKey)
    {
        if (string.IsNullOrWhiteSpace(charKey)) return null;
        lock (_lock) return _map.TryGetValue(charKey, out var v) ? v : null;
    }

    public void Set(string charKey, BuildSnapshot snap)
    {
        if (string.IsNullOrWhiteSpace(charKey) || snap is null) return;
        lock (_lock) { _map[charKey] = snap; Save(); }
    }

    private Dictionary<string, BuildSnapshot> Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<Dictionary<string, BuildSnapshot>>(File.ReadAllText(_path)) ?? new();
        }
        catch { /* corrupt/old-format/missing → start fresh */ }
        return new();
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
