using System.Buffers.Binary;
using SimpleNetSockets;
using SimpleTcp;
using SimpleUdp;

namespace SimpleTcp.Tests;

public class TcpSegmentTests
{
    private static readonly IPv4Address Here = IPv4Address.Loopback;

    private static TcpSegment Syn() => new(40000, 80, new SeqNum(1), new SeqNum(0), TcpFlags.Syn, 65535, Mss: 1460, Payload: []);

    [Test]
    public void Syn_with_MSS_matches_a_hand_computed_segment()
    {
        byte[] expected =
        [
            0x9C, 0x40, 0x00, 0x50,             // ports 40000 -> 80
            0x00, 0x00, 0x00, 0x01,             // seq 1
            0x00, 0x00, 0x00, 0x00,             // ack 0
            0x60, 0x02, 0xFF, 0xFF,             // 24-byte header, SYN, window 65535
            0xFD, 0x92, 0x00, 0x00,             // checksum (worked out by hand), urgent 0
            0x02, 0x04, 0x05, 0xB4,             // MSS option: 1460
        ];

        Assert.That(Syn().ToBytes(Here, Here), Is.EqualTo(expected));
    }

    [Test]
    public void ToBytes_then_parse_round_trips()
    {
        var segment = new TcpSegment(1234, 5678, new SeqNum(0xFFFF_FFF0), new SeqNum(42),
            TcpFlags.Ack | TcpFlags.Psh | TcpFlags.Fin, 1000, Mss: null, Payload: [1, 2, 3]);

        bool ok = TcpSegment.TryParse(segment.ToBytes(Here, Here), Here, Here, out var parsed);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(parsed!.SourcePort, Is.EqualTo(1234));
            Assert.That(parsed.DestinationPort, Is.EqualTo(5678));
            Assert.That(parsed.Sequence, Is.EqualTo(new SeqNum(0xFFFF_FFF0)));
            Assert.That(parsed.Acknowledgment, Is.EqualTo(new SeqNum(42)));
            Assert.That(parsed.Flags, Is.EqualTo(TcpFlags.Ack | TcpFlags.Psh | TcpFlags.Fin));
            Assert.That(parsed.Window, Is.EqualTo(1000));
            Assert.That(parsed.Mss, Is.Null);
            Assert.That(parsed.Payload, Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public void Parse_reads_the_MSS_option()
    {
        TcpSegment.TryParse(Syn().ToBytes(Here, Here), Here, Here, out var parsed);
        Assert.That(parsed!.Mss, Is.EqualTo(1460));
    }

    [Test]
    public void Parse_rejects_a_corrupted_segment()
    {
        byte[] bytes = Syn().ToBytes(Here, Here);
        bytes[5] ^= 0x01;
        Assert.That(TcpSegment.TryParse(bytes, Here, Here, out _), Is.False);
    }

    [Test]
    public void Parse_rejects_a_segment_meant_for_another_address()
    {
        byte[] bytes = Syn().ToBytes(Here, Here);
        Assert.That(TcpSegment.TryParse(bytes, Here, IPv4Address.Parse("10.0.0.1"), out _), Is.False);
    }

    [TestCase(0x40, Description = "data offset 4: smaller than the 20-byte fixed header")]
    [TestCase(0x70, Description = "data offset 7: header claims 28 bytes but only 24 exist")]
    public void Parse_rejects_an_impossible_data_offset(byte offsetByte)
    {
        byte[] bytes = Syn().ToBytes(Here, Here);
        bytes[12] = offsetByte;
        FixChecksum(bytes);
        Assert.That(TcpSegment.TryParse(bytes, Here, Here, out _), Is.False);
    }

    [Test]
    public void Parse_skips_NOPs_and_unknown_options()
    {
        byte[] bytes = Syn().ToBytes(Here, Here);
        // Grow the header to 36 bytes: NOP, NOP, a 10-byte timestamp option (kind 8), then MSS 1460.
        byte[] options = [0x01, 0x01, 0x08, 0x0A, 0, 0, 0, 1, 0, 0, 0, 0, 0x02, 0x04, 0x05, 0xB4];
        byte[] grown = [.. bytes[..20], .. options];
        grown[12] = 0x90; // 9 words = 36 bytes
        FixChecksum(grown);

        bool ok = TcpSegment.TryParse(grown, Here, Here, out var parsed);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(parsed!.Mss, Is.EqualTo(1460));
        });
    }

    [TestCase((byte)0, Description = "option length 0 would loop forever")]
    [TestCase((byte)9, Description = "option runs past the end of the header")]
    public void Parse_rejects_a_malformed_option_length(byte length)
    {
        byte[] bytes = Syn().ToBytes(Here, Here);
        bytes[21] = length;
        FixChecksum(bytes);
        Assert.That(TcpSegment.TryParse(bytes, Here, Here, out _), Is.False);
    }

    [Test]
    public void SYN_and_FIN_each_count_as_one_sequence_number()
    {
        var segment = new TcpSegment(1, 2, new SeqNum(0), new SeqNum(0), TcpFlags.Syn | TcpFlags.Fin, 0, null, [1, 2, 3]);
        Assert.That(segment.SequenceLength, Is.EqualTo(5));
    }

    // For tests that hand-edit a segment: recompute the checksum so only the edit is wrong.
    private static void FixChecksum(byte[] bytes)
    {
        bytes[16] = 0;
        bytes[17] = 0;
        uint sum = InternetChecksum.PseudoHeaderSum(Here, Here, TcpSegment.Protocol, (ushort)bytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), InternetChecksum.Finish(InternetChecksum.Add(sum, bytes)));
    }
}
