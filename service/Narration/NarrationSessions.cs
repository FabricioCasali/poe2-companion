using PoeCompanion.Service.Assist;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Persists one claude session id per character for the Story narration, so each new passage
/// <em>resumes</em> the same conversation — the chronicle's voice and prior passages stay in
/// context, keeping the saga coherent and non-repetitive. Same on-disk shape as
/// <see cref="AssistSessions"/> (which it delegates to), but a separate file so coaching and
/// narration never clobber each other's sessions.
/// </summary>
public sealed class NarrationSessions
{
    private readonly AssistSessions _inner;

    public NarrationSessions(string? path = null)
    {
        _inner = new AssistSessions(path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "narration-sessions.json"));
    }

    public string? Get(string charKey) => _inner.Get(charKey);

    public void Set(string charKey, string sessionId) => _inner.Set(charKey, sessionId);
}
