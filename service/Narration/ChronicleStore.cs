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
    private const string ChapterMarker = "<!--chapter ";
    // Nomes em pt-BR hardcoded: o serviço roda em InvariantGlobalization, onde
    // CultureInfo.GetCultureInfo("pt-BR") LANÇA exceção. A crônica é pt-BR de qualquer forma.
    private static readonly string[] PtDays =
        { "Domingo", "Segunda-feira", "Terça-feira", "Quarta-feira", "Quinta-feira", "Sexta-feira", "Sábado" };
    private static readonly string[] PtMonths =
        { "janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro" };
    private readonly string _dir;
    private readonly object _lock = new();
    // char → chave do último capítulo gravado (yyyy-MM-dd), para não repetir o heading do dia.
    private readonly Dictionary<string, string> _lastChapter = new(StringComparer.OrdinalIgnoreCase);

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
        var chapterKey = ts.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var block = $"{Marker}{stamp} · {loc} -->\n{passage.Trim()}\n\n";
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                var path = PathFor(charName);
                if (NeedsChapterHeading(charName, path, chapterKey))
                {
                    block = ChapterHeading(chapterKey, ts) + block;
                    _lastChapter[charName] = chapterKey;
                }
                File.AppendAllText(path, block, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                // Best-effort (uma passagem perdida não justifica derrubar o run), mas NÃO silencie:
                // um catch mudo aqui já escondeu um bug de globalização por um dia inteiro.
                Console.Error.WriteLine($"[chronicle] falha ao gravar a crônica de '{charName}': {ex}");
            }
        }
    }

    /// <summary>
    /// True if this passage opens a new day (session) and so should be preceded by a chapter heading.
    /// The cache is seeded once per character from the file's last chapter marker, so reopening the
    /// app on the same day does not repeat the heading.
    /// </summary>
    private bool NeedsChapterHeading(string charName, string path, string chapterKey)
    {
        if (!_lastChapter.TryGetValue(charName, out var last))
        {
            last = LastChapterInFile(path);
            _lastChapter[charName] = last;
        }
        return chapterKey != last;
    }

    private static string LastChapterInFile(string path)
    {
        if (!File.Exists(path)) return "";
        string text;
        try { text = File.ReadAllText(path, Encoding.UTF8); }
        catch { return ""; }
        var at = text.LastIndexOf(ChapterMarker, StringComparison.Ordinal);
        if (at < 0) return "";
        var start = at + ChapterMarker.Length;
        var end = text.IndexOf("-->", start, StringComparison.Ordinal);
        return end < 0 ? "" : text[start..end].Trim();
    }

    private static string ChapterHeading(string chapterKey, DateTime ts)
    {
        var d = ts.ToLocalTime();
        var pretty = $"{PtDays[(int)d.DayOfWeek]}, {d.Day:00} de {PtMonths[d.Month - 1]} de {d.Year}";
        return $"{ChapterMarker}{chapterKey}-->\n## {pretty}\n\n";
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
            var body = StripDecorations(part[(end + 3)..]).Trim();
            if (body.Length == 0) continue;

            var ts = DateTime.MinValue;
            var location = "";
            var sep = meta.IndexOf('·');
            if (sep >= 0)
            {
                // O stamp é gravado em UTC; devolvemos em HORA LOCAL para casar com o resto da
                // timeline (entradas de log e AddFeat/AddBuild são wall-clock local). Sem isso, a
                // Cronologia mescla prosa (UTC) com marcos (local) e desordena pelo offset do fuso.
                if (DateTime.TryParse(meta[..sep].Trim(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
                    ts = parsed.ToLocalTime();
                location = meta[(sep + 1)..].Trim();
            }
            result.Add(new ChroniclePassage(ts, location, body));
        }
        return result;
    }

    /// <summary>
    /// Drop the readable chapter headings we inject between passages. In the split-by-marker layout
    /// they land at the end of the previous passage's body, so removing lines that start with a
    /// chapter marker or a Markdown heading (#) keeps the recovered prose clean — for new files and
    /// old ones alike.
    /// </summary>
    private static string StripDecorations(string body)
    {
        if (body.IndexOf(ChapterMarker, StringComparison.Ordinal) < 0 && !body.Contains('#'))
            return body;
        var kept = body.Split('\n')
            .Where(l => { var t = l.TrimStart();
                          return !t.StartsWith(ChapterMarker, StringComparison.Ordinal)
                              && !t.StartsWith('#'); });
        return string.Join('\n', kept);
    }

    private string PathFor(string charName) => Path.Combine(_dir, Sanitize(charName) + ".md");

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
      "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        var safe = sb.ToString().Trim();
        if (safe.Length == 0) return "personagem";
        // Nome de dispositivo reservado do Windows (CON, NUL, COM1…) → "NUL.md" falha ao abrir. Prefixa.
        return ReservedNames.Contains(safe) ? "_" + safe : safe;
    }
}
