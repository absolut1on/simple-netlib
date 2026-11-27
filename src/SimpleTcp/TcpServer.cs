using System.Collections.Concurrent;
using SimpleNetSockets;

namespace SimpleTcp;

/// <summary>A listening port. Connections that finish the handshake wait here until <see cref="Accept"/>.</summary>
public sealed class TcpServer : IDisposable
{
    private readonly TcpStack _stack;
    // Filled by the loop thread; Accept takes from any thread. Closed (CompleteAdding) only by the loop.
    private readonly BlockingCollection<TcpConnection> _ready = new();

    public ushort Port { get; }

    internal TcpServer(TcpStack stack, ushort port)
    {
        _stack = stack;
        Port = port;
    }

    /// <summary>
    /// Waits for the next established connection. -1 waits forever. Throws TimedOut, or
    /// ObjectDisposedException once the listener or its stack is closed.
    /// </summary>
    public TcpConnection Accept(int timeoutMs)
    {
        if (_ready.TryTake(out var connection, timeoutMs)) return connection;
        ObjectDisposedException.ThrowIf(_ready.IsAddingCompleted, this);
        throw new NetException((int)NetError.TimedOut);
    }

    // Loop thread: a passive open reached Established.
    internal void Enqueue(TcpConnection connection)
    {
        // shortcut: connections still mid-handshake when the listener closes are left to time out.
        if (!_ready.IsAddingCompleted) _ready.Add(connection);
    }

    // Loop thread.
    internal void Close()
    {
        if (_ready.IsAddingCompleted) return;
        _ready.CompleteAdding(); // releases any Accept that's waiting
        _stack.StopListening(this);
    }

    public void Dispose()
    {
        try
        {
            _stack.Invoke(Close);
        }
        catch (ObjectDisposedException)
        {
            // The stack is gone, and it closed every listener on its way out.
        }
    }
}
