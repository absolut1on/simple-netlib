using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

public class DataTransferTests
{
    private static readonly IpEndpoint ClientHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private static readonly IpEndpoint ServerHost = new(IPv4Address.Parse("10.0.0.2"), 1);

    private TcpStack _client = null!, _server = null!;
    private TcpServer _listener = null!;

    [SetUp]
    public void SetUp()
    {
        var network = new InMemoryNetwork();
        var settings = new TcpSettings(InitialRtoMs: 50, MaxRetries: 6);
        _server = new TcpStack(network.Attach(ServerHost), settings);
        _client = new TcpStack(network.Attach(ClientHost), settings);
        _listener = _server.Listen(80);
    }

    [TearDown]
    public void TearDown()
    {
        _listener.Dispose();
        _client.Dispose();
        _server.Dispose();
    }

    private (TcpConnection Client, TcpConnection Server) Connect() =>
        (_client.Connect(ServerHost, 80, 5000), _listener.Accept(5000));

    // TCP is a byte stream: one Send may arrive over several Receives, so keep reading until we have it all.
    internal static byte[] ReceiveExactly(TcpConnection connection, int count, int timeoutMs = 5000)
    {
        var result = new byte[count];
        int got = 0;
        while (got < count)
            got += connection.Receive(result.AsSpan(got), timeoutMs);
        return result;
    }

    [Test]
    public void A_small_message_arrives_intact()
    {
        var (client, server) = Connect();
        client.Send("hello"u8);
        Assert.That(ReceiveExactly(server, 5), Is.EqualTo("hello"u8.ToArray()));
    }

    [Test]
    public void Data_flows_both_ways()
    {
        var (client, server) = Connect();

        client.Send("ping"u8);
        server.Send(ReceiveExactly(server, 4));

        Assert.That(ReceiveExactly(client, 4), Is.EqualTo("ping"u8.ToArray()));
    }

    [Test]
    public void A_megabyte_arrives_intact_and_in_order()
    {
        // Far bigger than one segment (MSS) and the peer's window, so this exercises both.
        var (client, server) = Connect();
        var data = new byte[1024 * 1024];
        new Random(1).NextBytes(data);

        // Send blocks once the send buffer is full, so read at the same time.
        var sending = Task.Run(() => client.Send(data));

        Assert.Multiple(() =>
        {
            Assert.That(ReceiveExactly(server, data.Length), Is.EqualTo(data));
            Assert.That(sending.Wait(5000), Is.True);
        });
    }

    [Test]
    public void Separate_sends_join_into_one_stream()
    {
        var (client, server) = Connect();
        client.Send("ab"u8);
        client.Send("cd"u8);
        Assert.That(ReceiveExactly(server, 4), Is.EqualTo("abcd"u8.ToArray()));
    }

    [Test]
    public void Receive_returns_what_fits_and_keeps_the_rest()
    {
        var (client, server) = Connect();
        client.Send([1, 2, 3, 4, 5, 6]);
        ReceiveExactly(server, 0); // nothing; just make sure the API tolerates it

        var first = ReceiveExactly(server, 4);
        var rest = ReceiveExactly(server, 2);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
            Assert.That(rest, Is.EqualTo(new byte[] { 5, 6 }));
        });
    }

    [Test]
    public void Receive_times_out_when_nothing_was_sent()
    {
        var (_, server) = Connect();
        var ex = Assert.Throws<NetException>(() => server.Receive(new byte[10], 100));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }
}
