namespace SimpleTcp;

/// <summary>
/// The retransmission timeout from RFC 6298: a smoothed round-trip time (SRTT) plus four times its
/// variation (RTTVAR), so a jittery path gets a more patient timeout than a steady one.
/// </summary>
internal sealed class RtoEstimator(int initialMs, int minMs, int maxMs, int granularityMs)
{
    private double? _srtt;
    private double _rttvar;

    public int RtoMs { get; private set; } = initialMs;

    public void AddSample(double rttMs)
    {
        if (_srtt is not double srtt)
        {
            _srtt = rttMs;
            _rttvar = rttMs / 2;
        }
        else
        {
            // RTTVAR uses the old SRTT, so update it first.
            _rttvar = 0.75 * _rttvar + 0.25 * Math.Abs(srtt - rttMs);
            _srtt = 0.875 * srtt + 0.125 * rttMs;
        }
        RtoMs = (int)Math.Clamp(Math.Ceiling(_srtt.Value + Math.Max(granularityMs, 4 * _rttvar)), minMs, maxMs);
    }

    /// <summary>After a timeout: wait twice as long next time (RFC 6298 5.5). Stays backed off until a new sample.</summary>
    public void Backoff() => RtoMs = (int)Math.Min(RtoMs * 2L, maxMs);
}
