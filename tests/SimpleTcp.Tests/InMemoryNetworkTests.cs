using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

public class InMemoryNetworkTests
{
    private static readonly IpEndpoint A = new(IPv4Address.Parse("10.0.0.1"), 1000);
    private static readonly IpEndpoint B = new(IPv4Address.Parse("10.0.0.2"), 2000);

    [Test]
    public void Packet_is_delivered_with_the_sender_endpoint()
    {
        var network = new InMemoryNetwork();
        using var a = network.Attach(A);
        using var b = network.Attach(B);

        a.Send([1, 2, 3], B);
        bool ok = b.TryReceive(1000, out var packet, out var from);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(packet, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(from, Is.EqualTo(A));
            Assert.That(a.LocalEndpoint, Is.EqualTo(A));
        });
    }

    [Test]
    public void Receive_returns_false_on_timeout()
    {
        var network = new InMemoryNetwork();
        using var a = network.Attach(A);
        Assert.That(a.TryReceive(50, out _, out _), Is.False);
    }

    [Test]
    public void Packets_to_nobody_are_dropped_silently()
    {
        var network = new InMemoryNetwork();
        using var a = network.Attach(A);
        Assert.DoesNotThrow(() => a.Send([1], B));
    }

    [Test]
    public void The_sender_can_reuse_its_buffer_after_sending()
    {
        var network = new InMemoryNetwork();
        using var a = network.Attach(A);
        using var b = network.Attach(B);

        byte[] buffer = [1, 2, 3];
        a.Send(buffer, B);
        buffer[0] = 99;
        b.TryReceive(1000, out var packet, out _);

        Assert.That(packet, Is.EqualTo(new byte[] { 1, 2, 3 }));
    }

    [Test]
    public void Attaching_the_same_endpoint_twice_fails_with_AddressInUse()
    {
        var network = new InMemoryNetwork();
        using var a = network.Attach(A);

        var ex = Assert.Throws<NetException>(() => network.Attach(A));
        Assert.That(ex!.Error, Is.EqualTo(NetError.AddressInUse));
    }

    [Test]
    public void A_disposed_link_frees_its_endpoint()
    {
        var network = new InMemoryNetwork();
        network.Attach(A).Dispose();
        Assert.DoesNotThrow(() => network.Attach(A).Dispose());
    }
}
