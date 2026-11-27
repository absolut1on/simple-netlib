using System.Text;
using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// TcpStream is a System.IO.Stream, so the standard readers and writers work on our TCP.
public class TcpStreamTests
{
    private static readonly IpEndpoint ClientHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private static readonly IpEndpoint ServerHost = new(IPv4Address.Parse("10.0.0.2"), 1);

    private TcpStack _client = null!, _server = null!;
    private TcpServer _listener = null!;

    [SetUp]
    public void SetUp()
    {
        var network = new InMemoryNetwork();
        var settings = new TcpSettings(InitialRtoMs: 50, MinRtoMs: 20, TimeWaitMs: 100);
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

    [Test]
    public void Lines_written_with_StreamWriter_are_read_with_StreamReader()
    {
        using var clientStream = _client.Connect(ServerHost, 80, 5000).GetStream();
        using var serverStream = _listener.Accept(5000).GetStream();
        using var writer = new StreamWriter(clientStream) { AutoFlush = true };
        using var reader = new StreamReader(serverStream);

        writer.WriteLine("hello over our own TCP");

        Assert.That(reader.ReadLine(), Is.EqualTo("hello over our own TCP"));
    }

    [Test]
    public void Disposing_the_writer_closes_the_connection_so_ReadToEnd_finishes()
    {
        var clientStream = _client.Connect(ServerHost, 80, 5000).GetStream();
        using var serverStream = _listener.Accept(5000).GetStream();

        using (var writer = new StreamWriter(clientStream))
        {
            writer.Write("line1\nline2\n");
        }

        using var reader = new StreamReader(serverStream);
        Assert.That(reader.ReadToEnd(), Is.EqualTo("line1\nline2\n"));
    }

    [Test]
    public void Read_honours_ReadTimeout()
    {
        _client.Connect(ServerHost, 80, 5000);
        using var serverStream = _listener.Accept(5000).GetStream();
        serverStream.ReadTimeout = 100;

        var ex = Assert.Throws<NetException>(() => serverStream.ReadByte());
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [Test]
    public void It_reads_and_writes_but_does_not_seek()
    {
        _client.Connect(ServerHost, 80, 5000);
        using var stream = _listener.Accept(5000).GetStream();

        Assert.Multiple(() =>
        {
            Assert.That(stream.CanRead, Is.True);
            Assert.That(stream.CanWrite, Is.True);
            Assert.That(stream.CanSeek, Is.False);
            Assert.Throws<NotSupportedException>(() => _ = stream.Length);
        });
    }
}
