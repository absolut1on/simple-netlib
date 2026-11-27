using System.Collections.Concurrent;

namespace SimpleIp;

/// <summary>
/// A pretend network cable between two <see cref="IpStack"/>s: what one end writes, the other reads.
/// For testing the whole stack in memory, with no TUN device.
/// </summary>
public static class PacketWire
{
    public static (IPacketDevice A, IPacketDevice B) Create()
    {
        var towardA = new BlockingCollection<byte[]>();
        var towardB = new BlockingCollection<byte[]>();
        return (new End(towardA, towardB), new End(towardB, towardA));
    }

    private sealed class End(BlockingCollection<byte[]> inbox, BlockingCollection<byte[]> outbox) : IPacketDevice
    {
        public bool TryRead(int timeoutMs, out byte[] packet) => inbox.TryTake(out packet!, timeoutMs);

        public void Write(ReadOnlySpan<byte> packet) => outbox.Add(packet.ToArray());

        public void Dispose() { }
    }
}
