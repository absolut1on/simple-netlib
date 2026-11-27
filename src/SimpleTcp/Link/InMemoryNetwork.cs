using System.Collections.Concurrent;
using SimpleNetSockets;

namespace SimpleTcp;

/// <summary>A pretend network of in-memory links, so TCP can be tested without raw sockets or Administrator.</summary>
public sealed class InMemoryNetwork
{
    private readonly ConcurrentDictionary<IpEndpoint, BlockingCollection<(byte[] Packet, IpEndpoint From)>> _inboxes = new();

    public ILink Attach(IpEndpoint endpoint)
    {
        var inbox = new BlockingCollection<(byte[], IpEndpoint)>();
        if (!_inboxes.TryAdd(endpoint, inbox))
            throw new NetException((int)NetError.AddressInUse);
        return new InMemoryLink(this, endpoint, inbox);
    }

    private void Deliver(ReadOnlySpan<byte> packet, IpEndpoint from, IpEndpoint to)
    {
        // Like IP: nobody at that address means the packet just disappears.
        if (_inboxes.TryGetValue(to, out var inbox))
            inbox.Add((packet.ToArray(), from));
    }

    private sealed class InMemoryLink(InMemoryNetwork network, IpEndpoint local,
        BlockingCollection<(byte[] Packet, IpEndpoint From)> inbox) : ILink
    {
        public IpEndpoint LocalEndpoint => local;

        public void Send(ReadOnlySpan<byte> packet, IpEndpoint to) => network.Deliver(packet, local, to);

        public bool TryReceive(int timeoutMs, out byte[] packet, out IpEndpoint from)
        {
            bool ok = inbox.TryTake(out var item, timeoutMs);
            (packet, from) = ok ? item : ([], default);
            return ok;
        }

        public void Dispose() => network._inboxes.TryRemove(local, out _);
    }
}
