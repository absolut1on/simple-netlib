using System.Collections.Concurrent;
using SimpleNetSockets;

namespace SimpleIp;

/// <summary>
/// Lets a transport protocol (TCP) run on our own <see cref="IpStack"/>: each segment it sends
/// becomes the payload of one IP packet with <c>protocol</c>, and each such packet that arrives
/// comes back out. At the IP level a host is just an address, so endpoints here have port 0;
/// the transport keeps its own ports inside its segments.
/// </summary>
public sealed class IpLink : ILink
{
    private readonly IpStack _ip;
    private readonly byte _protocol;
    private readonly BlockingCollection<(byte[] Segment, IpEndpoint From)> _inbox = new();

    public IpLink(IpStack ip, byte protocol)
    {
        _ip = ip;
        _protocol = protocol;
        ip.Register(protocol, packet => _inbox.Add((packet.Payload.ToArray(), new IpEndpoint(packet.Source, 0))));
    }

    public IpEndpoint LocalEndpoint => new(_ip.Address, 0);

    public void Send(ReadOnlySpan<byte> packet, IpEndpoint to) => _ip.Send(_protocol, to.Address, packet);

    public bool TryReceive(int timeoutMs, out byte[] packet, out IpEndpoint from)
    {
        bool ok = _inbox.TryTake(out var item, timeoutMs);
        (packet, from) = ok ? item : ([], default);
        return ok;
    }

    public void Dispose() => _ip.Unregister(_protocol);
}
