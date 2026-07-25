using System.Threading.Channels;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Um empurrão do watcher de log pro build poll: "suspeitei de troca de personagem (vão longo no log)
/// — se houver folga no rate limit, faça um poll AGORA em vez de esperar o tick periódico". Desacopla a
/// detecção de fronteira (no <see cref="LogWatcherService"/>) da chamada HTTP (no
/// <see cref="BuildPollService"/>, que decide pelo rate). O canal é limitado a 1 com descarte: uma
/// rajada de eventos de área do relog coalesce num único pedido.
/// </summary>
public sealed class SwitchSuspectedSignal
{
    private readonly Channel<byte> _channel = Channel.CreateBounded<byte>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true, SingleWriter = false });

    /// <summary>Sinaliza uma troca suspeita (best-effort, não-bloqueante). Pedidos repetidos coalescem.</summary>
    public void Nudge() => _channel.Writer.TryWrite(0);

    /// <summary>Consumido pelo build poll service.</summary>
    public IAsyncEnumerable<byte> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
