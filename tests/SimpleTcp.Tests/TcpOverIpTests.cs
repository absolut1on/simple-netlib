using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SimpleNetSockets;

namespace SimpleTcp.Tests;

// The whole chain without Linux: our TCP -> IpLink -> our IpStack -> an in-memory wire -> the same on the other side.
public class TcpOverIpTests
{
    private static readonly IPv4Address ClientAddress = IPv4Address.Parse("10.0.0.1");
    private static readonly IPv4Address ServerAddress = IPv4Address.Parse("10.0.0.2");
    private static readonly TcpSettings Settings = new(InitialRtoMs: 100, MinRtoMs: 50, TimeWaitMs: 100);

    [Test]
    public void Two_stacks_over_our_IP_exchange_data_and_close_cleanly()
    {
        var (clientWire, serverWire) = PacketWire.Create();
        using var clientIp = new IpStack(clientWire, ClientAddress);
        using var serverIp = new IpStack(serverWire, ServerAddress);
        using var client = new TcpStack(new IpLink(clientIp, IpProtocol.Tcp), Settings);
        using var server = new TcpStack(new IpLink(serverIp, IpProtocol.Tcp), Settings);
        using var listener = server.Listen(80);

        var connection = client.Connect(server.LocalHost, 80, 5000);
        var accepted = listener.Accept(5000);
        var data = new byte[100_000];
        new Random(5).NextBytes(data);

        var sending = Task.Run(() =>
        {
            connection.Send(data);
            connection.Close();
        });
        var received = DataTransferTests.ReceiveExactly(accepted, data.Length);
        int end = accepted.Receive(new byte[1], 5000);
        accepted.Close();

        Assert.Multiple(() =>
        {
            Assert.That(sending.Wait(5000), Is.True);
            Assert.That(received, Is.EqualTo(data));
            Assert.That(end, Is.Zero);
            Assert.That(accepted.RemoteHost, Is.EqualTo(new IpEndpoint(ClientAddress, 0)));
            Assert.That(TestWait.ForState(accepted, TcpState.Closed), Is.True);
            Assert.That(TestWait.ForState(connection, TcpState.Closed), Is.True);
        });
    }
}

// Our TCP straight on our IP on tun0, talking to the real Linux TCP. The kernel is 10.0.0.1, we are 10.0.0.2.
// Skipped (Ignored) wherever tun0 can't be opened, including Windows. Set up with scripts/tun-up.sh.
[Category("Tun")]
[NonParallelizable]
public class TcpOverTunTests
{
    private static readonly IPv4Address Us = IPv4Address.Parse("10.0.0.2");
    private static readonly IpEndpoint Kernel = new(IPv4Address.Parse("10.0.0.1"), 0);

    private IpStack _ip = null!;
    private TcpStack _tcp = null!;

    [SetUp]
    public void SetUp()
    {
        if (!OperatingSystem.IsLinux()) Assert.Ignore("TUN devices are Linux-only.");
        TunDevice device;
        try
        {
            device = TunDevice.Open("tun0");
        }
        catch (TunException ex)
        {
            Assert.Ignore($"tun0 is not available ({ex.Message}). Run: sudo bash scripts/tun-up.sh");
            throw; // unreachable
        }
        _ip = new IpStack(device, Us);
        _tcp = new TcpStack(new IpLink(_ip, IpProtocol.Tcp), new TcpSettings(TimeWaitMs: 100));
    }

    [TearDown]
    public void TearDown()
    {
        _tcp?.Dispose();
        _ip?.Dispose();
    }

    private static Process StartShell(string command) => Process.Start(new ProcessStartInfo("bash", ["-c", command])
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    })!;

    private static string Shell(string command)
    {
        using var process = StartShell(command);
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    // Linux's nc -l may not be listening yet; retry while it refuses.
    private TcpConnection ConnectWhenListening(ushort port)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                return _tcp.Connect(Kernel, port, 5000);
            }
            catch (NetException ex) when (ex.Error == NetError.ConnectionRefused && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static byte[] ReadToEnd(TcpConnection connection)
    {
        using var stream = connection.GetStream();
        stream.ReadTimeout = 10_000;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    [Test]
    public void Linux_nc_connects_to_our_server()
    {
        using var listener = _tcp.Listen(80);
        var server = Task.Run(() =>
        {
            var connection = listener.Accept(5000);
            byte[] request = DataTransferTests.ReceiveExactly(connection, 5);
            connection.Send("world"u8);
            connection.Close();
            return request;
        });

        // -N: send FIN once stdin runs out, so nc finishes after printing our reply.
        string output = Shell("printf hello | nc -N -w5 10.0.0.2 80");

        Assert.Multiple(() =>
        {
            Assert.That(server.Wait(5000), Is.True);
            Assert.That(Encoding.ASCII.GetString(server.Result), Is.EqualTo("hello"));
            Assert.That(output, Is.EqualTo("world"));
        });
    }

    [Test]
    public void Our_client_connects_to_Linux_nc()
    {
        using var nc = StartShell("nc -N -l 10.0.0.1 9000 </dev/null");

        var connection = ConnectWhenListening(9000);
        connection.Send("from our tcp\n"u8);
        connection.Close();

        Assert.Multiple(() =>
        {
            Assert.That(nc.WaitForExit(5000), Is.True, "nc finished: our data and FIN arrived");
            Assert.That(nc.StandardOutput.ReadToEnd(), Is.EqualTo("from our tcp\n"));
        });
    }

    [Test]
    public void A_megabyte_from_Linux_arrives_intact()
    {
        string file = Path.GetTempFileName();
        try
        {
            var data = new byte[1_000_000];
            new Random(11).NextBytes(data);
            File.WriteAllBytes(file, data);
            using var listener = _tcp.Listen(80);
            var server = Task.Run(() => ReadToEnd(listener.Accept(5000)));

            Shell($"nc -N -w10 10.0.0.2 80 < {file}");

            Assert.That(server.Wait(15_000), Is.True);
            Assert.That(SHA256.HashData(server.Result), Is.EqualTo(SHA256.HashData(data)));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public void A_megabyte_to_Linux_arrives_intact()
    {
        string file = Path.GetTempFileName();
        try
        {
            using var nc = StartShell($"nc -N -l 10.0.0.1 9001 </dev/null > {file}");
            var data = new byte[1_000_000];
            new Random(12).NextBytes(data);

            var connection = ConnectWhenListening(9001);
            connection.Send(data);
            connection.Close();

            Assert.That(nc.WaitForExit(15_000), Is.True);
            Assert.That(SHA256.HashData(File.ReadAllBytes(file)), Is.EqualTo(SHA256.HashData(data)));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public void Curl_fetches_a_page_from_our_TCP()
    {
        using var listener = _tcp.Listen(80);
        var server = Task.Run(() =>
        {
            // Just enough HTTP/1.0 to answer: read up to the blank line, reply, close.
            var connection = listener.Accept(5000);
            var request = new StringBuilder();
            var buffer = new byte[1024];
            while (!request.ToString().Contains("\r\n\r\n"))
                request.Append(Encoding.ASCII.GetString(buffer, 0, connection.Receive(buffer, 5000)));
            connection.Send("HTTP/1.0 200 OK\r\nContent-Length: 18\r\nConnection: close\r\n\r\nhello from our TCP"u8);
            connection.Close();
            return request.ToString();
        });

        string body = Shell("curl -s --max-time 5 http://10.0.0.2/");

        Assert.Multiple(() =>
        {
            Assert.That(body, Is.EqualTo("hello from our TCP"));
            Assert.That(server.Wait(5000), Is.True);
            Assert.That(server.Result, Does.StartWith("GET / HTTP/1.1\r\n"));
        });
    }
}
