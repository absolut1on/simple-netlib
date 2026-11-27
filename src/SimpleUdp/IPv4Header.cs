using System.Buffers.Binary;
using SimpleNetSockets;

namespace SimpleUdp;

/// <summary>The fields we need from an IPv4 header (RFC 791). Read-only: Windows builds the header on send.</summary>
public readonly record struct IPv4Header(int HeaderLength, int TotalLength, byte Protocol, IPv4Address Source, IPv4Address Destination)
{
    public const int MinSize = 20;

    public static bool TryParse(ReadOnlySpan<byte> packet, out IPv4Header header)
    {
        header = default;
        if (packet.Length < MinSize) return false;
        if (packet[0] >> 4 != 4) return false;

        int headerLength = (packet[0] & 0x0F) * 4;
        int totalLength = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        if (headerLength < MinSize || totalLength < headerLength || totalLength > packet.Length) return false;
        if (InternetChecksum.Compute(packet[..headerLength]) != 0) return false;

        header = new IPv4Header(
            headerLength,
            totalLength,
            packet[9],
            IPv4Address.FromBytes(packet[12..16]),
            IPv4Address.FromBytes(packet[16..20]));
        return true;
    }
}
