using SimpleNetSockets;
using SimpleUdp;

namespace SimpleUdp.Tests;

// Raw sockets hand us the IPv4 header in front of every packet; we only need to read it.
public class IPv4HeaderTests
{
    // A real captured header (UDP, 192.168.0.1 -> 192.168.0.199) with a valid checksum of 0xB861.
    private static byte[] Sample() =>
    [
        0x45, 0x00, 0x00, 0x73, 0x00, 0x00, 0x40, 0x00, 0x40, 0x11,
        0xB8, 0x61, 0xC0, 0xA8, 0x00, 0x01, 0xC0, 0xA8, 0x00, 0xC7,
        .. new byte[0x73 - 20],
    ];

    [Test]
    public void Parses_a_real_header()
    {
        Assert.That(IPv4Header.TryParse(Sample(), out var header), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(header.HeaderLength, Is.EqualTo(20));
            Assert.That(header.TotalLength, Is.EqualTo(0x73));
            Assert.That(header.Protocol, Is.EqualTo(17));
            Assert.That(header.Source, Is.EqualTo(IPv4Address.Parse("192.168.0.1")));
            Assert.That(header.Destination, Is.EqualTo(IPv4Address.Parse("192.168.0.199")));
        });
    }

    [Test]
    public void Rejects_a_bad_header_checksum()
    {
        var bytes = Sample();
        bytes[8] = 0x3F; // change TTL without fixing the checksum
        Assert.That(IPv4Header.TryParse(bytes, out _), Is.False);
    }

    [Test]
    public void Rejects_a_version_other_than_4()
    {
        var bytes = Sample();
        bytes[0] = 0x65;
        Assert.That(IPv4Header.TryParse(bytes, out _), Is.False);
    }

    [Test]
    public void Rejects_a_header_length_below_20_bytes()
    {
        var bytes = Sample();
        bytes[0] = 0x44;
        Assert.That(IPv4Header.TryParse(bytes, out _), Is.False);
    }

    [Test]
    public void Rejects_a_buffer_shorter_than_the_total_length()
    {
        Assert.That(IPv4Header.TryParse(Sample()[..50], out _), Is.False);
    }
}
