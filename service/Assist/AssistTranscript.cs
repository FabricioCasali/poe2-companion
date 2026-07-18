using System.Text.Json;

namespace PoeCompanion.Service.Assist;

/// <summary>One saved coaching exchange: the question asked and the answer given, with when.</summary>
public sealed record AssistTurn(DateTime Ts, string Question, string Answer);

/// <summary>
/// The durable transcript of a character's coaching chat. Each finished exchange (question +
/// answer) is appended to a per-character JSON file under %LOCALAPPDATA%, so the panel can reload
/// the conversation on open / character switch — the visible history matches the resumed claude
/// session (see <see cref="AssistSessions"/>). Only live coaching is stored; pasted-code runs are
/// not tied to a character and are skipped. Thread-safe.
/// </summary>
public sealed class AssistTranscript
{
    private readonly string _dir;
    private readonly object _lock = new();

    public AssistTranscript(string? dir = null)
    {
        _dir = dir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "assist-transcripts");
    }

    /// <summary>Append one finished exchange to the character's transcript.</summary>
    public void Append(string charKey, DateTime ts, string question, string answer)
    {
        if (string.IsNullOrWhiteSpace(charKey) || string.IsNullOrWhiteSpace(answer)) return;
        lock (_lock)
        {
            try
            {
                var list = Load(charKey);
                list.Add(new AssistTurn(ts, question?.Trim() ?? "", answer.Trim()));
                Directory.CreateDirectory(_dir);
                File.WriteAllText(PathFor(charKey), JsonSerializer.Serialize(list));
            }
            catch { /* best-effort — a lost transcript entry is not worth crashing the run */ }
        }
    }

    /// <summary>The character's coaching history so far, oldest first (empty if none yet).</summary>
    public IReadOnlyList<AssistTurn> Read(string charKey)
    {
        if (string.IsNullOrWhiteSpace(charKey)) return [];
        lock (_lock) return Load(charKey);
    }

    /// <summary>Forget a character's whole transcript (paired with a session reset).</summary>
    public void Clear(string charKey)
    {
        if (string.IsNullOrWhiteSpace(charKey)) return;
        lock (_lock)
        {
            try { var p = PathFor(charKey); if (File.Exists(p)) File.Delete(p); }
            catch { /* best-effort */ }
        }
    }

    private List<AssistTurn> Load(string charKey)
    {
        try
        {
            var path = PathFor(charKey);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<List<AssistTurn>>(File.ReadAllText(path)) ?? new();
        }
        catch { /* corrupt/missing → start fresh */ }
        return new();
    }

    private string PathFor(string charKey) => Path.Combine(_dir, Sanitize(charKey) + ".json");

    private static string Sanitize(string name)
    {
        var chars = name.Select(c => Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c).ToArray();
        var safe = new string(chars).Trim();
        return safe.Length == 0 ? "personagem" : safe;
    }
}
