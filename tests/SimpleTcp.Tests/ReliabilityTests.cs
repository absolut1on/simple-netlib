using System.Security.Cryptography;
using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// End-to-end over a network that drops, duplicates, delays and reorders in both directions.
public class ReliabilityTests
{
    private static readonly IpEndpoint ClientHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private static readonly IpEndpoint ServerHost = new(IPv4Address.Parse("10.0.0.2"), 1);
    private static readonly TcpSettings Settings = new(InitialRtoMs: 50, MaxRetries: 10, MinRtoMs: 20);
    private const int Timeout = 30_000;

    private readonly List<IDisposable> _cleanup = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var item in _cleanup) item.Dispose();
        _cleanup.Clear();
    }

    private (TcpConnection Client, TcpConnection Server) ConnectOverLossyNetwork(int seed)
    {
        var network = new InMemoryNetwork();
        var server = new TcpStack(new LossyLink(network.Attach(ServerHost), Faults(seed)), Settings);
        var client = new TcpStack(new LossyLink(network.Attach(ClientHost), Faults(seed + 100)), Settings);
        var listener = server.Listen(80);
        _cleanup.AddRange([listener, client, server]);

        return (client.Connect(ServerHost, 80, Timeout), listener.Accept(Timeout));
    }

    private static LinkFaults Faults(int seed) => new(seed, DropRate: 0.1, DuplicateRate: 0.05, MaxDelayMs: 10);

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void A_quarter_megabyte_arrives_intact(int seed)
    {
        var (client, server) = ConnectOverLossyNetwork(seed);
        var data = new byte[256 * 1024];
        new Random(seed).NextBytes(data);

        // Send blocks once the send buffer is full, so read at the same time.
        var sending = Task.Run(() => client.Send(data));
        var received = DataTransferTests.ReceiveExactly(server, data.Length, Timeout);
        sending.Wait(Timeout);

        Assert.That(SHA256.HashData(received), Is.EqualTo(SHA256.HashData(data)));
    }

    [Test]
    public void Request_and_reply_survive_the_lossy_network()
    {
        var (client, server) = ConnectOverLossyNetwork(seed: 7);

        for (int round = 0; round < 20; round++)
        {
            byte[] request = [(byte)round, 1, 2, 3];
            client.Send(request);
            server.Send(DataTransferTests.ReceiveExactly(server, 4, Timeout));
            Assert.That(DataTransferTests.ReceiveExactly(client, 4, Timeout), Is.EqualTo(request));
        }
    }

    [Test]
    public void A_peer_that_vanishes_makes_the_connection_time_out()
    {
        var network = new InMemoryNetwork();
        var settings = new TcpSettings(InitialRtoMs: 50, MaxRetries: 3, MinRtoMs: 20);
        var server = new TcpStack(network.Attach(ServerHost), settings);
        var client = new TcpStack(network.Attach(ClientHost), settings);
        _cleanup.Add(client);
        using var listener = server.Listen(80);
        var connection = client.Connect(ServerHost, 80, 5000);
        listener.Accept(5000);

        server.Dispose(); // the server host disappears without a word
        connection.Send([1, 2, 3]);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (connection.State != TcpState.Closed && DateTime.UtcNow < deadline)
            Thread.Sleep(20);
        Assert.That(connection.State, Is.EqualTo(TcpState.Closed));
    }
}
