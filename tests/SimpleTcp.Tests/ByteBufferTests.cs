using SimpleTcp;

namespace SimpleTcp.Tests;

public class ByteBufferTests
{
    [Test]
    public void Reads_back_what_was_appended_in_order()
    {
        var buffer = new ByteBuffer();
        buffer.Append([1, 2, 3]);
        buffer.Append([4, 5]);

        var output = new byte[10];
        int n = buffer.Read(output);

        Assert.Multiple(() =>
        {
            Assert.That(output[..n], Is.EqualTo(new byte[] { 1, 2, 3, 4, 5 }));
            Assert.That(buffer.Count, Is.Zero);
        });
    }

    [Test]
    public void Read_takes_at_most_the_destination_size_and_keeps_the_rest()
    {
        var buffer = new ByteBuffer();
        buffer.Append([1, 2, 3, 4, 5]);

        var first = new byte[2];
        buffer.Read(first);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That(buffer.Count, Is.EqualTo(3));
            Assert.That(buffer.Peek(0, 3).ToArray(), Is.EqualTo(new byte[] { 3, 4, 5 }));
        });
    }

    [Test]
    public void Peek_at_an_offset_does_not_consume()
    {
        var buffer = new ByteBuffer();
        buffer.Append([1, 2, 3, 4, 5]);

        Assert.Multiple(() =>
        {
            Assert.That(buffer.Peek(2, 2).ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
            Assert.That(buffer.Count, Is.EqualTo(5));
        });
    }

    [Test]
    public void Discard_drops_from_the_front()
    {
        var buffer = new ByteBuffer();
        buffer.Append([1, 2, 3, 4, 5]);
        buffer.Discard(3);

        Assert.That(buffer.Peek(0, buffer.Count).ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
    }

    [Test]
    public void Survives_many_appends_and_discards_past_its_initial_size()
    {
        var buffer = new ByteBuffer();
        var expected = new Queue<byte>();
        var random = new Random(7);

        for (int round = 0; round < 2000; round++)
        {
            var chunk = new byte[random.Next(1, 700)];
            random.NextBytes(chunk);
            buffer.Append(chunk);
            foreach (var b in chunk) expected.Enqueue(b);

            int drop = random.Next(0, buffer.Count + 1);
            buffer.Discard(drop);
            for (int i = 0; i < drop; i++) expected.Dequeue();
        }

        Assert.That(buffer.Peek(0, buffer.Count).ToArray(), Is.EqualTo(expected.ToArray()));
    }

    [Test]
    public void Out_of_range_requests_throw()
    {
        var buffer = new ByteBuffer();
        buffer.Append([1, 2, 3]);

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Discard(4));
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Peek(2, 2));
        });
    }
}
