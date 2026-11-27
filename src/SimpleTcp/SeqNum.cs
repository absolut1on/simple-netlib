namespace SimpleTcp;

/// <summary>
/// A 32-bit TCP sequence number. Arithmetic wraps at 2^32, and a &lt; b means a is less than
/// half the number space behind b (RFC 9293 section 3.4), so ordering still works across the wrap.
/// </summary>
public readonly record struct SeqNum(uint Value)
{
    public static SeqNum operator +(SeqNum a, int n) => new(a.Value + (uint)n);

    /// <summary>Signed distance from b to a, correct across the wrap.</summary>
    public static int operator -(SeqNum a, SeqNum b) => (int)(a.Value - b.Value);

    public static bool operator <(SeqNum a, SeqNum b) => a - b < 0;
    public static bool operator >(SeqNum a, SeqNum b) => a - b > 0;
    public static bool operator <=(SeqNum a, SeqNum b) => a - b <= 0;
    public static bool operator >=(SeqNum a, SeqNum b) => a - b >= 0;

    public override string ToString() => Value.ToString();
}
