using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

public class CloseTests
{
    private static readonly IpEndpoint ClientHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private static readonly IpEndpoint ServerHost = new(IPv4Address.Parse("10.0.0.2"), 1);
    private static readonly TcpSettings Settings = new(InitialRtoMs: 50, MaxRetries: 8, MinRtoMs: 20, TimeWaitMs: 100);

    private readonly List<IDisposable> _cleanup = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var item in _cleanup) item.Dispose();
        _cleanup.Clear();
    }

    private (TcpConnection Client, TcpConnection Server) Connect(int? lossySeed = null)
    {
        var network = new InMemoryNetwork();
        ILink Link(IpEndpoint host, int seedOffset)
        {
            ILink link = network.Attach(host);
            return lossySeed is int seed
                ? new LossyLink(link, new LinkFaults(seed + seedOffset, DropRate: 0.1, DuplicateRate: 0.05, MaxDelayMs: 10))
                : link;
        }
        var server = new TcpStack(Link(ServerHost, 0), Settings);
        var client = new TcpStack(Link(ClientHost, 100), Settings);
        var listener = server.Listen(80);
        _cleanup.AddRange([listener, client, server]);
        return (client.Connect(ServerHost, 80, 10_000), listener.Accept(10_000));
    }

    [Test]
    public void After_the_peer_closes_Receive_returns_the_data_then_zero()
    {
        var (client, server) = Connect();
        client.Send("bye"u8);
        client.Close();

        var data = DataTransferTests.ReceiveExactly(server, 3);
        int end = server.Receive(new byte[10], 2000);

        Assert.Multiple(() =>
        {
            Assert.That(data, Is.EqualTo("bye"u8.ToArray()));
            Assert.That(end, Is.Zero, "0 means end of stream");
            Assert.That(server.Receive(new byte[10], 2000), Is.Zero, "and keeps meaning it");
        });
    }

    [Test]
    public void When_both_sides_close_both_end_up_Closed_and_the_closer_waits_in_TIME_WAIT()
    {
        var (client, server) = Connect();
        client.Close();
        Assert.That(server.Receive(new byte[1], 2000), Is.Zero);
        server.Close();

        Assert.Multiple(() =>
        {
            Assert.That(TestWait.ForState(client, TcpState.TimeWait), Is.True, "the side that closed first waits");
            Assert.That(TestWait.ForState(server, TcpState.Closed), Is.True);
            Assert.That(TestWait.ForState(client, TcpState.Closed), Is.True, "and is done after TIME-WAIT");
        });
    }

    [Test]
    public void A_half_closed_connection_still_carries_data_the_other_way()
    {
        var (client, server) = Connect();
        client.Close();
        Assert.That(server.Receive(new byte[1], 2000), Is.Zero);

        server.Send("still here"u8);

        Assert.That(DataTransferTests.ReceiveExactly(client, 10), Is.EqualTo("still here"u8.ToArray()));
    }

    [Test]
    public void Sending_after_Close_is_an_error()
    {
        var (client, _) = Connect();
        client.Close();
        Assert.Throws<InvalidOperationException>(() => client.Send([1]));
    }

    [Test]
    public void Close_twice_is_harmless()
    {
        var (client, _) = Connect();
        client.Close();
        Assert.DoesNotThrow(client.Close);
    }

    [Test]
    public void Abort_resets_the_peer()
    {
        var (client, server) = Connect();
        client.Abort();

        var peerError = Assert.Throws<NetException>(() => server.Receive(new byte[1], 2000));
        var ownError = Assert.Throws<NetException>(() => client.Send([1]));

        Assert.Multiple(() =>
        {
            Assert.That(peerError!.Error, Is.EqualTo(NetError.ConnectionReset));
            Assert.That(ownError!.Error, Is.EqualTo(NetError.ConnectionAborted));
            Assert.That(client.State, Is.EqualTo(TcpState.Closed));
            Assert.That(TestWait.ForState(server, TcpState.Closed), Is.True);
        });
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void Close_over_a_lossy_network_delivers_everything_then_end_of_stream(int seed)
    {
        var (client, server) = Connect(lossySeed: seed);
        var data = new byte[64 * 1024];
        new Random(seed).NextBytes(data);

        // Send blocks once the send buffer is full, so read at the same time.
        var sending = Task.Run(() =>
        {
            client.Send(data);
            client.Close();
        });
        var received = DataTransferTests.ReceiveExactly(server, data.Length, 30_000);
        int end = server.Receive(new byte[1], 30_000);
        server.Close();

        Assert.Multiple(() =>
        {
            Assert.That(received, Is.EqualTo(data));
            Assert.That(end, Is.Zero);
            Assert.That(TestWait.ForState(server, TcpState.Closed, 30_000), Is.True);
            Assert.That(TestWait.ForState(client, TcpState.Closed, 30_000), Is.True);
        });
    }
}
