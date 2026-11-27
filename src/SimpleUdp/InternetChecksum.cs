using SimpleNetSockets;

namespace SimpleUdp;

/// <summary>
/// The RFC 1071 Internet checksum used by IPv4, UDP and TCP: the one's-complement of the
/// one's-complement sum of 16-bit big-endian words.
/// </summary>
public static class InternetChecksum
{
    public static ushort Compute(ReadOnlySpan<byte> data) => Finish(Add(0, data));

    /// <summary>Adds bytes to a running sum. Only the last piece may have an odd length (it gets zero-padded).</summary>
    public static uint Add(uint sum, ReadOnlySpan<byte> data)
    {
        int i = 0;
        for (; i + 1 < data.Length; i += 2)
            sum += (uint)(data[i] << 8 | data[i + 1]);
        if (i < data.Length)
            sum += (uint)(data[i] << 8);
        return Fold(sum);
    }

    /// <summary>The IPv4 pseudo-header UDP and TCP mix into their checksums: source, destination, protocol, length.</summary>
    public static uint PseudoHeaderSum(IPv4Address source, IPv4Address destination, byte protocol, ushort length) =>
        Fold((source.Value >> 16) + (source.Value & 0xFFFF)
             + (destination.Value >> 16) + (destination.Value & 0xFFFF)
             + protocol + length);

    public static ushort Finish(uint sum) => (ushort)~Fold(sum);

    // Add the carries back in until the sum fits in 16 bits (end-around carry).
    private static uint Fold(uint sum)
    {
        while (sum >> 16 != 0)
            sum = (sum & 0xFFFF) + (sum >> 16);
        return sum;
    }
}
