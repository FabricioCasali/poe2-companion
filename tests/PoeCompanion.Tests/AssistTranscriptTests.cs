using PoeCompanion.Service.Assist;

namespace PoeCompanion.Tests;

/// <summary>
/// Verifies the coaching transcript persists per-character across instances (so the chat reloads
/// after a restart / char switch), keeps order, and Clear forgets it (paired with "nova conversa").
/// </summary>
public class AssistTranscriptTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "poe2-assist-transcript-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Append_PersistsPerCharacter_OldestFirst_AcrossInstances()
    {
        var t = new AssistTranscript(_dir);
        t.Append("Losae", new DateTime(2026, 7, 18, 9, 0, 0), "primeira?", "resposta um");
        t.Append("Losae", new DateTime(2026, 7, 18, 9, 5, 0), "segunda?", "resposta dois");
        t.Append("Outro", new DateTime(2026, 7, 18, 9, 6, 0), "de outro char", "resposta outro");

        // Nova instância (simula restart) lê o mesmo arquivo, só do char pedido, em ordem.
        var read = new AssistTranscript(_dir).Read("Losae");
        Assert.Equal(2, read.Count);
        Assert.Equal("primeira?", read[0].Question);
        Assert.Equal("resposta um", read[0].Answer);
        Assert.Equal("resposta dois", read[1].Answer);
        Assert.Single(new AssistTranscript(_dir).Read("Outro"));
    }

    [Fact]
    public void Clear_ForgetsTheWholeTranscript()
    {
        var t = new AssistTranscript(_dir);
        t.Append("Losae", DateTime.Now, "q", "a");
        t.Clear("Losae");
        Assert.Empty(t.Read("Losae"));
        Assert.Empty(new AssistTranscript(_dir).Read("Losae")); // continua vazio após reabrir
    }

    [Fact]
    public void Append_EmptyAnswer_IsIgnored()
    {
        var t = new AssistTranscript(_dir);
        t.Append("Losae", DateTime.Now, "q", "   ");
        Assert.Empty(t.Read("Losae"));
    }
}
