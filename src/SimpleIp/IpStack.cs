using System.Collections.Concurrent;
using SimpleNetSockets;

namespace SimpleIp;

/// <summary>
/// Our IPv4 host: reads packets from a device, checks them, and hands each one to the handler
/// registered for its protocol. Answers ping by itself. Handlers run on the stack's reading thread.
/// </summary>
public sealed class IpStack : IDisposable
{
    private const int PollMs = 50;
    private const int QuotedDataBytes = 8; // RFC 792: an ICMP error quotes the IP header plus 8 data bytes

    private readonly IPacketDevice _device;
    private readonly ConcurrentDictionary<byte, Action<IpPacket>> _handlers = new();
    private readonly Thread _loop;
    private volatile bool _disposed;

    public IPv4Address Address { get; }

    public IpStack(IPacketDevice device, IPv4Address address)
    {
        _device = device;
        Address = address;
        Register(IpProtocol.Icmp, OnIcmp);
        _loop = new Thread(Run) { IsBackground = true, Name = $"ip {address}" };
        _loop.Start();
    }

    /// <summary>Routes incoming packets of <paramref name="protocol"/> to <paramref name="handler"/>.</summary>
    public void Register(byte protocol, Action<IpPacket> handler) => _handlers[protocol] = handler;

    /// <summary>Stops delivering <paramref name="protocol"/>; its packets are dropped from now on.</summary>
    public void Unregister(byte protocol) => _handlers.TryRemove(protocol, out _);

    public void Send(byte protocol, IPv4Address destination, ReadOnlySpan<byte> payload) =>
        _device.Write(IPv4Packet.Build(Address, destination, protocol, payload));

    /// <summary>Tells the sender of <paramref name="original"/> it couldn't be delivered (ICMP type 3).</summary>
    public void SendUnreachable(IpPacket original, byte code)
    {
        int quoted = Math.Min(original.Header.HeaderLength + QuotedDataBytes, original.Header.TotalLength);
        Send(IpProtocol.Icmp, original.Source, Icmp.MakeDestinationUnreachable(code, original.Bytes.AsSpan(0, quoted)));
    }

    private void Run()
    {
        while (!_disposed)
        {
            if (_device.TryRead(PollMs, out var packet))
                OnPacket(packet);
        }
    }

    private void OnPacket(byte[] packet)
    {
        // Anything malformed, not for us, or a fragment is dropped silently, as IP does (RFC 1122 3.2.1).
        if (!IPv4Header.TryParse(packet, out var header)) return;
        if (header.Destination != Address) return;
        // shortcut: no fragment reassembly. Our packets set Don't Fragment and Linux's TCP does too,
        // so this only bites with large UDP datagrams from the kernel side.
        if (IPv4Packet.IsFragment(packet)) return;

        // shortcut: an unknown protocol is dropped silently; RFC 1122 asks for ICMP "protocol unreachable".
        if (_handlers.TryGetValue(header.Protocol, out var handler))
            handler(new IpPacket(header, packet));
    }

    private void OnIcmp(IpPacket packet)
    {
        if (Icmp.TryMakeEchoReply(packet.Payload, out var reply))
            Send(IpProtocol.Icmp, packet.Source, reply);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loop.Join();
        _device.Dispose();
    }
}
