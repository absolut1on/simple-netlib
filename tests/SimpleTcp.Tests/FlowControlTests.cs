using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// Small buffers on both sides, so a fast sender keeps running into a slow or absent reader.
public class FlowControlTests
{
    private static readonly IpEndpoint ClientHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private static readonly IpEndpoint ServerHost = new(IPv4Address.Parse("10.0.0.2"), 1);

    private TcpStack _client = null!, _server = null!;
    private TcpServer _listener = null!;

    [SetUp]
    public void SetUp()
    {
        var network = new InMemoryNetwork();
        var settings = new TcpSettings(InitialRtoMs: 50, MinRtoMs: 20, ReceiveWindow: 2000, SendBufferSize: 4000);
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

    [Test]
    public void A_reader_with_a_tiny_buffer_still_gets_everything()
    {
        var (client, server) = Connect();
        var data = new byte[100_000];
        new Random(3).NextBytes(data);

        var sending = Task.Run(() => client.Send(data));
        var received = new List<byte>();
        var chunk = new byte[100];
        while (received.Count < data.Length)
            received.AddRange(chunk[..server.Receive(chunk, 5000)]);

        Assert.Multiple(() =>
        {
            Assert.That(received, Is.EqualTo(data));
            Assert.That(sending.Wait(5000), Is.True);
        });
    }

    [Test]
    public void Send_times_out_when_the_peer_never_reads()
    {
        var (client, _) = Connect();

        // 2000 bytes fit in the peer's window and 4000 in our send buffer; the rest has nowhere to go.
        var ex = Assert.Throws<NetException>(() => client.Send(new byte[100_000], timeoutMs: 300));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [Test]
    public void A_stalled_sender_resumes_when_the_reader_comes_back()
    {
        var (client, server) = Connect();
        var data = new byte[20_000];
        new Random(4).NextBytes(data);

        var sending = Task.Run(() => client.Send(data));
        Thread.Sleep(300); // the window hits zero and the sender starts probing
        Assert.That(sending.IsCompleted, Is.False, "Send is blocked on a full buffer");

        var received = DataTransferTests.ReceiveExactly(server, data.Length);

        Assert.Multiple(() =>
        {
            Assert.That(received, Is.EqualTo(data));
            Assert.That(sending.Wait(5000), Is.True);
        });
    }
}
