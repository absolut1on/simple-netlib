using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using SimpleNetSockets;
using SimpleUdp;

namespace SimpleTcp;

[Flags]
public enum TcpFlags : byte
{
    None = 0,
    Fin = 0x01,
    Syn = 0x02,
    Rst = 0x04,
    Psh = 0x08,
    Ack = 0x10,
    Urg = 0x20,
}

/// <summary>
/// One TCP segment (RFC 9293 section 3.1). The only option we write or read is MSS;
/// others are skipped. The checksum covers the IPv4 pseudo-header, like real TCP.
/// </summary>
public sealed record TcpSegment(
    ushort SourcePort,
    ushort DestinationPort,
    SeqNum Sequence,
    SeqNum Acknowledgment,
    TcpFlags Flags,
    ushort Window,
    ushort? Mss,
    byte[] Payload)
{
    public const byte Protocol = 6;
    public const int MinHeaderSize = 20;

    private const byte OptionEnd = 0, OptionNop = 1, OptionMss = 2;

    /// <summary>How much sequence space this segment uses: payload bytes, plus one each for SYN and FIN.</summary>
    public int SequenceLength =>
        Payload.Length + (Flags.HasFlag(TcpFlags.Syn) ? 1 : 0) + (Flags.HasFlag(TcpFlags.Fin) ? 1 : 0);

    public byte[] ToBytes(IPv4Address source, IPv4Address destination)
    {
        int headerLength = MinHeaderSize + (Mss is null ? 0 : 4);
        var bytes = new byte[headerLength + Payload.Length];
        var span = bytes.AsSpan();

        BinaryPrimitives.WriteUInt16BigEndian(span[0..], SourcePort);
        BinaryPrimitives.WriteUInt16BigEndian(span[2..], DestinationPort);
        BinaryPrimitives.WriteUInt32BigEndian(span[4..], Sequence.Value);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], Acknowledgment.Value);
        span[12] = (byte)(headerLength / 4 << 4); // data offset, in 32-bit words
        span[13] = (byte)Flags;
        BinaryPrimitives.WriteUInt16BigEndian(span[14..], Window);
        // [16..18] checksum, filled in below. [18..20] urgent pointer: always 0, we don't do urgent data.
        if (Mss is ushort mss)
        {
            span[20] = OptionMss;
            span[21] = 4;
            BinaryPrimitives.WriteUInt16BigEndian(span[22..], mss);
        }
        Payload.CopyTo(span[headerLength..]);

        uint sum = InternetChecksum.PseudoHeaderSum(source, destination, Protocol, checked((ushort)bytes.Length));
        BinaryPrimitives.WriteUInt16BigEndian(span[16..], InternetChecksum.Finish(InternetChecksum.Add(sum, bytes)));
        return bytes;
    }

    /// <summary>Parses a segment sent from <paramref name="source"/> to <paramref name="destination"/>. Fails on any malformed field or bad checksum.</summary>
    public static bool TryParse(ReadOnlySpan<byte> bytes, IPv4Address source, IPv4Address destination,
        [NotNullWhen(true)] out TcpSegment? segment)
    {
        segment = null;
        if (bytes.Length < MinHeaderSize || bytes.Length > ushort.MaxValue) return false;

        int headerLength = (bytes[12] >> 4) * 4;
        if (headerLength < MinHeaderSize || headerLength > bytes.Length) return false;

        uint sum = InternetChecksum.PseudoHeaderSum(source, destination, Protocol, (ushort)bytes.Length);
        if (InternetChecksum.Finish(InternetChecksum.Add(sum, bytes)) != 0) return false;

        if (!TryParseOptions(bytes[MinHeaderSize..headerLength], out ushort? mss)) return false;

        segment = new TcpSegment(
            BinaryPrimitives.ReadUInt16BigEndian(bytes[0..]),
            BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]),
            new SeqNum(BinaryPrimitives.ReadUInt32BigEndian(bytes[4..])),
            new SeqNum(BinaryPrimitives.ReadUInt32BigEndian(bytes[8..])),
            (TcpFlags)(bytes[13] & 0x3F),
            BinaryPrimitives.ReadUInt16BigEndian(bytes[14..]),
            mss,
            bytes[headerLength..].ToArray());
        return true;
    }

    // Options are kind, length, data. NOP and End are a single byte with no length.
    private static bool TryParseOptions(ReadOnlySpan<byte> options, out ushort? mss)
    {
        mss = null;
        int i = 0;
        while (i < options.Length)
        {
            byte kind = options[i];
            if (kind == OptionEnd) break;
            if (kind == OptionNop) { i++; continue; }

            if (i + 1 >= options.Length) return false;
            int length = options[i + 1];
            if (length < 2 || i + length > options.Length) return false;

            if (kind == OptionMss)
            {
                if (length != 4) return false;
                mss = BinaryPrimitives.ReadUInt16BigEndian(options[(i + 2)..]);
            }
            i += length;
        }
        return true;
    }
}
