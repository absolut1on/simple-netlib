using System.Text;
using SimpleNetSockets;

namespace SimpleUdp.Tests;

// UDP on top of our own IP, driven through a fake packet device.
public class UdpLayerTests
{
    private static readonly IPv4Address Us = IPv4Address.Parse("10.0.0.2");
    private static readonly IPv4Address Kernel = IPv4Address.Parse("10.0.0.1");

    private QueuePacketDevice _device = null!;
    private IpStack _ip = null!;
    private UdpLayer _udp = null!;

    [SetUp]
    public void SetUp()
    {
        _device = new QueuePacketDevice();
        _ip = new IpStack(_device, Us);
        _udp = new UdpLayer(_ip);
    }

    [TearDown]
    public void TearDown()
    {
        _ip.Dispose();
        _device.Dispose();
    }

    private static byte[] FromKernel(ushort sourcePort, ushort destinationPort, byte[] payload) =>
        IPv4Packet.Build(Kernel, Us, IpProtocol.Udp,
            UdpPacket.Build(new IpEndpoint(Kernel, sourcePort), new IpEndpoint(Us, destinationPort), payload));

    [Test]
    public void A_datagram_to_a_bound_port_is_received_with_its_sender()
    {
        using var port = _udp.Bind(7000);
        port.ReceiveTimeoutMs = 2000;

        _device.Inject(FromKernel(40000, 7000, "hi"u8.ToArray()));
        byte[] payload = port.Receive(out var from);

        Assert.Multiple(() =>
        {
            Assert.That(payload, Is.EqualTo("hi"u8.ToArray()));
            Assert.That(from, Is.EqualTo(new IpEndpoint(Kernel, 40000)));
        });
    }

    [Test]
    public void SendTo_writes_a_valid_IP_packet_with_a_valid_UDP_datagram()
    {
        using var port = _udp.Bind(7000);

        port.SendTo([1, 2, 3], new IpEndpoint(Kernel, 9000));
        var written = _device.NextWritten();

        Assert.That(IPv4Header.TryParse(written, out var ip), Is.True);
        Assert.That(UdpPacket.TryParse(written.AsSpan(ip.HeaderLength), Us, Kernel, out var udp, out var payload), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(ip.Protocol, Is.EqualTo(IpProtocol.Udp));
            Assert.That(ip.Destination, Is.EqualTo(Kernel));
            Assert.That(udp.SourcePort, Is.EqualTo(7000));
            Assert.That(udp.DestinationPort, Is.EqualTo(9000));
            Assert.That(payload, Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public void A_corrupted_datagram_is_dropped()
    {
        using var port = _udp.Bind(7000);
        port.ReceiveTimeoutMs = 300;
        byte[] packet = FromKernel(40000, 7000, [1, 2, 3]);
        packet[^1] ^= 0xFF;

        _device.Inject(packet);

        var ex = Assert.Throws<NetException>(() => port.Receive(out _));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [Test]
    public void A_closed_port_answers_with_ICMP_port_unreachable()
    {
        byte[] packet = FromKernel(40000, 7999, [1, 2, 3]);
        _device.Inject(packet);

        var written = _device.NextWritten();

        Assert.That(IPv4Header.TryParse(written, out var ip), Is.True);
        var icmp = written![ip.HeaderLength..];
        Assert.Multiple(() =>
        {
            Assert.That(ip.Protocol, Is.EqualTo(IpProtocol.Icmp));
            Assert.That(ip.Destination, Is.EqualTo(Kernel));
            Assert.That(icmp[0], Is.EqualTo(Icmp.DestinationUnreachable));
            Assert.That(icmp[1], Is.EqualTo(Icmp.PortUnreachable));
            Assert.That(icmp[8..], Is.EqualTo(packet[..28]), "the original IP header + the 8-byte UDP header");
        });
    }

    [Test]
    public void A_corrupted_datagram_to_a_closed_port_gets_no_answer()
    {
        byte[] packet = FromKernel(40000, 7999, [1, 2, 3]);
        packet[^1] ^= 0xFF;
        _device.Inject(packet);

        Assert.That(_device.NextWritten(300), Is.Null);
    }

    [Test]
    public void Binding_a_port_twice_fails_with_AddressInUse()
    {
        using var first = _udp.Bind(7000);
        var ex = Assert.Throws<NetException>(() => _udp.Bind(7000));
        Assert.That(ex!.Error, Is.EqualTo(NetError.AddressInUse));
    }

    [Test]
    public void Port_zero_gets_a_free_ephemeral_port_on_our_address()
    {
        using var a = _udp.Bind(0);
        using var b = _udp.Bind(0);

        Assert.Multiple(() =>
        {
            Assert.That(a.LocalEndpoint.Address, Is.EqualTo(Us));
            Assert.That(a.LocalEndpoint.Port, Is.InRange(49152, 65535));
            Assert.That(b.LocalEndpoint.Port, Is.Not.EqualTo(a.LocalEndpoint.Port));
        });
    }

    [Test]
    public void Closing_a_port_frees_it()
    {
        _udp.Bind(7000).Dispose();
        Assert.DoesNotThrow(() => _udp.Bind(7000).Dispose());
    }

    [Test]
    public void Receive_times_out_with_TimedOut()
    {
        using var port = _udp.Bind(7000);
        port.ReceiveTimeoutMs = 100;

        var ex = Assert.Throws<NetException>(() => port.Receive(out _));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [Test]
    public void Datagrams_queue_up_in_arrival_order()
    {
        using var port = _udp.Bind(7000);
        port.ReceiveTimeoutMs = 2000;

        _device.Inject(FromKernel(40000, 7000, "one"u8.ToArray()));
        _device.Inject(FromKernel(40000, 7000, "two"u8.ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.ASCII.GetString(port.Receive(out _)), Is.EqualTo("one"));
            Assert.That(Encoding.ASCII.GetString(port.Receive(out _)), Is.EqualTo("two"));
        });
    }
}
