using SimpleNetSockets;

namespace SimpleTcp;

/// <summary>
/// What TCP sits on: something that moves whole packets between endpoints, with no promises.
/// Packets may be lost, duplicated or reordered; TCP's job is to cope.
/// </summary>
public interface ILink : IDisposable
{
    IpEndpoint LocalEndpoint { get; }

    void Send(ReadOnlySpan<byte> packet, IpEndpoint to);

    /// <summary>Waits up to <paramref name="timeoutMs"/> (-1 = forever) for a packet. False on timeout.</summary>
    bool TryReceive(int timeoutMs, out byte[] packet, out IpEndpoint from);
}
