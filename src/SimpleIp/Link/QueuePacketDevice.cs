using System.Collections.Concurrent;

namespace SimpleIp;

/// <summary>
/// A pretend TUN device for tests: <see cref="Inject"/> hands the stack a packet as if the kernel
/// sent it, and <see cref="NextWritten"/> returns what the stack wrote back.
/// </summary>
public sealed class QueuePacketDevice : IPacketDevice
{
    private readonly BlockingCollection<byte[]> _incoming = new();
    private readonly BlockingCollection<byte[]> _written = new();

    public void Inject(byte[] packet) => _incoming.Add(packet);

    /// <summary>The next packet the stack wrote, or null if none comes within <paramref name="timeoutMs"/>.</summary>
    public byte[]? NextWritten(int timeoutMs = 2000) => _written.TryTake(out var packet, timeoutMs) ? packet : null;

    public bool TryRead(int timeoutMs, out byte[] packet) => _incoming.TryTake(out packet!, timeoutMs);

    public void Write(ReadOnlySpan<byte> packet) => _written.Add(packet.ToArray());

    public void Dispose() { }
}
