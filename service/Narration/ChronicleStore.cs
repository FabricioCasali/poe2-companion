using System.Globalization;
using System.Text;

namespace PoeCompanion.Service.Narration;

/// <summary>One saved narration passage: the prose plus when/where it was written.</summary>
public sealed record ChroniclePassage(DateTime Ts, string Location, string Text);

/// <summary>
/// The durable record of a character's written saga. Each narration passage is appended as a
/// paragraph to a per-character Markdown file under %LOCALAPPDATA%, prefixed by a small HTML
/// comment carrying its timestamp + location (so <see cref="Read"/> can recover the metadata
/// without polluting the prose). Because narration only ever fires live (never during the
/// startup replay), this file — not the log — is what the panel reloads on open, and it's what
/// makes the saga survive a restart without re-narrating history. Thread-safe.
/// </summary>
public sealed class ChronicleStore
{
    private const string Marker = "<!-- ";
    private readonly string _dir;
    private readonly object _lock = new();

    public ChronicleStore(string? dir = null)
    {
        _dir = dir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "chronicles");
    }

    /// <summary>Append one finished passage to the character's chronicle.</summary>
    public void Append(string charName, DateTime ts, string location, string passage)
    {
        if (string.IsNullOrWhiteSpace(charName) || string.IsNullOrWhiteSpace(passage)) return;
        var stamp = ts.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var loc = (location ?? "").Replace("-->", "→");
        var block = $"{Marker}{stamp} · {loc} -->\n{passage.Trim()}\n\n";
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                File.AppendAllText(PathFor(charName), block, Encoding.UTF8);
            }
            catch { /* best-effort — a lost passage is not worth crashing the run */ }
        }
    }

    /// <summary>The character's saga so far, oldest passage first (empty if none yet).</summary>
    public IReadOnlyList<ChroniclePassage> Read(string charName)
    {
        if (string.IsNullOrWhiteSpace(charName)) return [];
        string text;
        lock (_lock)
        {
            var path = PathFor(charName);
            if (!File.Exists(path)) return [];
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch { return []; }
        }
        return Parse(text);
    }

    private static IReadOnlyList<ChroniclePassage> Parse(string text)
    {
        var result = new List<ChroniclePassage>();
        // Split on each metadata marker; the prose is whatever follows until the next marker.
        var parts = text.Split(Marker, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var end = part.IndexOf("-->", StringComparison.Ordinal);
            if (end < 0) continue;
            var meta = part[..end].Trim();
            var body = part[(end + 3)..].Trim();
            if (body.Length == 0) continue;

            var ts = DateTime.MinValue;
            var location = "";
            var sep = meta.IndexOf('·');
            if (sep >= 0)
            {
                DateTime.TryParse(meta[..sep].Trim(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out ts);
                location = meta[(sep + 1)..].Trim();
            }
            result.Add(new ChroniclePassage(ts, location, body));
        }
        return result;
    }

    private string PathFor(string charName) => Path.Combine(_dir, Sanitize(charName) + ".md");

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        var safe = sb.ToString().Trim();
        return safe.Length == 0 ? "personagem" : safe;
    }
}
