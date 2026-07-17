using System.Threading.Channels;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// A one-way nudge from the narration engine to the build poll: "the player just returned to a safe
/// haven — poll &lt;character&gt; now (throttled)". Decouples the engine (which must NEVER do HTTP on its
/// single consumer) from the poll service (which does). The poll self-throttles, so a rapid town
/// bounce just coalesces into cached reads.
/// </summary>
public sealed class ReturnToTownSignal
{
    private readonly Channel<string> _channel =
        Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    /// <summary>Ask the poll to check this character's build now (best-effort, non-blocking).</summary>
    public void Nudge(string character)
    {
        if (!string.IsNullOrWhiteSpace(character)) _channel.Writer.TryWrite(character);
    }

    /// <summary>Consumed by the build poll service.</summary>
    public IAsyncEnumerable<string> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
