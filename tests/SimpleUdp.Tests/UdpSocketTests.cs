using SimpleNetSockets;
using SimpleUdp;

namespace SimpleUdp.Tests;

public class UdpSocketArgumentTests
{
    [Test]
    public void Binding_to_Any_is_rejected()
    {
        // We need a concrete address: it goes into every checksum and picks the interface we listen on.
        Assert.Throws<ArgumentException>(() => new UdpSocket(new IpEndpoint(IPv4Address.Any, 0)));
    }
}

// Real traffic over loopback through raw sockets. Needs Administrator; otherwise reported as Ignored.
[Category("Admin")]
public class UdpSocketTests
{
    private static readonly IpEndpoint AnyLoopbackPort = new(IPv4Address.Loopback, 0);

    private static UdpSocket Open(IpEndpoint local)
    {
        try
        {
            return new UdpSocket(local) { ReceiveTimeoutMs = 2000 };
        }
        catch (NetException ex) when (ex.Error == NetError.AccessDenied)
        {
            Assert.Ignore("Raw sockets need an elevated (Administrator) test run.");
            throw; // unreachable
        }
    }

    [Test]
    public void Port_zero_gets_a_real_port()
    {
        using var socket = Open(AnyLoopbackPort);
        Assert.That(socket.LocalEndpoint.Port, Is.Not.Zero);
    }

    [Test]
    public void Binding_a_port_twice_fails_with_AddressInUse()
    {
        using var first = Open(AnyLoopbackPort);
        var ex = Assert.Throws<NetException>(() => new UdpSocket(first.LocalEndpoint));
        Assert.That(ex!.Error, Is.EqualTo(NetError.AddressInUse));
    }

    [Test]
    public void Datagram_round_trips_between_our_sockets()
    {
        using var client = Open(AnyLoopbackPort);
        using var server = Open(AnyLoopbackPort);

        client.SendTo("ping"u8, server.LocalEndpoint);
        byte[] request = server.Receive(out var from);
        server.SendTo("pong"u8, from);
        byte[] reply = client.Receive(out var replyFrom);

        Assert.Multiple(() =>
        {
            Assert.That(request, Is.EqualTo("ping"u8.ToArray()));
            Assert.That(from, Is.EqualTo(client.LocalEndpoint));
            Assert.That(reply, Is.EqualTo("pong"u8.ToArray()));
            Assert.That(replyFrom, Is.EqualTo(server.LocalEndpoint));
        });
    }

    [Test]
    public void Each_datagram_is_delivered_once()
    {
        using var client = Open(AnyLoopbackPort);
        using var server = Open(AnyLoopbackPort);

        client.SendTo([1], server.LocalEndpoint);
        server.Receive(out _);
        server.ReceiveTimeoutMs = 300;

        var ex = Assert.Throws<NetException>(() => server.Receive(out _));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [Test]
    public void Windows_udp_socket_accepts_our_datagrams()
    {
        // Windows checks our header and checksum before delivering.
        using var ours = Open(AnyLoopbackPort);
        using var windows = NetSocket.Udp();
        windows.Bind(AnyLoopbackPort);
        windows.ReceiveTimeoutMs = 2000;

        ours.SendTo([7, 8, 9], windows.LocalEndpoint);
        var buffer = new byte[64];
        int n = windows.ReceiveFrom(buffer, out var from);

        Assert.Multiple(() =>
        {
            Assert.That(buffer[..n], Is.EqualTo(new byte[] { 7, 8, 9 }));
            Assert.That(from, Is.EqualTo(ours.LocalEndpoint));
        });
    }

    [Test]
    public void We_accept_datagrams_from_a_windows_udp_socket()
    {
        // We check Windows' header and checksum with our own parser.
        using var ours = Open(AnyLoopbackPort);
        using var windows = NetSocket.Udp();
        windows.Bind(AnyLoopbackPort);

        windows.SendTo([4, 5, 6], ours.LocalEndpoint);
        byte[] payload = ours.Receive(out var from);

        Assert.Multiple(() =>
        {
            Assert.That(payload, Is.EqualTo(new byte[] { 4, 5, 6 }));
            Assert.That(from, Is.EqualTo(windows.LocalEndpoint));
        });
    }

    [Test]
    public void Datagrams_for_other_ports_are_ignored()
    {
        using var sender = Open(AnyLoopbackPort);
        using var other = Open(AnyLoopbackPort);
        using var target = Open(AnyLoopbackPort);

        sender.SendTo([0xAA], other.LocalEndpoint);
        sender.SendTo([0xBB], target.LocalEndpoint);

        Assert.That(target.Receive(out _), Is.EqualTo(new byte[] { 0xBB }));
    }

    [Test]
    public void Corrupted_datagrams_are_dropped()
    {
        using var target = Open(AnyLoopbackPort);
        using var raw = NetSocket.Raw(UdpPacket.Protocol);
        raw.Bind(AnyLoopbackPort);
        var source = new IpEndpoint(IPv4Address.Loopback, 40000);

        byte[] bad = UdpPacket.Build(source, target.LocalEndpoint, [0xBA, 0xD0]);
        bad[^1] ^= 0xFF;
        raw.SendTo(bad, target.LocalEndpoint with { Port = 0 });
        raw.SendTo(UdpPacket.Build(source, target.LocalEndpoint, [0x60, 0x0D]), target.LocalEndpoint with { Port = 0 });

        Assert.That(target.Receive(out _), Is.EqualTo(new byte[] { 0x60, 0x0D }));
    }

    [Test]
    public void Receive_times_out_with_TimedOut_error()
    {
        using var socket = Open(AnyLoopbackPort);
        socket.ReceiveTimeoutMs = 200;

        var ex = Assert.Throws<NetException>(() => socket.Receive(out _));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }
}
