using System.Runtime.InteropServices;
using System.Text;

namespace SimpleIp;

/// <summary>A failed Linux system call, with its errno.</summary>
public sealed class TunException(string operation, int errno)
    : Exception($"{operation} failed: {Marshal.GetPInvokeErrorMessage(errno)} (errno {errno})")
{
    public int Errno { get; } = errno;
}

/// <summary>
/// A Linux TUN device: a virtual network interface whose other end is this process. Each read is
/// one IPv4 packet the kernel routed to it; each write is one packet handed back to the kernel.
/// See the kernel's Documentation/networking/tuntap.rst. Reading is meant for one thread at a time.
/// </summary>
public sealed unsafe class TunDevice : IPacketDevice
{
    // From <linux/if_tun.h>. TUNSETIFF is _IOW('T', 202, int).
    private const nuint TUNSETIFF = 0x400454CA;
    private const short IFF_TUN = 0x0001;   // IP packets, not Ethernet frames (that would be IFF_TAP)
    private const short IFF_NO_PI = 0x1000; // no 4-byte "packet information" prefix on each packet

    private const int IfreqSize = 40;       // struct ifreq on 64-bit Linux
    private const int IfNameSize = 16;      // IFNAMSIZ, including the terminating zero

    private readonly byte[] _readBuffer = new byte[65535];
    private int _fd;

    public string Name { get; }

    private TunDevice(int fd, string name)
    {
        _fd = fd;
        Name = name;
    }

    /// <summary>
    /// Attaches to the TUN device called <paramref name="name"/>. Use a persistent device owned by
    /// this user (see scripts/tun-up.sh); creating a new one needs root.
    /// </summary>
    public static TunDevice Open(string name)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("TUN devices are Linux-only.");
        if (Encoding.ASCII.GetByteCount(name) >= IfNameSize)
            throw new ArgumentException($"Interface names are at most {IfNameSize - 1} characters.", nameof(name));

        int fd = Libc.open("/dev/net/tun", Libc.O_RDWR | Libc.O_CLOEXEC);
        if (fd < 0) throw LastError("open /dev/net/tun");

        // struct ifreq: the interface name, then (in a union) the flags as a short right after it.
        byte* ifreq = stackalloc byte[IfreqSize];
        new Span<byte>(ifreq, IfreqSize).Clear();
        Encoding.ASCII.GetBytes(name, new Span<byte>(ifreq, IfNameSize));
        *(short*)(ifreq + IfNameSize) = IFF_TUN | IFF_NO_PI;

        if (Libc.ioctl(fd, TUNSETIFF, ifreq) < 0)
        {
            var error = LastError($"ioctl TUNSETIFF {name}");
            Libc.close(fd);
            throw error;
        }
        return new TunDevice(fd, name);
    }

    public bool TryRead(int timeoutMs, out byte[] packet)
    {
        packet = [];
        var poll = new Libc.PollFd { Fd = Fd, Events = Libc.POLLIN };
        int ready = Libc.poll(&poll, 1, timeoutMs);
        if (ready < 0)
        {
            if (Marshal.GetLastPInvokeError() == Libc.EINTR) return false; // interrupted: just a short wait
            throw LastError("poll");
        }
        if (ready == 0) return false;

        nint length;
        fixed (byte* buffer = _readBuffer)
            length = Libc.read(Fd, buffer, (nuint)_readBuffer.Length);
        if (length < 0) throw LastError("read");

        packet = _readBuffer[..(int)length];
        return true;
    }

    public void Write(ReadOnlySpan<byte> packet)
    {
        nint written;
        fixed (byte* bytes = packet)
            written = Libc.write(Fd, bytes, (nuint)packet.Length);
        if (written < 0) throw LastError("write");
    }

    public void Dispose()
    {
        if (_fd < 0) return;
        Libc.close(_fd);
        _fd = -1;
    }

    private int Fd => _fd >= 0 ? _fd : throw new ObjectDisposedException(nameof(TunDevice));

    private static TunException LastError(string operation) => new(operation, Marshal.GetLastPInvokeError());
}
