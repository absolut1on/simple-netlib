using System.Collections.Concurrent;
using System.Security.Cryptography;
using SimpleNetSockets;

namespace SimpleTcp;

/// <summary>
/// One TCP host on one link, run as an event loop. A single loop thread owns every connection and
/// listener, and nothing else ever touches them. Incoming packets (from a small reader thread) and
/// API calls (from any thread) are posted to the loop as work items. Timers wait in a queue, and the
/// loop sleeps until either work arrives or the next timer is due.
/// </summary>
public sealed class TcpStack : IDisposable
{
    internal const int TickMs = 5;         // timer granularity assumed by the RTO formula (RFC 6298's G)
    private const int ReaderPollMs = 100;  // how often the reader thread looks up to check for shutdown
    private const ushort FirstEphemeralPort = 49152;

    private readonly ILink _link;
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _loop;
    private readonly Thread _reader;
    private volatile bool _disposed;

    // ---- Owned by the loop thread ----
    private readonly Dictionary<ushort, TcpServer> _listeners = new();
    private readonly Dictionary<ConnectionKey, TcpConnection> _connections = new();
    // Each connection's next deadline (retransmit, probe, TIME-WAIT). Stale entries are skipped when popped.
    private readonly PriorityQueue<TcpConnection, long> _timers = new();
    // Start somewhere random (RFC 6056), so a new stack doesn't reuse the last one's 4-tuples,
    // which a peer may still hold in TIME-WAIT.
    private ushort _nextEphemeralPort = (ushort)Random.Shared.Next(FirstEphemeralPort, ushort.MaxValue + 1);

    internal TcpSettings Settings { get; }

    /// <summary>True once the stack is shutting down: every waiting call is being released.</summary>
    internal bool IsShutDown { get; private set; }

    /// <summary>Our address on the link. Peers reach us at this host plus a TCP port.</summary>
    public IpEndpoint LocalHost => _link.LocalEndpoint;

    public TcpStack(ILink link, TcpSettings? settings = null)
    {
        _link = link;
        Settings = settings ?? new TcpSettings();
        _loop = new Thread(RunLoop) { IsBackground = true, Name = $"tcp loop {link.LocalEndpoint}" };
        _reader = new Thread(RunReader) { IsBackground = true, Name = $"tcp reader {link.LocalEndpoint}" };
        _loop.Start();
        _reader.Start();
    }

    public TcpServer Listen(ushort port) => Invoke(() =>
    {
        ObjectDisposedException.ThrowIf(IsShutDown, this);
        if (_listeners.ContainsKey(port)) throw new NetException((int)NetError.AddressInUse);
        var server = new TcpServer(this, port);
        _listeners[port] = server;
        return server;
    });

    /// <summary>Opens a connection and waits for the handshake. Throws ConnectionRefused or TimedOut.</summary>
    public TcpConnection Connect(IpEndpoint remoteHost, ushort remotePort, int timeoutMs)
    {
        var connection = Invoke(() =>
        {
            ObjectDisposedException.ThrowIf(IsShutDown, this);
            var key = new ConnectionKey(PickEphemeralPort(), remoteHost, remotePort);
            var opening = new TcpConnection(this, key, listener: null);
            _connections[key] = opening;
            opening.OpenActive();
            return opening;
        });

        // Out of time: give up, but on the loop, so a handshake finishing at this very moment still counts.
        if (!Completes(connection.Established, timeoutMs))
            Post(() => { if (connection.State == TcpState.SynSent) connection.Fail(NetError.TimedOut); });
        connection.Established.GetAwaiter().GetResult();
        return connection;
    }

    // ---- Talking to the loop (any thread) ----

    internal void Post(Action work)
    {
        try
        {
            _work.Add(work);
        }
        catch (InvalidOperationException) // the queue was closed by Dispose
        {
            throw new ObjectDisposedException(nameof(TcpStack));
        }
    }

    /// <summary>Runs <paramref name="work"/> on the loop and waits for its result (or exception).</summary>
    internal T Invoke<T>(Func<T> work)
    {
        if (Thread.CurrentThread == _loop) return work();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task.GetAwaiter().GetResult();
    }

    internal void Invoke(Action work) => Invoke(() => { work(); return true; });

    /// <summary>Waits up to <paramref name="timeoutMs"/> (-1 = forever) for the task. True if it finished, even with an error.</summary>
    internal static bool Completes(Task task, int timeoutMs)
    {
        try
        {
            return task.Wait(timeoutMs);
        }
        catch (AggregateException)
        {
            return true;
        }
    }

    // ---- Internals: everything below runs on the loop thread. ----

    internal readonly record struct ConnectionKey(ushort LocalPort, IpEndpoint RemoteHost, ushort RemotePort);

    internal static SeqNum NewInitialSequence() =>
        new(BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));

    internal void Send(TcpSegment segment, IpEndpoint to) =>
        _link.Send(segment.ToBytes(LocalHost.Address, to.Address), to);

    internal void Forget(TcpConnection connection) => _connections.Remove(connection.Key);

    internal void StopListening(TcpServer server) => _listeners.Remove(server.Port);

    /// <summary>Puts the connection's next deadline in the timer queue, if it's earlier than what's there.</summary>
    internal void ScheduleTimer(TcpConnection connection)
    {
        long due = connection.NextDeadline;
        if (due >= connection.ScheduledAt) return; // an earlier wake-up is already queued; it will reschedule
        connection.ScheduledAt = due;
        _timers.Enqueue(connection, due);
    }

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

    private void RunLoop()
    {
        while (true)
        {
            if (_work.TryTake(out var work, MillisecondsUntilNextTimer()))
                work();
            else if (_work.IsCompleted)
                return;
            RunDueTimers();
        }
    }

    private int MillisecondsUntilNextTimer()
    {
        if (!_timers.TryPeek(out _, out long due)) return Timeout.Infinite;
        return (int)Math.Clamp(due - Environment.TickCount64, 0, int.MaxValue);
    }

    private void RunDueTimers()
    {
        long now = Environment.TickCount64;
        while (_timers.TryPeek(out var connection, out long due) && due <= now)
        {
            _timers.Dequeue();
            if (due != connection.ScheduledAt) continue; // superseded by an earlier wake-up
            connection.ScheduledAt = long.MaxValue;
            // A connection that has been forgotten (closed) gets no more ticks.
            if (IsShutDown || !_connections.TryGetValue(connection.Key, out var live) || live != connection) continue;
            connection.OnTick(now);
            ScheduleTimer(connection); // its deadlines may have moved
        }
    }

    // The only other thread: pulls packets off the link and hands them to the loop.
    private void RunReader()
    {
        while (!_disposed)
        {
            if (!_link.TryReceive(ReaderPollMs, out var packet, out var from)) continue;
            try
            {
                Post(() => OnPacket(packet, from));
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private void OnPacket(byte[] packet, IpEndpoint from)
    {
        if (IsShutDown) return;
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

    // The last thing the loop does: release everyone still waiting on this stack.
    private void Shutdown()
    {
        IsShutDown = true;
        foreach (var listener in _listeners.Values.ToList()) listener.Close();
        foreach (var connection in _connections.Values.ToList()) connection.OnStackShutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            Post(Shutdown);
        }
        catch (ObjectDisposedException)
        {
        }
        _work.CompleteAdding(); // the loop finishes what's queued, then exits
        _reader.Join();
        if (Thread.CurrentThread != _loop) _loop.Join();
        _link.Dispose();
    }
}
