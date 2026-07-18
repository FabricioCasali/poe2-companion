using System.Text.Json;

namespace PoeCompanion.Service.Assist;

/// <summary>
/// Persists one claude session id per character, so follow-up coaching <em>resumes</em> the
/// same conversation (the build is already imported) instead of re-analysing from scratch.
/// Stored as a small JSON map under %LOCALAPPDATA%. Thread-safe.
/// </summary>
public sealed class AssistSessions
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _map;

    public AssistSessions(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "assist-sessions.json");
        _map = Load();
    }

    public string? Get(string charKey)
    {
        if (string.IsNullOrWhiteSpace(charKey)) return null;
        lock (_lock) return _map.TryGetValue(charKey, out var v) ? v : null;
    }

    public void Set(string charKey, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(charKey) || string.IsNullOrWhiteSpace(sessionId)) return;
        lock (_lock) { _map[charKey] = sessionId; Save(); }
    }

    /// <summary>Forget a character's session so the next question starts a brand-new conversation.</summary>
    public bool Remove(string charKey)
    {
        if (string.IsNullOrWhiteSpace(charKey)) return false;
        lock (_lock) { if (_map.Remove(charKey)) { Save(); return true; } return false; }
    }

    private Dictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path))
                       ?? new();
        }
        catch { /* corrupt/missing → start fresh */ }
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
