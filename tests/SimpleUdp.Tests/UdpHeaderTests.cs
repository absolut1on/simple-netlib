using SimpleUdp;

namespace SimpleUdp.Tests;

public class UdpHeaderTests
{
    [Test]
    public void Writes_fields_big_endian()
    {
        var bytes = new byte[UdpHeader.Size];
        new UdpHeader(40000, 12345, 10, 0xCCF4).WriteTo(bytes);

        Assert.That(bytes, Is.EqualTo(new byte[] { 0x9C, 0x40, 0x30, 0x39, 0x00, 0x0A, 0xCC, 0xF4 }));
    }

    [Test]
    public void Write_then_parse_round_trips()
    {
        var header = new UdpHeader(1, 65535, 8, 0xABCD);
        var bytes = new byte[UdpHeader.Size];
        header.WriteTo(bytes);

        Assert.Multiple(() =>
        {
            Assert.That(UdpHeader.TryParse(bytes, out var parsed), Is.True);
            Assert.That(parsed, Is.EqualTo(header));
        });
    }

    [Test]
    public void Rejects_fewer_than_8_bytes()
    {
        Assert.That(UdpHeader.TryParse(new byte[7], out _), Is.False);
    }

    [TestCase((ushort)7, Description = "length smaller than the header itself")]
    [TestCase((ushort)11, Description = "length bigger than the bytes we got")]
    public void Rejects_impossible_length_field(ushort length)
    {
        var bytes = new byte[10];
        new UdpHeader(1, 2, length, 0).WriteTo(bytes);
        Assert.That(UdpHeader.TryParse(bytes, out _), Is.False);
    }
}
