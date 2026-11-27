using SimpleNetSockets;

namespace SimpleIp;

/// <summary>A checked incoming IPv4 packet, as handed to protocol handlers: the parsed header plus the raw bytes.</summary>
public readonly record struct IpPacket(IPv4Header Header, byte[] Bytes)
{
    public IPv4Address Source => Header.Source;

    /// <summary>What comes after the IP header, up to the header's total length.</summary>
    public ReadOnlySpan<byte> Payload => Bytes.AsSpan(Header.HeaderLength, Header.TotalLength - Header.HeaderLength);
}
