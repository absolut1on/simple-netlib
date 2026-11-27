using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// Checks the exact data segments and ACKs our stack sends, against a hand-driven peer.
// The minimum retransmission timeout is a full second, so nothing here is disturbed by retransmissions.
public class DataWireTests : WireFixture
{
    protected override TcpSettings Settings => new(InitialRtoMs: 1000, MaxRetries: 3);

    [Test]
    public void Outgoing_data_is_cut_into_segments_no_bigger_than_the_peer_MSS()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[250]);

        var segments = new[] { Peer.Receive(), Peer.Receive(), Peer.Receive() };

        Assert.Multiple(() =>
        {
            Assert.That(segments.Select(s => s.Payload.Length), Is.EqualTo(new[] { 100, 100, 50 }));
            Assert.That(segments.Select(s => s.Sequence), Is.EqualTo(new[] { StackNext, StackNext + 100, StackNext + 200 }));
            Assert.That(segments.All(s => s.Flags.HasFlag(TcpFlags.Ack) && s.Acknowledgment == PeerNext), Is.True);
            Assert.That(segments[2].Flags.HasFlag(TcpFlags.Psh), Is.True, "last segment of the write is pushed");
        });
    }

    [Test]
    public void Sender_never_has_more_unacknowledged_bytes_than_the_peer_window()
    {
        var connection = Handshake(peerMss: 100, peerWindow: 150);
        connection.Send(new byte[500]);

        var first = Peer.Receive();
        var second = Peer.Receive();
        Assert.Multiple(() =>
        {
            Assert.That(first.Payload.Length + second.Payload.Length, Is.EqualTo(150));
            Assert.That(Peer.ReceivesNothing(200), Is.True, "window is full");
        });

        // ACK all 150 bytes: the window opens again and the next 150 go out.
        PeerAcks(StackNext + 150, window: 150);
        var third = Peer.Receive();
        var fourth = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(third.Sequence, Is.EqualTo(StackNext + 150));
            Assert.That(third.Payload.Length + fourth.Payload.Length, Is.EqualTo(150));
        });
    }

    [Test]
    public void Received_data_is_ACKed_and_delivered()
    {
        var connection = Handshake();
        PeerSends(PeerNext, [1, 2, 3, 4, 5]);

        var ack = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(ack.Flags, Is.EqualTo(TcpFlags.Ack));
            Assert.That(ack.Acknowledgment, Is.EqualTo(PeerNext + 5));
            Assert.That(DataTransferTests.ReceiveExactly(connection, 5), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5 }));
        });
    }

    [Test]
    public void Data_on_the_final_handshake_ACK_is_delivered()
    {
        var connection = Handshake(dataOnFinalAck: [9, 8, 7]);
        Assert.That(DataTransferTests.ReceiveExactly(connection, 3), Is.EqualTo(new byte[] { 9, 8, 7 }));
    }

    [Test]
    public void A_segment_after_a_gap_is_not_delivered_and_gets_a_duplicate_ACK()
    {
        var connection = Handshake();
        PeerSends(PeerNext + 10, [1, 2, 3]);

        var ack = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(ack.Acknowledgment, Is.EqualTo(PeerNext), "still waiting for the missing bytes");
            Assert.Throws<NetException>(() => connection.Receive(new byte[10], 100));
        });
    }

    [Test]
    public void Segments_arriving_out_of_order_are_put_back_in_order()
    {
        var connection = Handshake();
        PeerSends(PeerNext + 3, "def"u8.ToArray());
        var duplicateAck = Peer.Receive();
        PeerSends(PeerNext, "abc"u8.ToArray());
        var fullAck = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(duplicateAck.Acknowledgment, Is.EqualTo(PeerNext));
            Assert.That(fullAck.Acknowledgment, Is.EqualTo(PeerNext + 6), "the held segment is acknowledged too");
            Assert.That(DataTransferTests.ReceiveExactly(connection, 6), Is.EqualTo("abcdef"u8.ToArray()));
        });
    }

    [Test]
    public void A_repeated_segment_is_ACKed_again_but_delivered_once()
    {
        var connection = Handshake();
        PeerSends(PeerNext, [1, 2, 3]);
        PeerSends(PeerNext, [1, 2, 3]);

        var firstAck = Peer.Receive();
        var secondAck = Peer.Receive();
        var data = DataTransferTests.ReceiveExactly(connection, 3);

        Assert.Multiple(() =>
        {
            Assert.That(firstAck.Acknowledgment, Is.EqualTo(PeerNext + 3));
            Assert.That(secondAck.Acknowledgment, Is.EqualTo(PeerNext + 3));
            Assert.That(data, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.Throws<NetException>(() => connection.Receive(new byte[10], 100), "nothing delivered twice");
        });
    }

    [Test]
    public void An_overlapping_segment_contributes_only_its_new_bytes()
    {
        var connection = Handshake();
        PeerSends(PeerNext, "abc"u8.ToArray());
        PeerSends(PeerNext + 1, "bcde"u8.ToArray());

        Assert.That(DataTransferTests.ReceiveExactly(connection, 5), Is.EqualTo("abcde"u8.ToArray()));
    }
}
