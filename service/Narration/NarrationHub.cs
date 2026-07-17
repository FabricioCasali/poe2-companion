using System.Collections.Concurrent;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Fan-out for pushed Story messages. Unlike the Lore/Assist request/response flow, narration is
/// SERVER-initiated: the engine writes a passage and this hub pushes it to every connected
/// overlay socket. Each socket subscribes a send delegate on connect and disposes it on
/// disconnect; that delegate is expected to serialize its own writes (a socket cannot be written
/// concurrently), so a passage streaming here never collides with a Lore answer on the same wire.
/// </summary>
public sealed class NarrationHub
{
    private readonly ConcurrentDictionary<Guid, Func<object, CancellationToken, Task>> _subs = new();

    /// <summary>Register a subscriber; dispose the result to stop receiving pushes.</summary>
    public IDisposable Subscribe(Func<object, CancellationToken, Task> send)
    {
        var id = Guid.NewGuid();
        _subs[id] = send;
        return new Subscription(_subs, id);
    }

    /// <summary>Push one payload to all current subscribers. A failing socket never breaks the rest.</summary>
    public async Task PublishAsync(object payload, CancellationToken ct)
    {
        foreach (var kv in _subs)
        {
            try { await kv.Value(payload, ct).ConfigureAwait(false); }
            catch { /* dead/slow socket — drop it silently, keep narrating for the others */ }
        }
    }

    private sealed class Subscription(
        ConcurrentDictionary<Guid, Func<object, CancellationToken, Task>> subs, Guid id) : IDisposable
    {
        public void Dispose() => subs.TryRemove(id, out _);
    }
}
