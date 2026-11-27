using System.Buffers.Binary;
using SimpleNetSockets;

namespace SimpleUdp;

/// <summary>Builds and checks complete UDP datagrams (header + payload), checksum included.</summary>
public static class UdpPacket
{
    public const byte Protocol = 17;

    /// <summary>65535 max IPv4 packet - 20 IPv4 header - 8 UDP header.</summary>
    public const int MaxPayload = 65535 - 20 - UdpHeader.Size;

    public static byte[] Build(IpEndpoint source, IpEndpoint destination, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayload)
            throw new ArgumentException($"UDP payload is limited to {MaxPayload} bytes.", nameof(payload));

        var length = (ushort)(UdpHeader.Size + payload.Length);
        var datagram = new byte[length];
        new UdpHeader(source.Port, destination.Port, length, 0).WriteTo(datagram);
        payload.CopyTo(datagram.AsSpan(UdpHeader.Size));

        uint sum = InternetChecksum.PseudoHeaderSum(source.Address, destination.Address, Protocol, length);
        ushort checksum = InternetChecksum.Finish(InternetChecksum.Add(sum, datagram));
        // 0 on the wire means "no checksum", so a real 0 is sent as its equivalent 0xFFFF (RFC 768).
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(6), checksum == 0 ? (ushort)0xFFFF : checksum);
        return datagram;
    }

    /// <summary>
    /// Parses a datagram that arrived from <paramref name="source"/> addressed to <paramref name="destination"/>.
    /// Fails on a malformed header or a bad checksum. Bytes past the header's length are ignored.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> datagram, IPv4Address source, IPv4Address destination,
        out UdpHeader header, out byte[] payload)
    {
        payload = [];
        if (!UdpHeader.TryParse(datagram, out header)) return false;

        var bytes = datagram[..header.Length];
        if (header.Checksum != 0)
        {
            uint sum = InternetChecksum.PseudoHeaderSum(source, destination, Protocol, header.Length);
            if (InternetChecksum.Finish(InternetChecksum.Add(sum, bytes)) != 0) return false;
        }

        payload = bytes[UdpHeader.Size..].ToArray();
        return true;
    }
}
