using SimpleTcp;

namespace SimpleTcp.Tests;

public class ReassemblyQueueTests
{
    private static SeqNum S(uint n) => new(n);

    [Test]
    public void An_in_order_segment_comes_straight_out()
    {
        var queue = new ReassemblyQueue();
        queue.Add(S(10), [1, 2]);
        Assert.That(queue.TakeFrom(S(10)), Is.EqualTo(new byte[] { 1, 2 }));
    }

    [Test]
    public void A_segment_after_a_gap_waits_until_the_gap_is_filled()
    {
        var queue = new ReassemblyQueue();
        queue.Add(S(12), [3]);
        var beforeGapFilled = queue.TakeFrom(S(10));
        queue.Add(S(10), [1, 2]);

        Assert.Multiple(() =>
        {
            Assert.That(beforeGapFilled, Is.Empty);
            Assert.That(queue.TakeFrom(S(10)), Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public void Overlaps_and_duplicates_are_merged_once()
    {
        var queue = new ReassemblyQueue();
        queue.Add(S(10), [1, 2, 3]);
        queue.Add(S(11), [2, 3, 4]);
        queue.Add(S(10), [1, 2, 3]);

        Assert.Multiple(() =>
        {
            Assert.That(queue.TakeFrom(S(10)), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
            Assert.That(queue.Count, Is.Zero);
        });
    }

    [Test]
    public void Segments_entirely_before_next_are_thrown_away()
    {
        var queue = new ReassemblyQueue();
        queue.Add(S(5), [9]);

        Assert.Multiple(() =>
        {
            Assert.That(queue.TakeFrom(S(10)), Is.Empty);
            Assert.That(queue.Count, Is.Zero);
        });
    }

    [Test]
    public void Works_across_the_sequence_number_wrap()
    {
        var queue = new ReassemblyQueue();
        queue.Add(S(0), [3]);
        queue.Add(S(uint.MaxValue - 1), [1, 2]);

        Assert.That(queue.TakeFrom(S(uint.MaxValue - 1)), Is.EqualTo(new byte[] { 1, 2, 3 }));
    }
}
