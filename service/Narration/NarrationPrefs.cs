using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>The onboarding a player set for a character: the narration tone and their chosen origin.</summary>
public sealed record CharProfile(string Tone, string? Background);

/// <summary>
/// Persists each character's narration onboarding — the <em>tone</em> and the <em>background</em>
/// (origin) chosen the first time the character is detected live. Both are picked once and stay
/// locked for that character's whole saga; this store is what makes them stick across passages and
/// restarts, and what tells the engine whether a character still needs the onboarding prompt (no
/// entry ⇒ ask; entry ⇒ narrate with the saved profile). Small JSON map under %LOCALAPPDATA%.
/// Thread-safe.
/// </summary>
public sealed class NarrationPrefs
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, CharProfile> _map;

    public NarrationPrefs(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "narration-prefs.json");
        _map = Load();
    }

    /// <summary>The onboarding chosen for this character, or null if it was never done.</summary>
    public CharProfile? Get(string charKey)
    {
        if (string.IsNullOrWhiteSpace(charKey)) return null;
        lock (_lock) return _map.TryGetValue(charKey, out var v) ? v : null;
    }

    public void Set(string charKey, string tone, string? background)
    {
        if (string.IsNullOrWhiteSpace(charKey) || string.IsNullOrWhiteSpace(tone)) return;
        lock (_lock)
        {
            _map[charKey] = new CharProfile(tone, string.IsNullOrWhiteSpace(background) ? null : background!.Trim());
            Save();
        }
    }

    private Dictionary<string, CharProfile> Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<Dictionary<string, CharProfile>>(File.ReadAllText(_path))
                       ?? new();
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
