using System.Diagnostics;
using System.Text;
using SimpleNetSockets;

namespace SimpleUdp.Tests;

// Our UDP on our IP on tun0, talking to the real Linux nc. The kernel is 10.0.0.1, we are 10.0.0.2.
// Skipped (Ignored) wherever tun0 can't be opened, including Windows. Set up with scripts/tun-up.sh.
[Category("Tun")]
[NonParallelizable]
public class UdpLayerTunTests
{
    private static readonly IPv4Address Us = IPv4Address.Parse("10.0.0.2");

    private IpStack _ip = null!;
    private UdpLayer _udp = null!;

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
        _udp = new UdpLayer(_ip);
    }

    [TearDown]
    public void TearDown() => _ip?.Dispose();

    // Runs a shell command and returns its exit code and output.
    private static (int ExitCode, string Output) Shell(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("bash", ["-c", command])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [Test]
    public void Linux_nc_sends_a_datagram_to_our_socket()
    {
        using var port = _udp.Bind(7000);
        port.ReceiveTimeoutMs = 3000;

        Shell("echo hi | nc -u -w1 10.0.0.2 7000");
        byte[] payload = port.Receive(out var from);

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.ASCII.GetString(payload), Is.EqualTo("hi\n"));
            Assert.That(from.Address, Is.EqualTo(IPv4Address.Parse("10.0.0.1")));
        });
    }

    // Linux counts every valid ICMP "destination unreachable" it receives in /proc/net/snmp.
    private static long LinuxDestUnreachableCount()
    {
        var icmpLines = File.ReadAllLines("/proc/net/snmp").Where(l => l.StartsWith("Icmp:")).ToArray();
        int column = Array.IndexOf(icmpLines[0].Split(' '), "InDestUnreachs");
        return long.Parse(icmpLines[1].Split(' ')[column]);
    }

    [Test]
    public void Linux_accepts_our_ICMP_port_unreachable_for_a_closed_port()
    {
        long before = LinuxDestUnreachableCount();

        Shell("echo hi | nc -u -w1 10.0.0.2 7999"); // nothing is bound to 7999

        Assert.That(LinuxDestUnreachableCount(), Is.GreaterThan(before),
            "the kernel received our ICMP message and found it valid");
    }

    [Test]
    public void Our_echo_server_answers_Linux_nc()
    {
        using var port = _udp.Bind(7);
        port.ReceiveTimeoutMs = 3000;
        var server = Task.Run(() =>
        {
            byte[] request = port.Receive(out var from);
            port.SendTo(request, from);
        });

        var (_, output) = Shell("echo ping | nc -u -w1 10.0.0.2 7");

        Assert.Multiple(() =>
        {
            Assert.That(server.Wait(3000), Is.True);
            Assert.That(output, Is.EqualTo("ping\n"), "nc printed the echo it got back from our stack");
        });
    }
}
