namespace SimpleTcp;

/// <summary>
/// How much the network (not the receiver) lets us have in flight: RFC 5681 (Reno) slow start,
/// congestion avoidance, fast retransmit and fast recovery, with RFC 6582 (NewReno) partial ACKs.
/// The sender may have at most min(peer window, <see cref="Cwnd"/>) bytes unacknowledged.
/// </summary>
internal sealed class CongestionControl
{
    private const int DuplicateThreshold = 3;

    private readonly int _mss;
    private int _duplicateAcks;
    private SeqNum _recoverEnd; // SND.MAX when recovery started; an ACK reaching it ends recovery

    /// <summary>Congestion window, in bytes.</summary>
    public int Cwnd { get; private set; }

    /// <summary>Slow-start threshold: below it the window doubles per round trip, above it grows by one MSS.</summary>
    public int Ssthresh { get; private set; } = int.MaxValue;

    public bool InRecovery { get; private set; }

    public CongestionControl(int mss)
    {
        _mss = mss;
        Cwnd = Math.Min(4 * mss, Math.Max(2 * mss, 4380)); // RFC 3390 initial window
    }

    /// <summary>SND.UNA moved forward. Returns true when the next hole should be retransmitted (a partial ACK).</summary>
    public bool OnNewAck(int ackedBytes, SeqNum ack, int flightAfter)
    {
        _duplicateAcks = 0;

        if (InRecovery)
        {
            if (ack >= _recoverEnd)
            {
                // Full ACK: everything outstanding at the loss is now acknowledged (RFC 6582 3.2 step 3).
                InRecovery = false;
                Cwnd = Math.Min(Ssthresh, Math.Max(flightAfter, _mss) + _mss);
                return false;
            }
            // Partial ACK: another segment from that window was lost too. Deflate by what was
            // acknowledged, add one MSS back, and retransmit the next hole (RFC 6582 3.2 step 4).
            Cwnd = Math.Max(Cwnd - ackedBytes + _mss, _mss);
            return true;
        }

        if (Cwnd < Ssthresh)
            Cwnd += Math.Min(ackedBytes, _mss);       // slow start: about doubles per round trip
        else
            Cwnd += Math.Max(1, _mss * _mss / Cwnd);  // congestion avoidance: about +1 MSS per round trip
        return false;
    }

    /// <summary>A duplicate ACK arrived. Returns true when it's time to fast-retransmit.</summary>
    public bool OnDuplicateAck(int flightSize, SeqNum sndMax)
    {
        if (InRecovery)
        {
            Cwnd += _mss; // each duplicate means another segment has left the network
            return false;
        }
        if (++_duplicateAcks < DuplicateThreshold) return false; // one or two could just be reordering

        Ssthresh = Math.Max(flightSize / 2, 2 * _mss);
        Cwnd = Ssthresh + DuplicateThreshold * _mss;
        InRecovery = true;
        _recoverEnd = sndMax;
        return true;
    }

    /// <summary>The retransmission timer fired: the network is badly congested, start over from one segment.</summary>
    public void OnTimeout(int flightSize)
    {
        Ssthresh = Math.Max(flightSize / 2, 2 * _mss);
        Cwnd = _mss;
        InRecovery = false;
        _duplicateAcks = 0;
    }
    // shortcut: no cwnd reset after an idle period (RFC 5681 4.1); a long-idle connection restarts at full speed.
}
