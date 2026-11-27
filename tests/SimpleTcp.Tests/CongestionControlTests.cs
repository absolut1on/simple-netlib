using SimpleTcp;

namespace SimpleTcp.Tests;

// RFC 5681 (Reno) with RFC 6582 (NewReno) partial-ACK handling. MSS = 1000 keeps the numbers readable.
public class CongestionControlTests
{
    private const int Mss = 1000;
    private static readonly SeqNum Anywhere = new(5000);

    [TestCase(1460, 4380, Description = "4380 bytes = 3 segments")]
    [TestCase(100, 400, Description = "small MSS: capped at 4 segments")]
    [TestCase(3000, 6000, Description = "big MSS: at least 2 segments")]
    public void Initial_window_follows_RFC_3390(int mss, int expected)
    {
        Assert.That(new CongestionControl(mss).Cwnd, Is.EqualTo(expected));
    }

    [Test]
    public void Slow_start_grows_by_at_most_one_MSS_per_ACK()
    {
        var cc = new CongestionControl(Mss);
        int start = cc.Cwnd;

        cc.OnNewAck(ackedBytes: 500, Anywhere, flightAfter: 0);
        cc.OnNewAck(ackedBytes: 5000, Anywhere, flightAfter: 0);

        Assert.That(cc.Cwnd, Is.EqualTo(start + 500 + Mss));
    }

    [Test]
    public void Congestion_avoidance_grows_about_one_MSS_per_window_of_ACKs()
    {
        var cc = new CongestionControl(Mss);
        cc.OnTimeout(flightSize: 8000); // ssthresh = 4000, cwnd = 1000
        for (int i = 0; i < 3; i++) cc.OnNewAck(Mss, Anywhere, 0); // slow start back up to 4000
        Assert.That(cc.Cwnd, Is.EqualTo(4000));

        for (int i = 0; i < 4; i++) cc.OnNewAck(Mss, Anywhere, 0); // one window's worth of ACKs

        Assert.That(cc.Cwnd, Is.InRange(4800, 5000));
    }

    [Test]
    public void The_third_duplicate_ACK_triggers_fast_retransmit()
    {
        var cc = new CongestionControl(Mss);
        var sndMax = new SeqNum(20_000);

        bool first = cc.OnDuplicateAck(flightSize: 10_000, sndMax);
        bool second = cc.OnDuplicateAck(10_000, sndMax);
        bool third = cc.OnDuplicateAck(10_000, sndMax);

        Assert.Multiple(() =>
        {
            Assert.That(first || second, Is.False);
            Assert.That(third, Is.True);
            Assert.That(cc.InRecovery, Is.True);
            Assert.That(cc.Ssthresh, Is.EqualTo(5000), "half the flight");
            Assert.That(cc.Cwnd, Is.EqualTo(5000 + 3 * Mss), "plus the 3 segments the dup ACKs say have left");
        });
    }

    [Test]
    public void Each_further_duplicate_ACK_in_recovery_inflates_the_window_by_one_MSS()
    {
        var cc = InRecovery(out _);
        int before = cc.Cwnd;

        bool again = cc.OnDuplicateAck(10_000, new SeqNum(20_000));

        Assert.Multiple(() =>
        {
            Assert.That(again, Is.False, "no second fast retransmit");
            Assert.That(cc.Cwnd, Is.EqualTo(before + Mss));
        });
    }

    [Test]
    public void A_partial_ACK_retransmits_the_next_hole_and_stays_in_recovery()
    {
        var cc = InRecovery(out var recoverEnd);

        bool retransmit = cc.OnNewAck(ackedBytes: 2000, recoverEnd + -5000, flightAfter: 8000);

        Assert.Multiple(() =>
        {
            Assert.That(retransmit, Is.True);
            Assert.That(cc.InRecovery, Is.True);
        });
    }

    [Test]
    public void A_full_ACK_ends_recovery_at_ssthresh()
    {
        var cc = InRecovery(out var recoverEnd);

        bool retransmit = cc.OnNewAck(ackedBytes: 10_000, recoverEnd, flightAfter: 10_000);

        Assert.Multiple(() =>
        {
            Assert.That(retransmit, Is.False);
            Assert.That(cc.InRecovery, Is.False);
            Assert.That(cc.Cwnd, Is.EqualTo(cc.Ssthresh));
        });
    }

    [Test]
    public void A_timeout_drops_to_one_segment_and_halves_ssthresh()
    {
        var cc = InRecovery(out _);

        cc.OnTimeout(flightSize: 12_000);

        Assert.Multiple(() =>
        {
            Assert.That(cc.Cwnd, Is.EqualTo(Mss));
            Assert.That(cc.Ssthresh, Is.EqualTo(6000));
            Assert.That(cc.InRecovery, Is.False);
        });
    }

    [Test]
    public void Ssthresh_never_drops_below_two_segments()
    {
        var cc = new CongestionControl(Mss);
        cc.OnTimeout(flightSize: 500);
        Assert.That(cc.Ssthresh, Is.EqualTo(2 * Mss));
    }

    [Test]
    public void A_new_ACK_resets_the_duplicate_count()
    {
        var cc = new CongestionControl(Mss);
        cc.OnDuplicateAck(10_000, new SeqNum(20_000));
        cc.OnDuplicateAck(10_000, new SeqNum(20_000));
        cc.OnNewAck(Mss, Anywhere, 9000);

        Assert.That(cc.OnDuplicateAck(9000, new SeqNum(20_000)), Is.False, "counting starts over");
    }

    private static CongestionControl InRecovery(out SeqNum recoverEnd)
    {
        var cc = new CongestionControl(Mss);
        recoverEnd = new SeqNum(20_000);
        for (int i = 0; i < 3; i++) cc.OnDuplicateAck(10_000, recoverEnd);
        return cc;
    }
}
