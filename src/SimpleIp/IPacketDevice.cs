namespace SimpleIp;

/// <summary>Whatever moves whole IPv4 packets in and out of our stack: a TUN device, or a fake in tests.</summary>
public interface IPacketDevice : IDisposable
{
    /// <summary>Waits up to <paramref name="timeoutMs"/> (-1 = forever) for one packet. False on timeout.</summary>
    bool TryRead(int timeoutMs, out byte[] packet);

    void Write(ReadOnlySpan<byte> packet);
}
