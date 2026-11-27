using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

/// <summary>A test-controlled TCP peer: we hand-write every segment and check every reply byte-for-byte.</summary>
internal sealed class RawPeer(ILink link) : IDisposable
{
    public IpEndpoint Host => link.LocalEndpoint;

    public void Send(TcpSegment segment, IpEndpoint to) => link.Send(segment.ToBytes(Host.Address, to.Address), to);

    public TcpSegment Receive(int timeoutMs = 2000)
    {
        if (!link.TryReceive(timeoutMs, out var packet, out var from))
            Assert.Fail("Expected a segment but none arrived.");
        Assert.That(TcpSegment.TryParse(packet, from.Address, Host.Address, out var segment), Is.True, "Reply failed to parse.");
        return segment!;
    }

    public bool ReceivesNothing(int timeoutMs) => !link.TryReceive(timeoutMs, out _, out _);

    public void Dispose() => link.Dispose();
}

// Checks the exact segments our stack sends during the handshake (RFC 9293 section 3.10).
public class HandshakeWireTests
{
    private static readonly IpEndpoint StackHost = new(IPv4Address.Parse("10.0.0.2"), 1);
    private static readonly IpEndpoint PeerHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private const ushort PeerPort = 5000;

    private InMemoryNetwork _network = null!;
    private TcpStack _stack = null!;
    private RawPeer _peer = null!;

    [SetUp]
    public void SetUp()
    {
        _network = new InMemoryNetwork();
        _stack = new TcpStack(_network.Attach(StackHost), new TcpSettings(InitialRtoMs: 100, MaxRetries: 3, Mss: 1400));
        _peer = new RawPeer(_network.Attach(PeerHost));
    }

    [TearDown]
    public void TearDown()
    {
        _stack.Dispose();
        _peer.Dispose();
    }

    private static TcpSegment Segment(ushort to, uint seq, uint ack, TcpFlags flags, ushort? mss = null) =>
        new(PeerPort, to, new SeqNum(seq), new SeqNum(ack), flags, 65535, mss, []);

    [Test]
    public void SYN_to_a_closed_port_gets_RST_ACK_acknowledging_the_SYN()
    {
        _peer.Send(Segment(81, 100, 0, TcpFlags.Syn), StackHost);
        var reply = _peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(reply.Flags, Is.EqualTo(TcpFlags.Rst | TcpFlags.Ack));
            Assert.That(reply.Sequence, Is.EqualTo(new SeqNum(0)));
            Assert.That(reply.Acknowledgment, Is.EqualTo(new SeqNum(101)));
            Assert.That(reply.DestinationPort, Is.EqualTo(PeerPort));
        });
    }

    [Test]
    public void Stray_ACK_to_a_listening_port_gets_RST_with_its_ack_as_sequence()
    {
        using var listener = _stack.Listen(80);
        _peer.Send(Segment(80, 5, 777, TcpFlags.Ack), StackHost);
        var reply = _peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(reply.Flags, Is.EqualTo(TcpFlags.Rst));
            Assert.That(reply.Sequence, Is.EqualTo(new SeqNum(777)));
        });
    }

    [Test]
    public void RST_to_a_closed_port_gets_no_reply()
    {
        _peer.Send(Segment(81, 100, 0, TcpFlags.Rst), StackHost);
        Assert.That(_peer.ReceivesNothing(200), Is.True);
    }

    [Test]
    public void SYN_ACK_acknowledges_our_SYN_and_carries_MSS()
    {
        using var listener = _stack.Listen(80);
        _peer.Send(Segment(80, 1000, 0, TcpFlags.Syn, mss: 500), StackHost);
        var synAck = _peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(synAck.Flags, Is.EqualTo(TcpFlags.Syn | TcpFlags.Ack));
            Assert.That(synAck.Acknowledgment, Is.EqualTo(new SeqNum(1001)));
            Assert.That(synAck.Mss, Is.EqualTo(1400));
            Assert.That(synAck.SourcePort, Is.EqualTo(80));
        });
    }

    [Test]
    public void SYN_ACK_is_retransmitted_with_the_same_sequence_until_ACKed()
    {
        using var listener = _stack.Listen(80);
        _peer.Send(Segment(80, 1000, 0, TcpFlags.Syn), StackHost);

        var first = _peer.Receive();
        var again = _peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(again.Flags, Is.EqualTo(TcpFlags.Syn | TcpFlags.Ack));
            Assert.That(again.Sequence, Is.EqualTo(first.Sequence));
        });
    }

    [Test]
    public void Final_ACK_completes_the_connection_for_Accept()
    {
        using var listener = _stack.Listen(80);
        _peer.Send(Segment(80, 1000, 0, TcpFlags.Syn), StackHost);
        var synAck = _peer.Receive();
        _peer.Send(Segment(80, 1001, (synAck.Sequence + 1).Value, TcpFlags.Ack), StackHost);

        var accepted = listener.Accept(2000);

        Assert.Multiple(() =>
        {
            Assert.That(accepted.State, Is.EqualTo(TcpState.Established));
            Assert.That(accepted.RemotePort, Is.EqualTo(PeerPort));
            Assert.That(accepted.RemoteHost, Is.EqualTo(PeerHost));
        });
    }

    [Test]
    public void Wrong_final_ACK_gets_RST_and_does_not_connect()
    {
        using var listener = _stack.Listen(80);
        _peer.Send(Segment(80, 1000, 0, TcpFlags.Syn), StackHost);
        var synAck = _peer.Receive();
        _peer.Send(Segment(80, 1001, (synAck.Sequence + 50).Value, TcpFlags.Ack), StackHost);

        var reset = _peer.Receive();
        Assert.Multiple(() =>
        {
            Assert.That(reset.Flags, Is.EqualTo(TcpFlags.Rst));
            Assert.That(reset.Sequence, Is.EqualTo(synAck.Sequence + 50));
            Assert.Throws<NetException>(() => listener.Accept(100));
        });
    }

    [Test]
    public void Client_sends_SYN_with_MSS_retransmits_it_and_ACKs_the_SYN_ACK()
    {
        var connecting = Task.Run(() => _stack.Connect(PeerHost, PeerPort, 5000));

        var syn = _peer.Receive();
        var retransmitted = _peer.Receive();
        Assert.Multiple(() =>
        {
            Assert.That(syn.Flags, Is.EqualTo(TcpFlags.Syn));
            Assert.That(syn.Mss, Is.EqualTo(1400));
            Assert.That(retransmitted.Sequence, Is.EqualTo(syn.Sequence));
        });

        _peer.Send(new TcpSegment(PeerPort, syn.SourcePort, new SeqNum(9000), syn.Sequence + 1,
            TcpFlags.Syn | TcpFlags.Ack, 65535, 500, []), StackHost);
        var ack = _peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(ack.Flags, Is.EqualTo(TcpFlags.Ack));
            Assert.That(ack.Sequence, Is.EqualTo(syn.Sequence + 1));
            Assert.That(ack.Acknowledgment, Is.EqualTo(new SeqNum(9001)));
            Assert.That(connecting.Wait(2000), Is.True);
            Assert.That(connecting.Result.State, Is.EqualTo(TcpState.Established));
        });
    }

    [Test]
    public void Client_SYN_answered_by_RST_ACK_is_refused()
    {
        var connecting = Task.Run(() => _stack.Connect(PeerHost, PeerPort, 5000));
        var syn = _peer.Receive();
        _peer.Send(new TcpSegment(PeerPort, syn.SourcePort, new SeqNum(0), syn.Sequence + 1,
            TcpFlags.Rst | TcpFlags.Ack, 0, null, []), StackHost);

        var ex = Assert.ThrowsAsync<NetException>(() => connecting);
        Assert.That(ex!.Error, Is.EqualTo(NetError.ConnectionRefused));
    }
}
