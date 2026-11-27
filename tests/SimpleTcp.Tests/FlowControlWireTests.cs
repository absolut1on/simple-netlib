using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// Our stack has a 1000-byte receive buffer, so its window is easy to fill by hand.
public class FlowControlWireTests : WireFixture
{
    protected override TcpSettings Settings => new(InitialRtoMs: 100, MaxRetries: 3, MinRtoMs: 50, ReceiveWindow: 1000);

    [Test]
    public void Unread_data_shrinks_the_advertised_window()
    {
        Handshake();
        PeerSends(PeerNext, new byte[300]);

        var ack = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(ack.Acknowledgment, Is.EqualTo(PeerNext + 300));
            Assert.That(ack.Window, Is.EqualTo(700));
        });
    }

    [Test]
    public void A_full_buffer_advertises_zero_and_refuses_more_data()
    {
        Handshake();
        PeerSends(PeerNext, new byte[1000]);
        var full = Peer.Receive();
        PeerSends(PeerNext + 1000, [1]);
        var refused = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(full.Window, Is.Zero);
            Assert.That(refused.Acknowledgment, Is.EqualTo(PeerNext + 1000), "the extra byte was not taken");
            Assert.That(refused.Window, Is.Zero);
        });
    }

    [Test]
    public void A_segment_running_past_the_window_is_cut_at_its_edge()
    {
        var connection = Handshake();
        PeerSends(PeerNext, new byte[1200]);

        var ack = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(ack.Acknowledgment, Is.EqualTo(PeerNext + 1000));
            Assert.That(DataTransferTests.ReceiveExactly(connection, 1000), Has.Length.EqualTo(1000));
            Assert.Throws<NetException>(() => connection.Receive(new byte[10], 100), "the last 200 bytes were dropped");
        });
    }

    [Test]
    public void Reading_announces_the_reopened_window_but_not_for_tiny_reads()
    {
        var connection = Handshake();
        PeerSends(PeerNext, new byte[1000]);
        Peer.Receive(); // window 0

        DataTransferTests.ReceiveExactly(connection, 10);
        Assert.That(Peer.ReceivesNothing(200), Is.True, "10 bytes isn't worth a window update");

        DataTransferTests.ReceiveExactly(connection, 590);
        var update = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(update.Flags, Is.EqualTo(TcpFlags.Ack));
            Assert.That(update.Acknowledgment, Is.EqualTo(PeerNext + 1000));
            Assert.That(update.Window, Is.EqualTo(600));
        });
    }

    [Test]
    public void A_zero_window_is_probed_and_sending_resumes_when_it_opens()
    {
        var connection = Handshake(peerWindow: 0);
        connection.Send(new byte[10]);

        var probe = Peer.Receive();
        Assert.Multiple(() =>
        {
            Assert.That(probe.Payload, Is.Empty);
            Assert.That(probe.Sequence, Is.EqualTo(StackNext + -1), "an old sequence number forces the peer to answer");
        });

        PeerAcks(StackNext, window: 100);
        var data = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(data.Sequence, Is.EqualTo(StackNext));
            Assert.That(data.Payload, Has.Length.EqualTo(10));
        });
    }

    [Test]
    public void Probing_backs_off_and_never_gives_up()
    {
        // MaxRetries is 3, yet a zero window may last as long as the peer likes (RFC 9293 3.8.6.1).
        var connection = Handshake(peerWindow: 0);
        connection.Send(new byte[10]);

        var arrivals = new List<DateTime>();
        for (int i = 0; i < 5; i++)
        {
            Peer.Receive(3000);
            arrivals.Add(DateTime.UtcNow);
        }

        var firstGap = arrivals[1] - arrivals[0];
        var lastGap = arrivals[4] - arrivals[3];
        Assert.Multiple(() =>
        {
            Assert.That(connection.State, Is.EqualTo(TcpState.Established));
            Assert.That(lastGap, Is.GreaterThan(firstGap * 3), "intervals double each time");
        });
    }
}
