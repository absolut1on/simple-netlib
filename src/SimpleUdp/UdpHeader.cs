using System.Buffers.Binary;

namespace SimpleUdp;

/// <summary>The 8-byte UDP header (RFC 768). Length covers header + payload.</summary>
public readonly record struct UdpHeader(ushort SourcePort, ushort DestinationPort, ushort Length, ushort Checksum)
{
    public const int Size = 8;

    public void WriteTo(Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt16BigEndian(destination[0..], SourcePort);
        BinaryPrimitives.WriteUInt16BigEndian(destination[2..], DestinationPort);
        BinaryPrimitives.WriteUInt16BigEndian(destination[4..], Length);
        BinaryPrimitives.WriteUInt16BigEndian(destination[6..], Checksum);
    }

    /// <summary>Reads a header, rejecting a length field that's smaller than the header or bigger than the data.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out UdpHeader header)
    {
        header = default;
        if (data.Length < Size) return false;

        ushort length = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        if (length < Size || length > data.Length) return false;

        header = new UdpHeader(
            BinaryPrimitives.ReadUInt16BigEndian(data[0..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[2..]),
            length,
            BinaryPrimitives.ReadUInt16BigEndian(data[6..]));
        return true;
    }
}
