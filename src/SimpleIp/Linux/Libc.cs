using System.Runtime.InteropServices;

namespace SimpleIp;

/// <summary>Hand-written bindings to the handful of libc calls a TUN device needs.</summary>
internal static unsafe class Libc
{
    private const string Lib = "libc";

    public const int O_RDWR = 0x0002;
    public const int O_CLOEXEC = 0x80000;
    public const short POLLIN = 0x0001;
    public const int EINTR = 4;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [DllImport(Lib, SetLastError = true)]
    public static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    // ioctl is variadic in C; passing the one pointer argument as a fixed parameter is how it's
    // called from managed code in practice on x86-64 and arm64 Linux.
    [DllImport(Lib, SetLastError = true)]
    public static extern int ioctl(int fd, nuint request, byte* argument);

    [DllImport(Lib, SetLastError = true)]
    public static extern int poll(PollFd* fds, nuint count, int timeoutMs);

    [DllImport(Lib, SetLastError = true)]
    public static extern nint read(int fd, byte* buffer, nuint count);

    [DllImport(Lib, SetLastError = true)]
    public static extern nint write(int fd, byte* buffer, nuint count);

    [DllImport(Lib, SetLastError = true)]
    public static extern int close(int fd);
}
