using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// The exact FIN / ACK / RST exchanges of RFC 9293 3.6, against a hand-driven peer.
public class CloseWireTests : WireFixture
{
    protected override TcpSettings Settings => new(InitialRtoMs: 100, MaxRetries: 3, MinRtoMs: 50, TimeWaitMs: 200);

    private void PeerSendsFin(SeqNum sequence, SeqNum acknowledgment) =>
        Peer.Send(new TcpSegment(PeerPort, ServerPort, sequence, acknowledgment, TcpFlags.Fin | TcpFlags.Ack, 65535, null, []), StackHost);

    [Test]
    public void Close_sends_FIN_right_after_the_queued_data()
    {
        var connection = Handshake();
        connection.Send([1, 2, 3]);
        connection.Close();

        var data = Peer.Receive();
        var fin = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(data.Payload, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(fin.Flags, Is.EqualTo(TcpFlags.Fin | TcpFlags.Ack));
            Assert.That(fin.Sequence, Is.EqualTo(StackNext + 3));
            Assert.That(connection.State, Is.EqualTo(TcpState.FinWait1));
        });
    }

    [Test]
    public void Active_close_goes_FIN_WAIT_1_to_FIN_WAIT_2_to_TIME_WAIT_to_Closed()
    {
        var connection = Handshake();
        connection.Close();
        var fin = Peer.Receive();

        PeerAcks(fin.Sequence + 1);
        Assert.That(TestWait.ForState(connection, TcpState.FinWait2), Is.True);

        PeerSendsFin(PeerNext, fin.Sequence + 1);
        var ack = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(ack.Flags, Is.EqualTo(TcpFlags.Ack));
            Assert.That(ack.Acknowledgment, Is.EqualTo(PeerNext + 1), "a FIN takes one sequence number");
            Assert.That(TestWait.ForState(connection, TcpState.TimeWait), Is.True);
            Assert.That(TestWait.ForState(connection, TcpState.Closed, 2000), Is.True, "after the TIME-WAIT period");
        });
    }

    [Test]
    public void Passive_close_goes_CLOSE_WAIT_to_LAST_ACK_to_Closed()
    {
        var connection = Handshake();
        PeerSendsFin(PeerNext, StackNext);
        var ack = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(ack.Acknowledgment, Is.EqualTo(PeerNext + 1));
            Assert.That(TestWait.ForState(connection, TcpState.CloseWait), Is.True);
            Assert.That(connection.Receive(new byte[1], 1000), Is.Zero);
        });

        connection.Close();
        var fin = Peer.Receive();
        Assert.Multiple(() =>
        {
            Assert.That(fin.Flags, Is.EqualTo(TcpFlags.Fin | TcpFlags.Ack));
            Assert.That(connection.State, Is.EqualTo(TcpState.LastAck));
        });

        Peer.Send(new TcpSegment(PeerPort, ServerPort, PeerNext + 1, fin.Sequence + 1, TcpFlags.Ack, 65535, null, []), StackHost);
        Assert.That(TestWait.ForState(connection, TcpState.Closed), Is.True);
    }

    [Test]
    public void Simultaneous_close_goes_through_CLOSING()
    {
        var connection = Handshake();
        connection.Close();
        var fin = Peer.Receive();

        // The peer's FIN crosses ours: it hasn't seen our FIN yet, so it doesn't acknowledge it.
        PeerSendsFin(PeerNext, StackNext);
        var ack = Peer.Receive();
        Assert.Multiple(() =>
        {
            Assert.That(ack.Acknowledgment, Is.EqualTo(PeerNext + 1));
            Assert.That(TestWait.ForState(connection, TcpState.Closing), Is.True);
        });

        Peer.Send(new TcpSegment(PeerPort, ServerPort, PeerNext + 1, fin.Sequence + 1, TcpFlags.Ack, 65535, null, []), StackHost);
        Assert.That(TestWait.ForState(connection, TcpState.TimeWait), Is.True);
    }

    [Test]
    public void An_unacknowledged_FIN_is_retransmitted()
    {
        var connection = Handshake();
        connection.Close();

        var fin = Peer.Receive();
        var again = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(again.Flags, Is.EqualTo(TcpFlags.Fin | TcpFlags.Ack));
            Assert.That(again.Sequence, Is.EqualTo(fin.Sequence));
        });
    }

    [Test]
    public void A_FIN_that_overtakes_missing_data_waits_for_it()
    {
        var connection = Handshake();
        PeerSendsFin(PeerNext + 3, StackNext);    // FIN comes after 3 bytes we haven't got
        var duplicateAck = Peer.Receive();
        PeerSends(PeerNext, "abc"u8.ToArray());   // now the bytes arrive

        var acks = new[] { Peer.Receive(), Peer.Receive() };

        Assert.Multiple(() =>
        {
            Assert.That(duplicateAck.Acknowledgment, Is.EqualTo(PeerNext), "can't take the FIN yet");
            Assert.That(acks.Max(a => a.Acknowledgment.Value), Is.EqualTo((PeerNext + 4).Value), "data and FIN both taken");
            Assert.That(DataTransferTests.ReceiveExactly(connection, 3), Is.EqualTo("abc"u8.ToArray()));
            Assert.That(connection.Receive(new byte[1], 1000), Is.Zero);
        });
    }

    [Test]
    public void A_retransmitted_FIN_in_TIME_WAIT_is_ACKed_again()
    {
        // If our last ACK was lost, the peer resends its FIN; TIME-WAIT exists to answer it.
        var connection = Handshake();
        connection.Close();
        var fin = Peer.Receive();
        PeerSendsFin(PeerNext, fin.Sequence + 1);
        Peer.Receive();
        Assert.That(TestWait.ForState(connection, TcpState.TimeWait), Is.True);

        PeerSendsFin(PeerNext, fin.Sequence + 1);
        var reAck = Peer.Receive();

        Assert.That(reAck.Acknowledgment, Is.EqualTo(PeerNext + 1));
    }

    [Test]
    public void A_RST_in_TIME_WAIT_is_ignored()
    {
        // RFC 1337: otherwise a stray RST could end TIME-WAIT early and let an old connection's packets in.
        var connection = Handshake();
        connection.Close();
        var fin = Peer.Receive();
        PeerSendsFin(PeerNext, fin.Sequence + 1);
        Peer.Receive();
        Assert.That(TestWait.ForState(connection, TcpState.TimeWait), Is.True);

        Peer.Send(new TcpSegment(PeerPort, ServerPort, PeerNext + 1, default, TcpFlags.Rst, 0, null, []), StackHost);
        Thread.Sleep(50);

        Assert.That(connection.State, Is.EqualTo(TcpState.TimeWait));
    }

    [Test]
    public void Abort_sends_RST_at_the_next_sequence_number()
    {
        var connection = Handshake();
        connection.Abort();

        var reset = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(reset.Flags, Is.EqualTo(TcpFlags.Rst));
            Assert.That(reset.Sequence, Is.EqualTo(StackNext));
        });
    }

    [Test]
    public void A_RST_from_the_peer_fails_the_connection_with_ConnectionReset()
    {
        var connection = Handshake();
        Peer.Send(new TcpSegment(PeerPort, ServerPort, PeerNext, default, TcpFlags.Rst, 0, null, []), StackHost);

        var ex = Assert.Throws<NetException>(() => connection.Receive(new byte[1], 2000));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Error, Is.EqualTo(NetError.ConnectionReset));
            Assert.That(connection.State, Is.EqualTo(TcpState.Closed));
        });
    }
}
