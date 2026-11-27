using System.Buffers.Binary;
using SimpleNetSockets;

namespace SimpleIp;

/// <summary>Builds whole IPv4 packets (RFC 791): a 20-byte header with no options, then the payload.</summary>
public static class IPv4Packet
{
    public const int HeaderSize = 20;
    public const int MaxPayload = ushort.MaxValue - HeaderSize;

    private const byte DefaultTtl = 64;      // what Linux uses
    private const ushort DontFragment = 0x4000;

    public static byte[] Build(IPv4Address source, IPv4Address destination, byte protocol, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayload)
            throw new ArgumentException($"An IPv4 packet holds at most {MaxPayload} bytes of payload.", nameof(payload));

        var packet = new byte[HeaderSize + payload.Length];
        var header = packet.AsSpan(0, HeaderSize);
        header[0] = 0x45;                                             // version 4, header length 5 words
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], (ushort)packet.Length);
        // Identification stays 0: with Don't Fragment set, nothing ever needs to reassemble it (RFC 6864).
        BinaryPrimitives.WriteUInt16BigEndian(header[6..], DontFragment);
        header[8] = DefaultTtl;
        header[9] = protocol;
        source.GetBytes().CopyTo(header[12..]);
        destination.GetBytes().CopyTo(header[16..]);
        BinaryPrimitives.WriteUInt16BigEndian(header[10..], InternetChecksum.Compute(header));
        payload.CopyTo(packet.AsSpan(HeaderSize));
        return packet;
    }

    /// <summary>True for any piece of a fragmented packet: More Fragments set, or a non-zero offset.</summary>
    public static bool IsFragment(ReadOnlySpan<byte> packet) =>
        (BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) & 0x3FFF) != 0;
}
