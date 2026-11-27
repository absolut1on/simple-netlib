using System.Collections.Concurrent;
using SimpleNetSockets;

namespace SimpleIp.Tests;

public class IpStackTests
{
    private static readonly IPv4Address Us = IPv4Address.Parse("10.0.0.2");
    private static readonly IPv4Address Kernel = IPv4Address.Parse("10.0.0.1");
    private static readonly byte[] EchoRequest = [0x08, 0x00, 0x7D, 0x61, 0x12, 0x34, 0x00, 0x01, 0x68, 0x69];
    private const byte TestProtocol = 253; // RFC 3692: reserved for experiments

    private QueuePacketDevice _device = null!;
    private IpStack _stack = null!;

    [SetUp]
    public void SetUp()
    {
        _device = new QueuePacketDevice();
        _stack = new IpStack(_device, Us);
    }

    [TearDown]
    public void TearDown()
    {
        _stack.Dispose();
        _device.Dispose();
    }

    private BlockingCollection<IpPacket> CollectTestProtocol()
    {
        var delivered = new BlockingCollection<IpPacket>();
        _stack.Register(TestProtocol, delivered.Add);
        return delivered;
    }

    [Test]
    public void Answers_ping()
    {
        _device.Inject(IPv4Packet.Build(Kernel, Us, IpProtocol.Icmp, EchoRequest));

        var written = _device.NextWritten();

        Assert.That(written, Is.Not.Null);
        Assert.That(IPv4Header.TryParse(written, out var header), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(header.Source, Is.EqualTo(Us));
            Assert.That(header.Destination, Is.EqualTo(Kernel));
            Assert.That(header.Protocol, Is.EqualTo(IpProtocol.Icmp));
            Assert.That(written![20], Is.Zero, "ICMP type 0: echo reply");
        });
    }

    [Test]
    public void Delivers_packets_to_the_handler_registered_for_their_protocol()
    {
        var delivered = CollectTestProtocol();

        _device.Inject(IPv4Packet.Build(Kernel, Us, TestProtocol, [7, 8, 9]));

        Assert.That(delivered.TryTake(out var packet, 2000), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(packet.Source, Is.EqualTo(Kernel));
            Assert.That(packet.Payload.ToArray(), Is.EqualTo(new byte[] { 7, 8, 9 }));
            Assert.That(packet.Bytes[..20], Is.EqualTo(IPv4Packet.Build(Kernel, Us, TestProtocol, [7, 8, 9])[..20]),
                "the whole packet is available too, for ICMP errors that quote it");
        });
    }

    [Test]
    public void Send_writes_a_valid_packet_from_our_address()
    {
        _stack.Send(TestProtocol, Kernel, [4, 5]);

        var written = _device.NextWritten();

        Assert.That(IPv4Header.TryParse(written, out var header), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(header.Source, Is.EqualTo(Us));
            Assert.That(header.Destination, Is.EqualTo(Kernel));
            Assert.That(written![20..], Is.EqualTo(new byte[] { 4, 5 }));
        });
    }

    [Test]
    public void SendUnreachable_quotes_the_original_header_and_first_8_data_bytes()
    {
        var delivered = CollectTestProtocol();
        byte[] original = IPv4Packet.Build(Kernel, Us, TestProtocol, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        _device.Inject(original);
        Assert.That(delivered.TryTake(out var packet, 2000), Is.True);

        _stack.SendUnreachable(packet, Icmp.PortUnreachable);
        var written = _device.NextWritten();

        Assert.That(IPv4Header.TryParse(written, out var header), Is.True);
        var icmp = written![20..];
        Assert.Multiple(() =>
        {
            Assert.That(header.Destination, Is.EqualTo(Kernel));
            Assert.That(header.Protocol, Is.EqualTo(IpProtocol.Icmp));
            Assert.That(icmp[0], Is.EqualTo(Icmp.DestinationUnreachable));
            Assert.That(icmp[1], Is.EqualTo(Icmp.PortUnreachable));
            Assert.That(icmp[8..], Is.EqualTo(original[..28]));
        });
    }

    [Test]
    public void Drops_packets_for_another_address()
    {
        _device.Inject(IPv4Packet.Build(Kernel, IPv4Address.Parse("10.0.0.3"), IpProtocol.Icmp, EchoRequest));
        Assert.That(_device.NextWritten(300), Is.Null);
    }

    [Test]
    public void Drops_packets_with_a_bad_header_checksum()
    {
        byte[] packet = IPv4Packet.Build(Kernel, Us, IpProtocol.Icmp, EchoRequest);
        packet[8] ^= 0x01; // change the TTL without fixing the checksum
        _device.Inject(packet);

        Assert.That(_device.NextWritten(300), Is.Null);
    }

    [Test]
    public void Drops_fragments()
    {
        // shortcut in the stack: no reassembly. A fragment must not be mistaken for a whole packet.
        var delivered = CollectTestProtocol();

        byte[] packet = IPv4Packet.Build(Kernel, Us, TestProtocol, [1, 2, 3]);
        packet[6] = 0x20; // More Fragments
        packet[10] = packet[11] = 0;
        ushort checksum = InternetChecksum.Compute(packet.AsSpan(0, 20));
        packet[10] = (byte)(checksum >> 8);
        packet[11] = (byte)checksum;
        _device.Inject(packet);

        Assert.That(delivered.TryTake(out _, 300), Is.False);
    }

    [Test]
    public void Ignores_trailing_bytes_after_the_total_length()
    {
        var delivered = CollectTestProtocol();

        _device.Inject([.. IPv4Packet.Build(Kernel, Us, TestProtocol, [1, 2]), 0xEE, 0xEE]);

        Assert.That(delivered.TryTake(out var packet, 2000), Is.True);
        Assert.That(packet.Payload.ToArray(), Is.EqualTo(new byte[] { 1, 2 }));
    }
}
