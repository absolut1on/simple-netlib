using SimpleNetSockets;
using SimpleUdp;

namespace SimpleUdp.Tests;

public class UdpPacketTests
{
    private static readonly IpEndpoint Source = new(IPv4Address.Loopback, 40000);
    private static readonly IpEndpoint Destination = new(IPv4Address.Loopback, 12345);

    [Test]
    public void Build_matches_a_hand_computed_datagram()
    {
        // Checksum worked out by hand: pseudo-header + header + "hi", folded and complemented.
        byte[] datagram = UdpPacket.Build(Source, Destination, "hi"u8);

        Assert.That(datagram, Is.EqualTo(new byte[] { 0x9C, 0x40, 0x30, 0x39, 0x00, 0x0A, 0xCC, 0xF4, 0x68, 0x69 }));
    }

    [Test]
    public void A_computed_checksum_of_zero_is_sent_as_all_ones()
    {
        // This payload makes the one's-complement sum 0xFFFF, so the checksum would be 0.
        // 0 means "no checksum" in UDP, so RFC 768 says send 0xFFFF instead.
        byte[] datagram = UdpPacket.Build(Source, Destination, [0x35, 0x5E]);

        Assert.That(datagram[6..8], Is.EqualTo(new byte[] { 0xFF, 0xFF }));
    }

    [Test]
    public void Build_then_parse_returns_ports_and_payload()
    {
        byte[] datagram = UdpPacket.Build(Source, Destination, [1, 2, 3]);

        bool ok = UdpPacket.TryParse(datagram, Source.Address, Destination.Address, out var header, out var payload);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(header.SourcePort, Is.EqualTo(Source.Port));
            Assert.That(header.DestinationPort, Is.EqualTo(Destination.Port));
            Assert.That(payload, Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public void Parse_rejects_a_corrupted_datagram()
    {
        byte[] datagram = UdpPacket.Build(Source, Destination, [1, 2, 3]);
        datagram[^1] ^= 0xFF;

        Assert.That(UdpPacket.TryParse(datagram, Source.Address, Destination.Address, out _, out _), Is.False);
    }

    [Test]
    public void Parse_rejects_a_datagram_meant_for_another_address()
    {
        // The pseudo-header puts the IPs inside the checksum, so a misdelivered packet fails it.
        byte[] datagram = UdpPacket.Build(Source, Destination, [1, 2, 3]);

        Assert.That(UdpPacket.TryParse(datagram, Source.Address, IPv4Address.Parse("10.0.0.1"), out _, out _), Is.False);
    }

    [Test]
    public void Parse_accepts_checksum_zero_as_not_computed()
    {
        byte[] datagram = UdpPacket.Build(Source, Destination, [1, 2, 3]);
        datagram[6] = 0;
        datagram[7] = 0;

        Assert.That(UdpPacket.TryParse(datagram, Source.Address, Destination.Address, out _, out _), Is.True);
    }

    [Test]
    public void Parse_ignores_bytes_past_the_length_field()
    {
        byte[] datagram = [.. UdpPacket.Build(Source, Destination, [1, 2, 3]), 0xEE, 0xEE];

        bool ok = UdpPacket.TryParse(datagram, Source.Address, Destination.Address, out _, out var payload);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(payload, Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public void Build_rejects_a_payload_too_big_for_one_IPv4_packet()
    {
        Assert.Throws<ArgumentException>(() => UdpPacket.Build(Source, Destination, new byte[UdpPacket.MaxPayload + 1]));
    }
}
