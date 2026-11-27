using System.Diagnostics;
using SimpleNetSockets;

namespace SimpleIp.Tests;

public class TunDevicePlatformTests
{
    [Test]
    public void Opening_on_a_non_Linux_system_is_not_supported()
    {
        Assume.That(OperatingSystem.IsLinux(), Is.False, "only meaningful off Linux");
        Assert.Throws<PlatformNotSupportedException>(() => TunDevice.Open("tun0"));
    }

    [Test]
    public void A_name_longer_than_15_characters_is_rejected()
    {
        Assume.That(OperatingSystem.IsLinux(), Is.True);
        Assert.Throws<ArgumentException>(() => TunDevice.Open("a-very-long-device-name"));
    }

    [Test]
    public void Creating_a_device_without_permission_fails_with_errno()
    {
        // A normal user may attach to a tun device it owns, but not create a new one.
        Assume.That(OperatingSystem.IsLinux(), Is.True);
        Assume.That(Environment.UserName, Is.Not.EqualTo("root"));

        var ex = Assert.Throws<TunException>(() => TunDevice.Open("nosuchtun9"));
        Assert.That(ex!.Errno, Is.Not.Zero);
    }
}

// The real tun0 from scripts/tun-up.sh: the kernel is 10.0.0.1, we are 10.0.0.2.
// Skipped (Ignored) wherever tun0 can't be opened, including Windows.
[Category("Tun")]
[NonParallelizable]
public class TunDeviceTests
{
    private static readonly IPv4Address Us = IPv4Address.Parse("10.0.0.2");

    internal static TunDevice OpenTunOrIgnore()
    {
        if (!OperatingSystem.IsLinux()) Assert.Ignore("TUN devices are Linux-only.");
        try
        {
            return TunDevice.Open("tun0");
        }
        catch (TunException ex)
        {
            Assert.Ignore($"tun0 is not available ({ex.Message}). Run: sudo bash scripts/tun-up.sh");
            throw; // unreachable
        }
    }

    // Runs the real Linux ping in the background; returns its exit code (0 = got replies).
    internal static Task<int> Ping(string address, int count) => Task.Run(() =>
    {
        using var ping = Process.Start(new ProcessStartInfo("ping", $"-c {count} -W 2 {address}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        ping.WaitForExit();
        return ping.ExitCode;
    });

    [Test]
    public void Opens_tun0()
    {
        using var device = OpenTunOrIgnore();
        Assert.That(device.Name, Is.EqualTo("tun0"));
    }

    [Test]
    public void Read_returns_false_when_nothing_arrives()
    {
        using var device = OpenTunOrIgnore();
        Assert.That(device.TryRead(200, out _), Is.False);
    }

    [Test]
    public void A_real_ping_arrives_as_an_IPv4_echo_request_for_us()
    {
        using var device = OpenTunOrIgnore();
        var ping = Ping("10.0.0.2", 1); // nobody answers yet, so this ping itself fails

        Assert.That(device.TryRead(3000, out var packet), Is.True, "the kernel routed the ping into tun0");
        Assert.That(IPv4Header.TryParse(packet, out var header), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(header.Destination, Is.EqualTo(Us));
            Assert.That(header.Protocol, Is.EqualTo(IpProtocol.Icmp));
            Assert.That(packet[header.HeaderLength], Is.EqualTo(8), "ICMP type 8: echo request");
        });
        ping.Wait();
    }

    [Test]
    public void Our_stack_answers_a_real_ping()
    {
        using var stack = new IpStack(OpenTunOrIgnore(), Us);

        int exitCode = Ping("10.0.0.2", 3).Result;

        Assert.That(exitCode, Is.Zero, "ping got its replies from our IPv4 + ICMP");
    }
}
