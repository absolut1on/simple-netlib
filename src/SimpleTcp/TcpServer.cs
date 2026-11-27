using SimpleNetSockets;

namespace SimpleTcp;

/// <summary>A listening port. Connections that finish the handshake wait here until <see cref="Accept"/>.</summary>
public sealed class TcpServer : IDisposable
{
    private readonly TcpStack _stack;
    private readonly Queue<TcpConnection> _ready = new();
    private bool _closed;

    public ushort Port { get; }

    internal TcpServer(TcpStack stack, ushort port)
    {
        _stack = stack;
        Port = port;
    }

    /// <summary>Waits for the next established connection. -1 waits forever. Throws TimedOut.</summary>
    public TcpConnection Accept(int timeoutMs)
    {
        lock (_stack.Gate)
        {
            _stack.WaitUntil(() => _ready.Count > 0 || _closed, timeoutMs);
            ObjectDisposedException.ThrowIf(_closed, this);
            return _ready.Dequeue();
        }
    }

    // Called with Gate held, when a passive open reaches Established.
    internal void Enqueue(TcpConnection connection)
    {
        // shortcut: connections still mid-handshake when the listener closes are left to time out.
        if (_closed) return;
        _ready.Enqueue(connection);
        _stack.WakeWaiters();
    }

    public void Dispose()
    {
        lock (_stack.Gate)
        {
            if (_closed) return;
            _closed = true;
            _stack.StopListening(this);
            _stack.WakeWaiters();
        }
    }
}
