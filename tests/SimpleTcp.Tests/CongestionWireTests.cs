using SimpleTcp;

namespace SimpleTcp.Tests;

// With MSS 100 the initial congestion window is 400 bytes = 4 segments, easy to count by hand.
// The 1-second minimum timeout keeps retransmission timeouts out of the way.
public class CongestionWireTests : WireFixture
{
    protected override TcpSettings Settings => new(InitialRtoMs: 1000, MaxRetries: 3);

    [Test]
    public void Slow_start_sends_the_initial_window_then_doubles_it_each_round_trip()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[3000]);

        var firstFlight = Enumerable.Range(0, 4).Select(_ => Peer.Receive()).ToList();
        Assert.That(Peer.ReceivesNothing(200), Is.True, "4 segments is all the initial window allows");

        // ACK each one: every ACK grows the window by one segment, so 4 ACKs allow 8 more.
        foreach (var segment in firstFlight)
            PeerAcks(segment.Sequence + segment.Payload.Length);

        int secondFlight = 0;
        while (!Peer.ReceivesNothing(200)) secondFlight++;
        Assert.That(secondFlight, Is.EqualTo(8));
    }

    [Test]
    public void Two_duplicate_ACKs_are_not_enough_but_the_third_triggers_fast_retransmit()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[400]);
        for (int i = 0; i < 4; i++) Peer.Receive();

        // The first segment was "lost": the peer keeps acknowledging only up to it.
        PeerAcks(StackNext);
        PeerAcks(StackNext);
        Assert.That(Peer.ReceivesNothing(200), Is.True, "2 duplicates could just be reordering");

        PeerAcks(StackNext);
        var retransmitted = Peer.Receive(300); // long before the 1 s timeout

        Assert.Multiple(() =>
        {
            Assert.That(retransmitted.Sequence, Is.EqualTo(StackNext));
            Assert.That(retransmitted.Payload, Has.Length.EqualTo(100));
        });
    }

    [Test]
    public void A_partial_ACK_during_recovery_retransmits_the_next_hole()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[400]);
        for (int i = 0; i < 4; i++) Peer.Receive();

        for (int i = 0; i < 3; i++) PeerAcks(StackNext);
        Peer.Receive(); // fast retransmit of the first segment

        // That filled the first hole, but the third segment was lost too.
        PeerAcks(StackNext + 200);
        var next = Peer.Receive(300);

        Assert.That(next.Sequence, Is.EqualTo(StackNext + 200));
    }

    [Test]
    public void ACKs_that_update_the_window_are_not_counted_as_duplicates()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[400]);
        for (int i = 0; i < 4; i++) Peer.Receive();

        PeerAcks(StackNext, window: 60000);
        PeerAcks(StackNext, window: 50000);
        PeerAcks(StackNext, window: 40000);

        Assert.That(Peer.ReceivesNothing(300), Is.True);
    }
}

public class CongestionTimeoutWireTests : WireFixture
{
    protected override TcpSettings Settings => new(InitialRtoMs: 100, MaxRetries: 5, MinRtoMs: 50);

    [Test]
    public void After_a_timeout_only_one_segment_is_resent()
    {
        var connection = Handshake(peerMss: 100);
        connection.Send(new byte[400]);
        for (int i = 0; i < 4; i++) Peer.Receive();

        var resent = Peer.Receive();

        Assert.Multiple(() =>
        {
            Assert.That(resent.Sequence, Is.EqualTo(StackNext));
            Assert.That(Peer.ReceivesNothing(40), Is.True, "the window collapsed to one segment");
        });
    }
}
