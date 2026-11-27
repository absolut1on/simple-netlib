using SimpleNetSockets;

namespace SimpleIp.Tests;

public class IPv4PacketTests
{
    private static readonly IPv4Address Us = IPv4Address.Parse("10.0.0.2");
    private static readonly IPv4Address Kernel = IPv4Address.Parse("10.0.0.1");

    [Test]
    public void Header_matches_a_hand_computed_one()
    {
        byte[] packet = IPv4Packet.Build(Us, Kernel, IpProtocol.Icmp, new byte[8]);

        // Sum of the header's 16-bit words (checksum field as 0) is 0xD920, so the checksum is 0x26DF.
        byte[] expectedHeader =
        [
            0x45, 0x00, 0x00, 0x1C,  // version 4, 20-byte header, total length 28
            0x00, 0x00, 0x40, 0x00,  // identification 0, Don't Fragment
            0x40, 0x01, 0x26, 0xDF,  // TTL 64, protocol ICMP, header checksum
            0x0A, 0x00, 0x00, 0x02,  // source 10.0.0.2
            0x0A, 0x00, 0x00, 0x01,  // destination 10.0.0.1
        ];

        Assert.Multiple(() =>
        {
            Assert.That(packet[..20], Is.EqualTo(expectedHeader));
            Assert.That(packet[20..], Is.EqualTo(new byte[8]));
        });
    }

    [Test]
    public void Reproduces_a_real_captured_header_byte_for_byte()
    {
        // The same capture IPv4HeaderTests parses: UDP, 192.168.0.1 -> 192.168.0.199, total length 0x73.
        byte[] captured =
        [
            0x45, 0x00, 0x00, 0x73, 0x00, 0x00, 0x40, 0x00, 0x40, 0x11,
            0xB8, 0x61, 0xC0, 0xA8, 0x00, 0x01, 0xC0, 0xA8, 0x00, 0xC7,
        ];

        byte[] packet = IPv4Packet.Build(IPv4Address.Parse("192.168.0.1"), IPv4Address.Parse("192.168.0.199"),
            IpProtocol.Udp, new byte[0x73 - 20]);

        Assert.That(packet[..20], Is.EqualTo(captured));
    }

    [Test]
    public void Built_packets_parse_back()
    {
        byte[] packet = IPv4Packet.Build(Us, Kernel, IpProtocol.Udp, [1, 2, 3]);

        Assert.That(IPv4Header.TryParse(packet, out var header), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(header.Source, Is.EqualTo(Us));
            Assert.That(header.Destination, Is.EqualTo(Kernel));
            Assert.That(header.Protocol, Is.EqualTo(IpProtocol.Udp));
            Assert.That(header.TotalLength, Is.EqualTo(23));
        });
    }

    [Test]
    public void Payload_too_big_for_one_packet_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => IPv4Packet.Build(Us, Kernel, IpProtocol.Udp, new byte[IPv4Packet.MaxPayload + 1]));
    }

    [Test]
    public void Fragments_are_recognised()
    {
        byte[] whole = IPv4Packet.Build(Us, Kernel, IpProtocol.Udp, [1]);
        byte[] firstFragment = (byte[])whole.Clone();
        firstFragment[6] = 0x20; // More Fragments
        byte[] laterFragment = (byte[])whole.Clone();
        laterFragment[6] = 0x00;
        laterFragment[7] = 0x10; // fragment offset 16

        Assert.Multiple(() =>
        {
            Assert.That(IPv4Packet.IsFragment(whole), Is.False);
            Assert.That(IPv4Packet.IsFragment(firstFragment), Is.True);
            Assert.That(IPv4Packet.IsFragment(laterFragment), Is.True);
        });
    }
}
