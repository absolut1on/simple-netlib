using System.Buffers.Binary;

namespace SimpleIp;

/// <summary>
/// The parts of ICMP (RFC 792) a simple host needs: answering echo requests (ping) and
/// reporting "destination unreachable".
/// </summary>
public static class Icmp
{
    public const byte EchoReply = 0;
    public const byte DestinationUnreachable = 3;
    public const byte EchoRequest = 8;

    /// <summary>Destination-unreachable code: nothing is listening on that UDP port.</summary>
    public const byte PortUnreachable = 3;

    private const int HeaderSize = 8; // type, code, checksum, then 4 type-specific bytes

    /// <summary>
    /// A destination-unreachable message: type 3, the code, 4 unused bytes, then the bytes it quotes
    /// (the offending packet's IP header and the first 8 bytes of its data).
    /// </summary>
    public static byte[] MakeDestinationUnreachable(byte code, ReadOnlySpan<byte> quoted)
    {
        var message = new byte[HeaderSize + quoted.Length];
        message[0] = DestinationUnreachable;
        message[1] = code;
        quoted.CopyTo(message.AsSpan(HeaderSize));
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), InternetChecksum.Compute(message));
        return message;
    }

    /// <summary>
    /// Builds the echo reply for a valid echo request: same identifier, sequence number and data,
    /// type changed to 0, checksum recomputed. False for anything else, including corrupted messages.
    /// </summary>
    public static bool TryMakeEchoReply(ReadOnlySpan<byte> message, out byte[] reply)
    {
        reply = [];
        if (message.Length < HeaderSize) return false;
        if (message[0] != EchoRequest || message[1] != 0) return false;
        if (InternetChecksum.Compute(message) != 0) return false; // the checksum covers the whole message

        reply = message.ToArray();
        reply[0] = EchoReply;
        reply[2] = reply[3] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), InternetChecksum.Compute(reply));
        return true;
    }
}
