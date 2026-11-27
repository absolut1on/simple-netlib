using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

public class LossyLinkTests
{
    private static readonly IpEndpoint SenderEndpoint = new(IPv4Address.Parse("10.0.0.1"), 1000);
    private static readonly IpEndpoint ReceiverEndpoint = new(IPv4Address.Parse("10.0.0.2"), 2000);

    // Sends packets 0..count-1 (each packet is its index as 2 bytes) through a lossy receiver
    // and returns the indexes in the order they arrived.
    private static List<int> SendThrough(LinkFaults faults, int count)
    {
        var network = new InMemoryNetwork();
        using var sender = network.Attach(SenderEndpoint);
        using var receiver = new LossyLink(network.Attach(ReceiverEndpoint), faults);

        for (int i = 0; i < count; i++)
            sender.Send([(byte)(i >> 8), (byte)i], ReceiverEndpoint);

        var arrived = new List<int>();
        while (receiver.TryReceive(faults.MaxDelayMs + 100, out var packet, out var from))
        {
            Assert.That(from, Is.EqualTo(SenderEndpoint));
            arrived.Add(packet[0] << 8 | packet[1]);
        }
        return arrived;
    }

    [Test]
    public void No_faults_passes_everything_through_in_order()
    {
        Assert.That(SendThrough(new LinkFaults(Seed: 1), 100), Is.EqualTo(Enumerable.Range(0, 100)));
    }

    [Test]
    public void Drop_rate_of_1_drops_everything()
    {
        Assert.That(SendThrough(new LinkFaults(Seed: 1, DropRate: 1.0), 20), Is.Empty);
    }

    [Test]
    public void Drop_rate_drops_about_that_share_of_packets()
    {
        int arrived = SendThrough(new LinkFaults(Seed: 1, DropRate: 0.3), 1000).Count;
        Assert.That(arrived, Is.InRange(600, 800));
    }

    [Test]
    public void Duplicate_rate_of_1_delivers_everything_twice()
    {
        var arrived = SendThrough(new LinkFaults(Seed: 1, DuplicateRate: 1.0), 10);
        Assert.That(arrived, Is.EqualTo(Enumerable.Range(0, 10).SelectMany(i => new[] { i, i })));
    }

    [Test]
    public void Random_delay_reorders_but_loses_nothing()
    {
        var arrived = SendThrough(new LinkFaults(Seed: 1, MaxDelayMs: 30), 100);

        Assert.Multiple(() =>
        {
            Assert.That(arrived, Is.EquivalentTo(Enumerable.Range(0, 100)));
            Assert.That(arrived, Is.Not.EqualTo(Enumerable.Range(0, 100)));
        });
    }

    [Test]
    public void The_same_seed_gives_the_same_losses()
    {
        var faults = new LinkFaults(Seed: 42, DropRate: 0.5, DuplicateRate: 0.2);
        var firstRun = SendThrough(faults, 200);
        var secondRun = SendThrough(faults, 200);
        Assert.That(secondRun, Is.EqualTo(firstRun));
    }
}
