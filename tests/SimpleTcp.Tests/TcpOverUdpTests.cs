using System.Security.Cryptography;
using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// The whole stack for real: our TCP -> our UDP -> raw Windows sockets, over loopback.
// Needs Administrator; otherwise reported as Ignored.
[Category("Admin")]
public class TcpOverUdpTests
{
    private static readonly TcpSettings Settings = new(InitialRtoMs: 200, MinRtoMs: 50, TimeWaitMs: 100);

    private TcpStack _client = null!, _server = null!;
    private TcpServer _listener = null!;

    [SetUp]
    public void SetUp()
    {
        try
        {
            _server = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, 0)), Settings);
            _client = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, 0)), Settings);
        }
        catch (NetException ex) when (ex.Error == NetError.AccessDenied)
        {
            _server?.Dispose();
            Assert.Ignore("Raw sockets need an elevated (Administrator) test run.");
        }
        _listener = _server.Listen(80);
    }

    [TearDown]
    public void TearDown()
    {
        _listener?.Dispose();
        _client?.Dispose();
        _server?.Dispose();
    }

    [Test]
    public void A_megabyte_crosses_real_sockets_intact_and_both_sides_close_cleanly()
    {
        var client = _client.Connect(_server.LocalHost, 80, 5000);
        var server = _listener.Accept(5000);
        var data = new byte[1024 * 1024];
        new Random(9).NextBytes(data);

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
            Assert.That(sending.Wait(30_000), Is.True);
            Assert.That(SHA256.HashData(received), Is.EqualTo(SHA256.HashData(data)));
            Assert.That(end, Is.Zero);
            Assert.That(TestWait.ForState(server, TcpState.Closed), Is.True);
            Assert.That(TestWait.ForState(client, TcpState.Closed), Is.True);
        });
    }

    [Test]
    public void Lines_echo_through_TcpStream()
    {
        using var clientStream = _client.Connect(_server.LocalHost, 80, 5000).GetStream();
        using var serverStream = _listener.Accept(5000).GetStream();
        using var clientWriter = new StreamWriter(clientStream) { AutoFlush = true };
        using var clientReader = new StreamReader(clientStream);
        using var serverWriter = new StreamWriter(serverStream) { AutoFlush = true };
        using var serverReader = new StreamReader(serverStream);

        clientWriter.WriteLine("hello from our own TCP");
        serverWriter.WriteLine(serverReader.ReadLine());

        Assert.That(clientReader.ReadLine(), Is.EqualTo("hello from our own TCP"));
    }
}
