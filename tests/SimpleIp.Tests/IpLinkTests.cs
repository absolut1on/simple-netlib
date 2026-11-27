using SimpleNetSockets;

namespace SimpleIp.Tests;

// IpLink lets a transport (TCP) use our IpStack as its ILink: one transport segment per IP packet.
public class IpLinkTests
{
    private static readonly IPv4Address Us = IPv4Address.Parse("10.0.0.2");
    private static readonly IPv4Address Kernel = IPv4Address.Parse("10.0.0.1");
    private const byte TestProtocol = 253;

    private QueuePacketDevice _device = null!;
    private IpStack _ip = null!;
    private IpLink _link = null!;

    [SetUp]
    public void SetUp()
    {
        _device = new QueuePacketDevice();
        _ip = new IpStack(_device, Us);
        _link = new IpLink(_ip, TestProtocol);
    }

    [TearDown]
    public void TearDown()
    {
        _link.Dispose();
        _ip.Dispose();
        _device.Dispose();
    }

    [Test]
    public void Its_local_endpoint_is_our_address_with_no_port()
    {
        // Ports belong to the transport above; at the IP level a host is just an address.
        Assert.That(_link.LocalEndpoint, Is.EqualTo(new IpEndpoint(Us, 0)));
    }

    [Test]
    public void Send_wraps_the_segment_in_an_IP_packet_of_its_protocol()
    {
        _link.Send([1, 2, 3], new IpEndpoint(Kernel, 0));

        var written = _device.NextWritten();

        Assert.That(IPv4Header.TryParse(written, out var header), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(header.Protocol, Is.EqualTo(TestProtocol));
            Assert.That(header.Destination, Is.EqualTo(Kernel));
            Assert.That(written![header.HeaderLength..], Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public void Packets_of_its_protocol_come_out_with_the_sender_address()
    {
        _device.Inject(IPv4Packet.Build(Kernel, Us, TestProtocol, [7, 8]));

        bool ok = _link.TryReceive(2000, out var segment, out var from);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(segment, Is.EqualTo(new byte[] { 7, 8 }));
            Assert.That(from, Is.EqualTo(new IpEndpoint(Kernel, 0)));
        });
    }

    [Test]
    public void Packets_of_other_protocols_are_not_delivered()
    {
        _device.Inject(IPv4Packet.Build(Kernel, Us, IpProtocol.Udp, [7, 8]));
        Assert.That(_link.TryReceive(300, out _, out _), Is.False);
    }
}

public class PacketWireTests
{
    [Test]
    public void What_one_end_writes_the_other_end_reads()
    {
        var (a, b) = PacketWire.Create();
        using (a)
        using (b)
        {
            a.Write([1, 2]);
            b.Write([3]);

            Assert.Multiple(() =>
            {
                Assert.That(b.TryRead(1000, out var atB), Is.True);
                Assert.That(atB, Is.EqualTo(new byte[] { 1, 2 }));
                Assert.That(a.TryRead(1000, out var atA), Is.True);
                Assert.That(atA, Is.EqualTo(new byte[] { 3 }));
            });
        }
    }

    [Test]
    public void Read_returns_false_on_timeout()
    {
        var (a, b) = PacketWire.Create();
        using (a)
        using (b)
            Assert.That(a.TryRead(50, out _), Is.False);
    }
}
