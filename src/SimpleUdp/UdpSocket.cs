using SimpleNetSockets;

namespace SimpleUdp;

/// <summary>
/// Our UDP: we build and check every header and checksum ourselves, and Windows only moves IP packets.
/// A "server" is a socket bound to a known port; a "client" binds port 0 and gets one picked.
/// Needs Administrator (raw sockets). Not thread-safe: one thread receives at a time.
/// </summary>
public sealed class UdpSocket : IDisposable
{
    // A plain Windows UDP socket on our port. It does two jobs: reserves the port so nothing else takes it,
    // and stops Windows answering our traffic with ICMP "port unreachable". We never read from it.
    private readonly NetSocket _reservation;
    private readonly NetSocket _sender;   // raw: we hand it UDP header + payload, Windows adds the IP header
    private readonly NetSocket _listener; // raw + receive-all: sees every IP packet on the interface
    private readonly byte[] _buffer = new byte[65535];
    private int _receiveTimeoutMs;

    public IpEndpoint LocalEndpoint { get; }

    public UdpSocket(IpEndpoint local)
    {
        if (local.Address == IPv4Address.Any)
            throw new ArgumentException("Bind to a specific address: it goes into every checksum and picks the interface we listen on.", nameof(local));

        _reservation = NetSocket.Udp();
        try
        {
            _reservation.Bind(local);
            LocalEndpoint = _reservation.LocalEndpoint;

            var interfaceOnly = LocalEndpoint with { Port = 0 };
            _sender = NetSocket.Raw(UdpPacket.Protocol);
            _sender.Bind(interfaceOnly);
            // shortcut: every UdpSocket gets its own receive-all listener and sees all traffic;
            // share one listener with a port table if many sockets get opened at once.
            _listener = NetSocket.Raw(UdpPacket.Protocol);
            _listener.Bind(interfaceOnly);
            _listener.SetReceiveAll(true);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>How long <see cref="Receive"/> waits for a datagram for us. 0 waits forever.</summary>
    public int ReceiveTimeoutMs
    {
        get => _receiveTimeoutMs;
        set
        {
            _listener.ReceiveTimeoutMs = value;
            _receiveTimeoutMs = value;
        }
    }

    public void SendTo(ReadOnlySpan<byte> payload, IpEndpoint to)
    {
        byte[] datagram = UdpPacket.Build(LocalEndpoint, to, payload);
        // Raw sockets ignore the port here; the real destination port is inside our header.
        _sender.SendTo(datagram, to with { Port = 0 });
    }

    /// <summary>Waits for the next valid datagram addressed to us. Throws <see cref="NetError.TimedOut"/>.</summary>
    public byte[] Receive(out IpEndpoint from)
    {
        long deadline = _receiveTimeoutMs == 0 ? long.MaxValue : Environment.TickCount64 + _receiveTimeoutMs;
        while (true)
        {
            // Throws TimedOut by itself if the interface goes quiet for the whole timeout.
            int length = _listener.ReceiveFrom(_buffer, out _);
            if (TryAccept(_buffer.AsSpan(0, length), out byte[] payload, out from))
                return payload;
            // Other traffic keeps waking us up, so also enforce the deadline ourselves.
            if (Environment.TickCount64 >= deadline)
                throw new NetException((int)NetError.TimedOut);
        }
    }

    // Keep only IPv4 + UDP packets for our address and port, with a valid checksum.
    private bool TryAccept(ReadOnlySpan<byte> packet, out byte[] payload, out IpEndpoint from)
    {
        payload = [];
        from = default;
        if (!IPv4Header.TryParse(packet, out var ip)) return false;
        if (ip.Protocol != UdpPacket.Protocol || ip.Destination != LocalEndpoint.Address) return false;

        var datagram = packet[ip.HeaderLength..ip.TotalLength];
        if (!UdpPacket.TryParse(datagram, ip.Source, ip.Destination, out var header, out payload)) return false;
        if (header.DestinationPort != LocalEndpoint.Port) return false;

        from = new IpEndpoint(ip.Source, header.SourcePort);
        return true;
    }

    public void Dispose()
    {
        _listener?.Dispose();
        _sender?.Dispose();
        _reservation.Dispose();
    }
}
