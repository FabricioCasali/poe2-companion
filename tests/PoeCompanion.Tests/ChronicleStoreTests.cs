using PoeCompanion.Service.Narration;

namespace PoeCompanion.Tests;

/// <summary>
/// Verifies the on-disk chronicle stays readable (a chapter heading per day, written once) while
/// <see cref="ChronicleStore.Read"/> still recovers clean prose — for new files and old ones alike.
/// </summary>
public class ChronicleStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "poe2-chronicle-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string FileFor(string ch) => Path.Combine(_dir, ch + ".md");

    private static int Count(string haystack, string needle)
    {
        int n = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }

    [Fact]
    public void TwoDays_WriteOneHeadingEach_AndReadBackCleanProse()
    {
        var store = new ChronicleStore(_dir);
        var day1 = new DateTime(2026, 7, 17, 20, 0, 0, DateTimeKind.Local);
        var day2 = new DateTime(2026, 7, 18, 9, 0, 0, DateTimeKind.Local);

        store.Append("Losae", day1, "Ato 1 Normal", "A jornada **começa** ao anoitecer.");
        store.Append("Losae", day2, "Ato 2 Normal", "Ao amanhecer, o *caminho* seguia.");

        var raw = File.ReadAllText(FileFor("Losae"));
        Assert.Equal(2, Count(raw, "<!--chapter "));            // um heading por dia
        Assert.Contains("<!--chapter 2026-07-17-->", raw);
        Assert.Contains("<!--chapter 2026-07-18-->", raw);
        Assert.Contains("## ", raw);                            // heading legível

        var entries = store.Read("Losae");
        Assert.Equal(2, entries.Count);
        Assert.Equal("A jornada **começa** ao anoitecer.", entries[0].Text);  // markdown preservado
        Assert.Equal("Ao amanhecer, o *caminho* seguia.", entries[1].Text);
        Assert.All(entries, e => Assert.DoesNotContain("<!--chapter", e.Text)); // prosa limpa
        Assert.All(entries, e => Assert.DoesNotContain("##", e.Text));
    }

    [Fact]
    public void ReopeningSameDay_DoesNotDuplicateTheHeading()
    {
        var ts = new DateTime(2026, 7, 18, 10, 0, 0, DateTimeKind.Local);

        new ChronicleStore(_dir).Append("Losae", ts, "Ato 1 Normal", "Primeira passagem do dia.");
        // App reiniciado: instância nova, mesmo diretório, mesma data.
        new ChronicleStore(_dir).Append("Losae", ts.AddHours(1), "Ato 1 Normal", "Segunda passagem, mesmo dia.");

        var raw = File.ReadAllText(FileFor("Losae"));
        Assert.Equal(1, Count(raw, "<!--chapter "));            // heading do dia gravado uma vez só
        Assert.Equal(2, store_ReadCount());

        int store_ReadCount() => new ChronicleStore(_dir).Read("Losae").Count;
    }

    [Fact]
    public void OldFileWithoutHeadings_StillReadsAndGetsHeadingOnNextAppend()
    {
        // Simula um .md gravado pelo formato antigo (sem <!--chapter-->).
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FileFor("Losae"),
            "<!-- 2026-07-16T18:00:00Z · Ato 1 Normal -->\nUma passagem antiga.\n\n");

        var store = new ChronicleStore(_dir);
        var before = store.Read("Losae");
        Assert.Single(before);
        Assert.Equal("Uma passagem antiga.", before[0].Text);

        store.Append("Losae", new DateTime(2026, 7, 18, 8, 0, 0, DateTimeKind.Local), "Ato 2 Normal", "Nova passagem.");
        var raw = File.ReadAllText(FileFor("Losae"));
        Assert.Equal(1, Count(raw, "<!--chapter "));            // só o novo dia ganha heading
        Assert.Equal(2, store.Read("Losae").Count);
    }
}
