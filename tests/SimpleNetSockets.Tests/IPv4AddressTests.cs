using SimpleNetSockets;

namespace SimpleNetSockets.Tests;

public class IPv4AddressTests
{
    [TestCase("0.0.0.0")]
    [TestCase("127.0.0.1")]
    [TestCase("192.168.1.10")]
    [TestCase("255.255.255.255")]
    public void Parse_then_ToString_round_trips(string text)
    {
        Assert.That(IPv4Address.Parse(text).ToString(), Is.EqualTo(text));
    }

    [TestCase("")]
    [TestCase("1.2.3")]
    [TestCase("1.2.3.4.5")]
    [TestCase("256.0.0.1")]
    [TestCase("1..2.3")]
    [TestCase("a.b.c.d")]
    [TestCase(" 1.2.3.4")]
    [TestCase("1.2.3.-4")]
    [TestCase("1234.1.1.1")]
    [TestCase("1.2.3.4.")]
    public void Parse_rejects_invalid_text(string text)
    {
        Assert.Multiple(() =>
        {
            Assert.That(IPv4Address.TryParse(text, out _), Is.False);
            Assert.Throws<FormatException>(() => IPv4Address.Parse(text));
        });
    }

    [Test]
    public void Well_known_addresses()
    {
        Assert.Multiple(() =>
        {
            Assert.That(IPv4Address.Loopback, Is.EqualTo(IPv4Address.Parse("127.0.0.1")));
            Assert.That(IPv4Address.Any, Is.EqualTo(IPv4Address.Parse("0.0.0.0")));
        });
    }

    [Test]
    public void Equal_addresses_compare_and_hash_by_value()
    {
        var a = IPv4Address.Parse("10.0.0.1");
        var b = IPv4Address.Parse("10.0.0.1");
        Assert.Multiple(() =>
        {
            Assert.That(a, Is.EqualTo(b));
            Assert.That(a == b, Is.True);
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
            Assert.That(a, Is.Not.EqualTo(IPv4Address.Parse("10.0.0.2")));
        });
    }

    [Test]
    public void Bytes_are_in_network_order()
    {
        var address = IPv4Address.Parse("192.168.1.10");
        Assert.Multiple(() =>
        {
            Assert.That(address.GetBytes(), Is.EqualTo(new byte[] { 192, 168, 1, 10 }));
            Assert.That(new IPv4Address(192, 168, 1, 10), Is.EqualTo(address));
            Assert.That(IPv4Address.FromBytes([192, 168, 1, 10]), Is.EqualTo(address));
        });
    }
}
