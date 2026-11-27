using SimpleNetSockets;

namespace SimpleTcp;

/// <summary>What can go wrong on the wire. Random delays also reorder packets.</summary>
public sealed record LinkFaults(int Seed, double DropRate = 0, double DuplicateRate = 0, int MaxDelayMs = 0)
{
    public double DropRate { get; } = DropRate is >= 0 and <= 1 ? DropRate : throw new ArgumentOutOfRangeException(nameof(DropRate));
    public double DuplicateRate { get; } = DuplicateRate is >= 0 and <= 1 ? DuplicateRate : throw new ArgumentOutOfRangeException(nameof(DuplicateRate));
    public int MaxDelayMs { get; } = MaxDelayMs >= 0 ? MaxDelayMs : throw new ArgumentOutOfRangeException(nameof(MaxDelayMs));
}

/// <summary>
/// Wraps a link and damages what it receives: drops, duplicates and delays packets.
/// The same seed and the same incoming packets give the same damage, so failures can be replayed.
/// Not thread-safe: one thread receives.
/// </summary>
public sealed class LossyLink(ILink inner, LinkFaults faults) : ILink
{
    private readonly Random _random = new(faults.Seed);
    // Ordered by due time, then arrival order, so packets with the same due time stay in order.
    private readonly PriorityQueue<(byte[] Packet, IpEndpoint From), (long Due, long Order)> _pending = new();
    private long _order;

    public IpEndpoint LocalEndpoint => inner.LocalEndpoint;

    public void Send(ReadOnlySpan<byte> packet, IpEndpoint to) => inner.Send(packet, to);

    public bool TryReceive(int timeoutMs, out byte[] packet, out IpEndpoint from)
    {
        long deadline = timeoutMs < 0 ? long.MaxValue : Environment.TickCount64 + timeoutMs;
        while (true)
        {
            long now = Environment.TickCount64;
            if (_pending.TryPeek(out var next, out var key) && key.Due <= now)
            {
                _pending.Dequeue();
                (packet, from) = next;
                return true;
            }
            if (now >= deadline)
            {
                (packet, from) = ([], default);
                return false;
            }

            // Wait for whichever comes first: the deadline, the next delayed packet, or a new packet.
            long wait = deadline - now;
            if (_pending.Count > 0) wait = Math.Min(wait, key.Due - now);
            if (inner.TryReceive((int)Math.Min(wait, int.MaxValue), out var incoming, out var source))
                Admit(incoming, source);
        }
    }

    private void Admit(byte[] packet, IpEndpoint from)
    {
        if (_random.NextDouble() < faults.DropRate) return;

        int copies = _random.NextDouble() < faults.DuplicateRate ? 2 : 1;
        for (int i = 0; i < copies; i++)
        {
            int delay = faults.MaxDelayMs == 0 ? 0 : _random.Next(faults.MaxDelayMs + 1);
            _pending.Enqueue((packet, from), (Environment.TickCount64 + delay, _order++));
        }
    }

    public void Dispose() => inner.Dispose();
}
