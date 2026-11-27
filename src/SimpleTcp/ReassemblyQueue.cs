namespace SimpleTcp;

/// <summary>
/// Holds received segments until everything before them has arrived, then hands the bytes out in order.
/// Overlaps and duplicates are trimmed when bytes are taken out.
/// </summary>
internal sealed class ReassemblyQueue
{
    // shortcut: a plain list, scanned on every take. Fine for the ~50 segments one window holds.
    private readonly List<(SeqNum Start, byte[] Data)> _segments = [];

    public int Count => _segments.Count;

    public void Add(SeqNum start, byte[] data)
    {
        if (data.Length > 0) _segments.Add((start, data));
    }

    /// <summary>Removes and returns every byte that is now contiguous from <paramref name="next"/> onward.</summary>
    public byte[] TakeFrom(SeqNum next)
    {
        var output = new List<byte>();
        bool progressed = true;
        while (progressed)
        {
            progressed = false;
            for (int i = _segments.Count - 1; i >= 0; i--)
            {
                var (start, data) = _segments[i];
                if (start > next) continue; // still a gap before this one

                _segments.RemoveAt(i);
                int alreadyHave = next - start;
                if (alreadyHave < data.Length)
                {
                    output.AddRange(data[alreadyHave..]);
                    next += data.Length - alreadyHave;
                }
                progressed = true;
            }
        }
        return output.ToArray();
    }
}
