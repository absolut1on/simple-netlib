using SimpleNetSockets;
using SimpleUdp;

namespace SimpleTcp;

/// <summary>
/// The real link: each packet travels as one datagram of our own UDP.
/// Windows won't let raw sockets send TCP, so this is how our TCP reaches the wire. Needs Administrator.
/// </summary>
public sealed class UdpLink(IpEndpoint local) : ILink
{
    private readonly UdpSocket _socket = new(local);

    public IpEndpoint LocalEndpoint => _socket.LocalEndpoint;

    public void Send(ReadOnlySpan<byte> packet, IpEndpoint to) => _socket.SendTo(packet, to);

    public bool TryReceive(int timeoutMs, out byte[] packet, out IpEndpoint from)
    {
        // UdpSocket uses 0 for "forever", so map -1 to that and a poll of 0 to the shortest real wait.
        _socket.ReceiveTimeoutMs = timeoutMs < 0 ? 0 : Math.Max(timeoutMs, 1);
        try
        {
            packet = _socket.Receive(out from);
            return true;
        }
        catch (NetException ex) when (ex.Error == NetError.TimedOut)
        {
            (packet, from) = ([], default);
            return false;
        }
    }

    public void Dispose() => _socket.Dispose();
}
