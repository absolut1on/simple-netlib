using SimpleNetSockets.Native;
using static SimpleNetSockets.Native.Winsock;

namespace SimpleNetSockets;

/// <summary>A Winsock socket: either a plain UDP socket or a raw IP socket.</summary>
public sealed unsafe class NetSocket : IDisposable
{
    public const int ProtocolUdp = IPPROTO_UDP;

    private nint _handle;
    private int _receiveTimeoutMs;

    static NetSocket() => Startup();

    private NetSocket(int type, int protocol)
    {
        _handle = socket(AF_INET, type, protocol);
        if (_handle == INVALID_SOCKET) throw LastError();
    }

    /// <summary>A UDP socket where Windows builds the UDP and IP headers.</summary>
    public static NetSocket Udp() => new(SOCK_DGRAM, IPPROTO_UDP);

    /// <summary>
    /// A raw socket: on send we supply everything after the IP header; on receive we get the IP header too.
    /// Needs Administrator, otherwise throws <see cref="NetError.AccessDenied"/>.
    /// </summary>
    public static NetSocket Raw(int protocol) => new(SOCK_RAW, protocol);

    public IpEndpoint LocalEndpoint
    {
        get
        {
            ThrowIfDisposed();
            SockAddrIn address;
            int length = sizeof(SockAddrIn);
            Check(getsockname(_handle, &address, &length));
            return address.ToEndpoint();
        }
    }

    /// <summary>How long <see cref="ReceiveFrom"/> waits before throwing <see cref="NetError.TimedOut"/>. 0 waits forever.</summary>
    public int ReceiveTimeoutMs
    {
        get => _receiveTimeoutMs;
        set
        {
            ThrowIfDisposed();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            int ms = value;
            Check(setsockopt(_handle, SOL_SOCKET, SO_RCVTIMEO, (byte*)&ms, sizeof(int)));
            _receiveTimeoutMs = value;
        }
    }

    public void Bind(IpEndpoint endpoint)
    {
        ThrowIfDisposed();
        var address = SockAddrIn.From(endpoint);
        Check(bind(_handle, &address, sizeof(SockAddrIn)));
    }

    public int SendTo(ReadOnlySpan<byte> data, IpEndpoint to)
    {
        ThrowIfDisposed();
        var address = SockAddrIn.From(to);
        fixed (byte* buffer = data)
            return Check(sendto(_handle, buffer, data.Length, 0, &address, sizeof(SockAddrIn)));
    }

    public int ReceiveFrom(Span<byte> buffer, out IpEndpoint from)
    {
        ThrowIfDisposed();
        SockAddrIn address;
        int length = sizeof(SockAddrIn);
        int received;
        fixed (byte* bytes = buffer)
            received = Check(recvfrom(_handle, bytes, buffer.Length, 0, &address, &length));
        from = address.ToEndpoint();
        return received;
    }

    /// <summary>Raw sockets only: receive every IP packet on the bound interface, not just ones addressed to us.</summary>
    public void SetReceiveAll(bool enabled)
    {
        ThrowIfDisposed();
        int value = enabled ? 1 : 0;
        int returned;
        Check(WSAIoctl(_handle, SIO_RCVALL, (byte*)&value, sizeof(int), null, 0, &returned, 0, 0));
    }

    public void Dispose()
    {
        Close();
        GC.SuppressFinalize(this);
    }

    ~NetSocket() => Close();

    private void Close()
    {
        if (_handle == INVALID_SOCKET) return;
        closesocket(_handle);
        _handle = INVALID_SOCKET;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_handle == INVALID_SOCKET, this);

    private static int Check(int result) => result == SOCKET_ERROR ? throw LastError() : result;
}
