using PoeCompanion.Service.Assist;

namespace PoeCompanion.Tests;

/// <summary>
/// Verifies the per-character assist session map persists across instances (so coaching resumes
/// after a restart) and that Remove forgets a session so the next question starts fresh.
/// </summary>
public class AssistSessionsTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), "poe2-assist-sessions-tests", Guid.NewGuid().ToString("N"), "assist.json");

    public void Dispose()
    {
        try { var d = Path.GetDirectoryName(_path); if (d != null && Directory.Exists(d)) Directory.Delete(d, true); } catch { }
    }

    [Fact]
    public void Set_PersistsAcrossInstances()
    {
        new AssistSessions(_path).Set("Losae", "sess-123");
        // Nova instância (simula restart do serviço) lê o mesmo arquivo.
        Assert.Equal("sess-123", new AssistSessions(_path).Get("Losae"));
    }

    [Fact]
    public void Remove_ForgetsSession_AndPersists()
    {
        var s = new AssistSessions(_path);
        s.Set("Losae", "sess-123");

        Assert.True(s.Remove("Losae"));
        Assert.Null(s.Get("Losae"));
        Assert.Null(new AssistSessions(_path).Get("Losae")); // continua esquecido após reabrir
        Assert.False(s.Remove("Losae"));                     // nada a esquecer na segunda vez
    }
}
