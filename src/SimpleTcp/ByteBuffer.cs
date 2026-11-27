namespace SimpleTcp;

/// <summary>
/// A growable FIFO of bytes: append at the back, peek anywhere, discard from the front.
/// Discarding is O(1); space is only compacted when an append would run off the end.
/// </summary>
internal sealed class ByteBuffer
{
    private byte[] _data = new byte[4096];
    private int _start, _count;

    public int Count => _count;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (_start + _count + bytes.Length > _data.Length)
        {
            int needed = _count + bytes.Length;
            var target = needed > _data.Length ? new byte[Math.Max(needed, _data.Length * 2)] : _data;
            Array.Copy(_data, _start, target, 0, _count); // handles the overlapping same-array case
            _data = target;
            _start = 0;
        }
        bytes.CopyTo(_data.AsSpan(_start + _count));
        _count += bytes.Length;
    }

    public ReadOnlySpan<byte> Peek(int offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > _count)
            throw new ArgumentOutOfRangeException(nameof(length), $"Asked for [{offset}, {offset + length}) of {_count} bytes.");
        return _data.AsSpan(_start + offset, length);
    }

    public void Discard(int count)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _count);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        _start += count;
        _count -= count;
        if (_count == 0) _start = 0;
    }

    public int Read(Span<byte> destination)
    {
        int n = Math.Min(destination.Length, _count);
        Peek(0, n).CopyTo(destination);
        Discard(n);
        return n;
    }
}
