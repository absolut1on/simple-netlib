using System.Security.Cryptography;
using SimpleNetSockets;

namespace SimpleTcp;

/// <summary>
/// One TCP host on one link. A background thread receives segments and runs timers; API calls
/// share the same lock (<see cref="Gate"/>), so all connection state is only touched under it.
/// </summary>
public sealed class TcpStack : IDisposable
{
    internal const int TickMs = 5; // how often timers are checked, so also the timer granularity
    private const ushort FirstEphemeralPort = 49152;

    internal readonly object Gate = new();
    private readonly ILink _link;
    private readonly Dictionary<ushort, TcpServer> _listeners = new();
    private readonly Dictionary<ConnectionKey, TcpConnection> _connections = new();
    private readonly Thread _loop;
    private volatile bool _disposed;
    // Start somewhere random (RFC 6056), so a new stack doesn't reuse the last one's 4-tuples,
    // which a peer may still hold in TIME-WAIT.
    private ushort _nextEphemeralPort = (ushort)Random.Shared.Next(FirstEphemeralPort, ushort.MaxValue + 1);

    internal TcpSettings Settings { get; }

    /// <summary>Our address on the link. Peers reach us at this host plus a TCP port.</summary>
    public IpEndpoint LocalHost => _link.LocalEndpoint;

    public TcpStack(ILink link, TcpSettings? settings = null)
    {
        _link = link;
        Settings = settings ?? new TcpSettings();
        _loop = new Thread(Run) { IsBackground = true, Name = $"tcp {link.LocalEndpoint}" };
        _loop.Start();
    }

    public TcpServer Listen(ushort port)
    {
        lock (Gate)
        {
            if (_listeners.ContainsKey(port)) throw new NetException((int)NetError.AddressInUse);
            var server = new TcpServer(this, port);
            _listeners[port] = server;
            return server;
        }
    }

    /// <summary>Opens a connection and waits for the handshake. Throws ConnectionRefused or TimedOut.</summary>
    public TcpConnection Connect(IpEndpoint remoteHost, ushort remotePort, int timeoutMs)
    {
        lock (Gate)
        {
            var key = new ConnectionKey(PickEphemeralPort(), remoteHost, remotePort);
            var connection = new TcpConnection(this, key, listener: null);
            _connections[key] = connection;
            connection.OpenActive();

            try
            {
                WaitUntil(() => connection.State == TcpState.Established || connection.Error is not null, timeoutMs);
            }
            catch (NetException ex) when (ex.Error == NetError.TimedOut)
            {
                connection.Fail(NetError.TimedOut);
            }

            if (connection.Error is { } error) throw new NetException((int)error);
            return connection;
        }
    }

    // ---- Internals: everything below runs with Gate held. ----

    internal readonly record struct ConnectionKey(ushort LocalPort, IpEndpoint RemoteHost, ushort RemotePort);

    internal static SeqNum NewInitialSequence() =>
        new(BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));

    internal void Send(TcpSegment segment, IpEndpoint to) =>
        _link.Send(segment.ToBytes(LocalHost.Address, to.Address), to);

    internal void Forget(TcpConnection connection) => _connections.Remove(connection.Key);

    internal void StopListening(TcpServer server) => _listeners.Remove(server.Port);

    /// <summary>Blocks (releasing Gate while waiting) until <paramref name="done"/> is true. -1 waits forever.</summary>
    internal void WaitUntil(Func<bool> done, int timeoutMs)
    {
        long deadline = timeoutMs < 0 ? long.MaxValue : Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            long left = deadline - Environment.TickCount64;
            if (left <= 0) throw new NetException((int)NetError.TimedOut);
            Monitor.Wait(Gate, (int)Math.Min(left, int.MaxValue));
        }
    }

    internal void WakeWaiters() => Monitor.PulseAll(Gate);

    private ushort PickEphemeralPort()
    {
        for (int tries = 0; tries <= ushort.MaxValue - FirstEphemeralPort; tries++)
        {
            ushort port = _nextEphemeralPort;
            _nextEphemeralPort = port == ushort.MaxValue ? FirstEphemeralPort : (ushort)(port + 1);
            if (!_listeners.ContainsKey(port) && !_connections.Keys.Any(k => k.LocalPort == port))
                return port;
        }
        throw new NetException((int)NetError.AddressInUse);
    }

    private void Run()
    {
        while (!_disposed)
        {
            bool received = _link.TryReceive(TickMs, out var packet, out var from);
            lock (Gate)
            {
                if (received) OnPacket(packet, from);
                long now = Environment.TickCount64;
                foreach (var connection in _connections.Values.ToList())
                    connection.OnTick(now);
            }
        }
    }

    private void OnPacket(byte[] packet, IpEndpoint from)
    {
        // A bad checksum is dropped silently, like a lost packet; the sender will retransmit.
        if (!TcpSegment.TryParse(packet, from.Address, LocalHost.Address, out var segment)) return;

        var key = new ConnectionKey(segment.DestinationPort, from, segment.SourcePort);
        if (_connections.TryGetValue(key, out var connection))
            connection.OnSegment(segment);
        else if (_listeners.TryGetValue(segment.DestinationPort, out var listener))
            OnListenSegment(listener, segment, key);
        else
            OnClosedSegment(segment, key);
    }

    // RFC 9293 3.10.7.2: a segment for a listening port.
    private void OnListenSegment(TcpServer listener, TcpSegment segment, ConnectionKey key)
    {
        if (segment.Flags.HasFlag(TcpFlags.Rst)) return;
        if (segment.Flags.HasFlag(TcpFlags.Ack))
        {
            SendReset(key, segment.Acknowledgment, default, TcpFlags.Rst);
            return;
        }
        if (!segment.Flags.HasFlag(TcpFlags.Syn)) return;

        // shortcut: no backlog limit, so a SYN flood creates unbounded half-open connections.
        var connection = new TcpConnection(this, key, listener);
        _connections[key] = connection;
        connection.OpenPassive(segment);
    }

    // RFC 9293 3.10.7.1: nothing here. Answer with RST so the sender stops trying, unless it is itself a RST.
    private void OnClosedSegment(TcpSegment segment, ConnectionKey key)
    {
        if (segment.Flags.HasFlag(TcpFlags.Rst)) return;
        if (segment.Flags.HasFlag(TcpFlags.Ack))
            SendReset(key, segment.Acknowledgment, default, TcpFlags.Rst);
        else
            SendReset(key, default, segment.Sequence + segment.SequenceLength, TcpFlags.Rst | TcpFlags.Ack);
    }

    internal void SendReset(ConnectionKey key, SeqNum sequence, SeqNum acknowledgment, TcpFlags flags) =>
        Send(new TcpSegment(key.LocalPort, key.RemotePort, sequence, acknowledgment, flags, 0, null, []), key.RemoteHost);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loop.Join();
        _link.Dispose();
    }
}
