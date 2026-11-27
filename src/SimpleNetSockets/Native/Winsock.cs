using System.Runtime.InteropServices;

namespace SimpleNetSockets.Native;

/// <summary>Hand-written bindings to ws2_32.dll: the only thing below us is Windows itself.</summary>
internal static unsafe class Winsock
{
    private const string Dll = "ws2_32.dll";

    public const int AF_INET = 2;
    public const int SOCK_DGRAM = 2;
    public const int SOCK_RAW = 3;
    public const int IPPROTO_UDP = 17;
    public const int SOL_SOCKET = 0xFFFF;
    public const int SO_RCVTIMEO = 0x1006;
    public const uint SIO_RCVALL = 0x98000001; // _WSAIOW(IOC_VENDOR, 1)
    public const nint INVALID_SOCKET = -1;
    public const int SOCKET_ERROR = -1;

    /// <summary>struct sockaddr_in. Port and address are stored in network (big-endian) byte order.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SockAddrIn
    {
        public short Family;
        public ushort Port;
        public uint Address;
        public ulong Zero;

        public static SockAddrIn From(IpEndpoint endpoint) => new()
        {
            Family = AF_INET,
            Port = ToNetworkOrder(endpoint.Port),
            Address = ToNetworkOrder(endpoint.Address.Value),
        };

        public readonly IpEndpoint ToEndpoint() =>
            new(new IPv4Address(ToNetworkOrder(Address)), ToNetworkOrder(Port));
    }

    // Swapping is its own inverse, so the same function converts both ways (htons/ntohs, htonl/ntohl).
    public static ushort ToNetworkOrder(ushort value) =>
        BitConverter.IsLittleEndian ? (ushort)(value >> 8 | value << 8) : value;

    public static uint ToNetworkOrder(uint value) =>
        BitConverter.IsLittleEndian
            ? value >> 24 | (value >> 8) & 0xFF00 | (value << 8) & 0xFF0000 | value << 24
            : value;

    public static NetException LastError() => new(Marshal.GetLastPInvokeError());

    public static void Startup()
    {
        byte* wsaData = stackalloc byte[512]; // WSADATA is ~400 bytes; we never read it
        int result = WSAStartup(0x0202, wsaData); // version 2.2
        if (result != 0) throw new NetException(result);
    }

    [DllImport(Dll)]
    private static extern int WSAStartup(ushort version, byte* wsaData);

    [DllImport(Dll, SetLastError = true)]
    public static extern nint socket(int family, int type, int protocol);

    [DllImport(Dll, SetLastError = true)]
    public static extern int bind(nint socket, SockAddrIn* address, int addressLength);

    [DllImport(Dll, SetLastError = true)]
    public static extern int getsockname(nint socket, SockAddrIn* address, int* addressLength);

    [DllImport(Dll, SetLastError = true)]
    public static extern int sendto(nint socket, byte* buffer, int length, int flags, SockAddrIn* to, int toLength);

    [DllImport(Dll, SetLastError = true)]
    public static extern int recvfrom(nint socket, byte* buffer, int length, int flags, SockAddrIn* from, int* fromLength);

    [DllImport(Dll, SetLastError = true)]
    public static extern int setsockopt(nint socket, int level, int option, byte* value, int valueLength);

    [DllImport(Dll, SetLastError = true)]
    public static extern int WSAIoctl(nint socket, uint code, byte* inBuffer, int inLength,
        byte* outBuffer, int outLength, int* bytesReturned, nint overlapped, nint completionRoutine);

    [DllImport(Dll, SetLastError = true)]
    public static extern int closesocket(nint socket);
}
