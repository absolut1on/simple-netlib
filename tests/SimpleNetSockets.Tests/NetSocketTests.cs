using SimpleNetSockets;

namespace SimpleNetSockets.Tests;

// These talk to real Winsock over loopback.
public class NetSocketTests
{
    private static readonly IpEndpoint AnyLoopbackPort = new(IPv4Address.Loopback, 0);

    [Test]
    public void Binding_to_port_zero_gets_a_real_port()
    {
        using var socket = NetSocket.Udp();
        socket.Bind(AnyLoopbackPort);

        Assert.Multiple(() =>
        {
            Assert.That(socket.LocalEndpoint.Address, Is.EqualTo(IPv4Address.Loopback));
            Assert.That(socket.LocalEndpoint.Port, Is.Not.Zero);
        });
    }

    [Test]
    public void Udp_datagram_round_trips_over_loopback()
    {
        using var sender = NetSocket.Udp();
        using var receiver = NetSocket.Udp();
        sender.Bind(AnyLoopbackPort);
        receiver.Bind(AnyLoopbackPort);
        receiver.ReceiveTimeoutMs = 2000;

        byte[] payload = [1, 2, 3, 250, 255];
        int sent = sender.SendTo(payload, receiver.LocalEndpoint);

        var buffer = new byte[64];
        int received = receiver.ReceiveFrom(buffer, out var from);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.EqualTo(payload.Length));
            Assert.That(buffer[..received], Is.EqualTo(payload));
            Assert.That(from, Is.EqualTo(sender.LocalEndpoint));
        });
    }

    [Test]
    public void Receive_times_out_with_TimedOut_error()
    {
        using var socket = NetSocket.Udp();
        socket.Bind(AnyLoopbackPort);
        socket.ReceiveTimeoutMs = 100;

        var ex = Assert.Throws<NetException>(() => socket.ReceiveFrom(new byte[16], out _));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [Test]
    public void Binding_a_port_twice_fails_with_AddressInUse()
    {
        using var first = NetSocket.Udp();
        first.Bind(AnyLoopbackPort);
        using var second = NetSocket.Udp();

        var ex = Assert.Throws<NetException>(() => second.Bind(first.LocalEndpoint));
        Assert.That(ex!.Error, Is.EqualTo(NetError.AddressInUse));
    }

    [Test]
    public void Using_a_disposed_socket_throws()
    {
        var socket = NetSocket.Udp();
        socket.Dispose();

        Assert.Throws<ObjectDisposedException>(() => socket.Bind(AnyLoopbackPort));
    }
}

// The experiment that decides simple-udp's design: can we send and receive UDP through raw sockets?
// Raw sockets need Administrator; without it these are reported as Ignored, not failed.
[Category("Admin")]
public class RawSocketTests
{
    private static NetSocket OpenRawUdpOrIgnore()
    {
        try
        {
            return NetSocket.Raw(NetSocket.ProtocolUdp);
        }
        catch (NetException ex) when (ex.Error == NetError.AccessDenied)
        {
            Assert.Ignore("Raw sockets need an elevated (Administrator) test run.");
            throw; // unreachable
        }
    }

    [Test]
    public void Raw_socket_can_send_a_hand_built_udp_datagram()
    {
        using var raw = OpenRawUdpOrIgnore();
        raw.Bind(new IpEndpoint(IPv4Address.Loopback, 0));

        using var receiver = NetSocket.Udp();
        receiver.Bind(new IpEndpoint(IPv4Address.Loopback, 0));
        receiver.ReceiveTimeoutMs = 2000;

        byte[] payload = [0xCA, 0xFE];
        ushort sourcePort = 40000, destPort = receiver.LocalEndpoint.Port;
        int length = 8 + payload.Length;
        byte[] datagram =
        [
            (byte)(sourcePort >> 8), (byte)sourcePort,
            (byte)(destPort >> 8), (byte)destPort,
            (byte)(length >> 8), (byte)length,
            0, 0, // checksum 0 = "not computed", legal for UDP over IPv4
            .. payload,
        ];

        // Port is ignored for raw sockets; the destination port lives in our UDP header.
        raw.SendTo(datagram, new IpEndpoint(IPv4Address.Loopback, 0));

        var buffer = new byte[64];
        int received = receiver.ReceiveFrom(buffer, out var from);

        Assert.Multiple(() =>
        {
            Assert.That(buffer[..received], Is.EqualTo(payload));
            Assert.That(from.Port, Is.EqualTo(sourcePort));
        });
    }

    [Test]
    public void Raw_socket_with_receive_all_sees_udp_packets()
    {
        using var raw = OpenRawUdpOrIgnore();
        raw.Bind(new IpEndpoint(IPv4Address.Loopback, 0));
        raw.SetReceiveAll(true);
        raw.ReceiveTimeoutMs = 2000;

        using var sender = NetSocket.Udp();
        using var target = NetSocket.Udp();
        sender.Bind(new IpEndpoint(IPv4Address.Loopback, 0));
        target.Bind(new IpEndpoint(IPv4Address.Loopback, 0));
        sender.SendTo([0xBE, 0xEF], target.LocalEndpoint);

        // Raw receives include the IPv4 header. Skip unrelated traffic until we see ours.
        var buffer = new byte[65535];
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            int n = raw.ReceiveFrom(buffer, out _);
            int ipHeaderLength = (buffer[0] & 0x0F) * 4;
            bool isUdp = buffer[9] == NetSocket.ProtocolUdp;
            int destPort = (buffer[ipHeaderLength + 2] << 8) | buffer[ipHeaderLength + 3];
            if (isUdp && destPort == target.LocalEndpoint.Port)
            {
                Assert.That(buffer[(ipHeaderLength + 8)..n], Is.EqualTo(new byte[] { 0xBE, 0xEF }));
                return;
            }
        }
        Assert.Fail("Raw socket never saw our UDP packet.");
    }
}
