using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

// The peer deliberately withholds ACKs to see what our sender does about it.
// Loopback RTT is ~0, so after the handshake the timeout sits at the 50 ms minimum.
public class RetransmissionWireTests : WireFixture
{
    protected override TcpSettings Settings => new(InitialRtoMs: 100, MaxRetries: 3, MinRtoMs: 50);

    [Test]
    public void An_unacknowledged_segment_is_retransmitted_unchanged()
    {
        var connection = Handshake();
        connection.Send([1, 2, 3]);

        var original = Peer.Receive();
        var retransmitted = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(retransmitted.Sequence, Is.EqualTo(original.Sequence));
            Assert.That(retransmitted.Payload, Is.EqualTo(original.Payload));
        });
    }

    [Test]
    public void On_timeout_the_sender_goes_back_to_the_oldest_unacknowledged_byte()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[300]);
        Peer.Receive();
        Peer.Receive();
        Peer.Receive();

        var resent = Peer.Receive();

        Assert.That(resent.Sequence, Is.EqualTo(StackNext));
    }

    [Test]
    public void A_late_ACK_for_the_originals_is_accepted_and_stops_retransmission()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[300]);
        for (int i = 0; i < 3; i++) Peer.Receive();
        Peer.Receive(); // the go-back retransmission has started

        // The originals all arrived after all: the peer ACKs everything.
        PeerAcks(StackNext + 300);

        Assert.That(DrainUntilQuiet(300), Is.True, "nothing is retransmitted once everything is acknowledged");
    }

    [Test]
    public void Acknowledged_data_is_not_retransmitted()
    {
        var connection = Handshake();
        connection.Send([1, 2, 3]);
        Peer.Receive();
        PeerAcks(StackNext + 3);

        Assert.That(Peer.ReceivesNothing(300), Is.True);
    }

    [Test]
    public void The_connection_gives_up_after_too_many_retries()
    {
        var connection = Handshake();
        connection.Send([1, 2, 3]);

        // 50 + 100 + 200 + 400 ms of backoff, then it should give up.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (connection.State != TcpState.Closed && DateTime.UtcNow < deadline)
            Thread.Sleep(20);

        Assert.Multiple(() =>
        {
            Assert.That(connection.State, Is.EqualTo(TcpState.Closed));
            var ex = Assert.Throws<NetException>(() => connection.Receive(new byte[1], 100));
            Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
        });
    }

    // Reads and discards segments until none arrive for quietMs. False if they never stop.
    private bool DrainUntilQuiet(int quietMs)
    {
        for (int i = 0; i < 20; i++)
            if (Peer.ReceivesNothing(quietMs)) return true;
        return false;
    }
}
