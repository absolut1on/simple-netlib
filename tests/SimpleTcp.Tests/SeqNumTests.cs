using SimpleTcp;

namespace SimpleTcp.Tests;

// Sequence numbers wrap at 2^32, so "smaller" means "less than half the circle behind" (RFC 9293 3.4).
public class SeqNumTests
{
    [Test]
    public void Orders_normally_away_from_the_wrap()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new SeqNum(1) < new SeqNum(2), Is.True);
            Assert.That(new SeqNum(2) > new SeqNum(1), Is.True);
            Assert.That(new SeqNum(2) <= new SeqNum(2), Is.True);
            Assert.That(new SeqNum(2) >= new SeqNum(3), Is.False);
        });
    }

    [Test]
    public void Orders_correctly_across_the_wrap()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new SeqNum(uint.MaxValue) < new SeqNum(0), Is.True);
            Assert.That(new SeqNum(5) > new SeqNum(0xFFFF_FFF0), Is.True);
        });
    }

    [Test]
    public void Addition_wraps_around()
    {
        Assert.That(new SeqNum(uint.MaxValue) + 1, Is.EqualTo(new SeqNum(0)));
    }

    [Test]
    public void Difference_is_the_distance_across_the_wrap()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new SeqNum(5) - new SeqNum(uint.MaxValue), Is.EqualTo(6));
            Assert.That(new SeqNum(1) - new SeqNum(4), Is.EqualTo(-3));
        });
    }
}
