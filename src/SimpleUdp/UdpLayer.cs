using System.Collections.Concurrent;
using SimpleNetSockets;

namespace SimpleUdp;

/// <summary>
/// UDP (RFC 768) on top of our own <see cref="IpStack"/>: checks each datagram, delivers it to the
/// port it's addressed to, and answers datagrams for closed ports with ICMP port unreachable
/// (RFC 1122 4.1.3.1).
/// </summary>
public sealed class UdpLayer
{
    private const ushort FirstEphemeralPort = 49152;

    private readonly IpStack _ip;
    private readonly ConcurrentDictionary<ushort, UdpPort> _ports = new();
    private readonly object _bindLock = new();
    private ushort _nextEphemeralPort = FirstEphemeralPort;

    public UdpLayer(IpStack ip)
    {
        _ip = ip;
        ip.Register(IpProtocol.Udp, OnPacket);
    }

    /// <summary>Opens a UDP port on our address. Port 0 picks a free one from 49152–65535.</summary>
    public UdpPort Bind(ushort port)
    {
        lock (_bindLock)
        {
            if (port == 0) port = PickEphemeralPort();
            var udpPort = new UdpPort(this, new IpEndpoint(_ip.Address, port));
            if (!_ports.TryAdd(port, udpPort)) throw new NetException((int)NetError.AddressInUse);
            return udpPort;
        }
    }

    internal void Unbind(UdpPort port) => _ports.TryRemove(port.LocalEndpoint.Port, out _);

    internal void Send(IpEndpoint from, IpEndpoint to, ReadOnlySpan<byte> payload) =>
        _ip.Send(IpProtocol.Udp, to.Address, UdpPacket.Build(from, to, payload));

    private ushort PickEphemeralPort()
    {
        for (int tries = 0; tries <= ushort.MaxValue - FirstEphemeralPort; tries++)
        {
            ushort port = _nextEphemeralPort;
            _nextEphemeralPort = port == ushort.MaxValue ? FirstEphemeralPort : (ushort)(port + 1);
            if (!_ports.ContainsKey(port)) return port;
        }
        throw new NetException((int)NetError.AddressInUse);
    }

    private void OnPacket(IpPacket packet)
    {
        // A datagram that fails its checksum never arrived as far as we're concerned: no ICMP either.
        if (!UdpPacket.TryParse(packet.Payload, packet.Source, _ip.Address, out var header, out var payload)) return;

        if (_ports.TryGetValue(header.DestinationPort, out var port))
            port.Deliver(payload, new IpEndpoint(packet.Source, header.SourcePort));
        else
            _ip.SendUnreachable(packet, Icmp.PortUnreachable);
    }
}

/// <summary>An open UDP port on our own stack. Same shape as the Windows <see cref="UdpSocket"/>.</summary>
public sealed class UdpPort : IDisposable
{
    // Like a socket's receive buffer: when it's full, new datagrams are dropped (UDP never blocks the sender).
    private const int QueueLimit = 1024;

    private readonly UdpLayer _layer;
    private readonly BlockingCollection<(byte[] Payload, IpEndpoint From)> _inbox = new(QueueLimit);
    private bool _disposed;

    public IpEndpoint LocalEndpoint { get; }

    /// <summary>How long <see cref="Receive"/> waits for a datagram. 0 waits forever.</summary>
    public int ReceiveTimeoutMs { get; set; }

    internal UdpPort(UdpLayer layer, IpEndpoint local)
    {
        _layer = layer;
        LocalEndpoint = local;
    }

    public void SendTo(ReadOnlySpan<byte> payload, IpEndpoint to)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _layer.Send(LocalEndpoint, to, payload);
    }

    /// <summary>Waits for the next datagram. Throws <see cref="NetError.TimedOut"/>.</summary>
    public byte[] Receive(out IpEndpoint from)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int timeout = ReceiveTimeoutMs == 0 ? Timeout.Infinite : ReceiveTimeoutMs;
        if (!_inbox.TryTake(out var item, timeout)) throw new NetException((int)NetError.TimedOut);
        from = item.From;
        return item.Payload;
    }

    internal void Deliver(byte[] payload, IpEndpoint from) => _inbox.TryAdd((payload, from));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _layer.Unbind(this);
    }
}
