using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// The real link: packets ride inside our own UDP. Needs Administrator; otherwise reported as Ignored.
[Category("Admin")]
public class UdpLinkTests
{
    private static UdpLink Open()
    {
        try
        {
            return new UdpLink(new IpEndpoint(IPv4Address.Loopback, 0));
        }
        catch (NetException ex) when (ex.Error == NetError.AccessDenied)
        {
            Assert.Ignore("Raw sockets need an elevated (Administrator) test run.");
            throw; // unreachable
        }
    }

    [Test]
    public void Packet_round_trips_over_our_udp()
    {
        using var a = Open();
        using var b = Open();

        a.Send([1, 2, 3], b.LocalEndpoint);
        bool ok = b.TryReceive(2000, out var packet, out var from);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(packet, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(from, Is.EqualTo(a.LocalEndpoint));
        });
    }

    [Test]
    public void Receive_returns_false_on_timeout()
    {
        using var a = Open();
        Assert.That(a.TryReceive(100, out _, out _), Is.False);
    }
}
