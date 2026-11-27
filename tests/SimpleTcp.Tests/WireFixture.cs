using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

/// <summary>Our stack listening on port 80, plus a hand-driven peer that does the handshake with it.</summary>
public abstract class WireFixture
{
    protected static readonly IpEndpoint StackHost = new(IPv4Address.Parse("10.0.0.2"), 1);
    protected static readonly IpEndpoint PeerHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    protected const ushort PeerPort = 5000, ServerPort = 80;
    private const uint PeerIss = 1000;

    private TcpStack _stack = null!;
    private TcpServer _listener = null!;
    private SeqNum _stackIss;
    internal RawPeer Peer { get; private set; } = null!;

    protected abstract TcpSettings Settings { get; }

    [SetUp]
    public void SetUpStack()
    {
        var network = new InMemoryNetwork();
        _stack = new TcpStack(network.Attach(StackHost), Settings);
        _listener = _stack.Listen(ServerPort);
        Peer = new RawPeer(network.Attach(PeerHost));
    }

    [TearDown]
    public void TearDownStack()
    {
        _listener.Dispose();
        _stack.Dispose();
        Peer.Dispose();
    }

    /// <summary>The peer's next sequence number to send.</summary>
    protected static SeqNum PeerNext => new(PeerIss + 1);

    /// <summary>The first sequence number of the stack's data.</summary>
    protected SeqNum StackNext => _stackIss + 1;

    protected TcpConnection Handshake(ushort peerMss = 1400, ushort peerWindow = 65535, byte[]? dataOnFinalAck = null)
    {
        Peer.Send(new TcpSegment(PeerPort, ServerPort, new SeqNum(PeerIss), default, TcpFlags.Syn, peerWindow, peerMss, []), StackHost);
        _stackIss = Peer.Receive().Sequence;
        Peer.Send(new TcpSegment(PeerPort, ServerPort, PeerNext, StackNext, TcpFlags.Ack, peerWindow, null, dataOnFinalAck ?? []), StackHost);
        return _listener.Accept(2000);
    }

    protected void PeerSends(SeqNum sequence, byte[] payload, ushort window = 65535) =>
        Peer.Send(new TcpSegment(PeerPort, ServerPort, sequence, StackNext, TcpFlags.Ack, window, null, payload), StackHost);

    protected void PeerAcks(SeqNum acknowledgment, ushort window = 65535) =>
        Peer.Send(new TcpSegment(PeerPort, ServerPort, PeerNext, acknowledgment, TcpFlags.Ack, window, null, []), StackHost);
}

internal static class TestWait
{
    /// <summary>Polls until the connection reaches <paramref name="state"/>. False if it never does.</summary>
    public static bool ForState(TcpConnection connection, TcpState state, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (connection.State != state)
        {
            if (DateTime.UtcNow > deadline) return false;
            Thread.Sleep(5);
        }
        return true;
    }
}
