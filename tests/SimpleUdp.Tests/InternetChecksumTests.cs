using SimpleNetSockets;
using SimpleUdp;

namespace SimpleUdp.Tests;

public class InternetChecksumTests
{
    [Test]
    public void Matches_the_RFC_1071_worked_example()
    {
        // RFC 1071 section 3: these bytes sum to 0xDDF2, so the checksum is its complement.
        byte[] data = [0x00, 0x01, 0xF2, 0x03, 0xF4, 0xF5, 0xF6, 0xF7];
        Assert.That(InternetChecksum.Compute(data), Is.EqualTo(0x220D));
    }

    [Test]
    public void Odd_length_is_padded_with_a_zero_byte()
    {
        Assert.That(InternetChecksum.Compute([0x01]), Is.EqualTo(0xFEFF));
    }

    [Test]
    public void Empty_data_checksums_to_all_ones()
    {
        Assert.That(InternetChecksum.Compute([]), Is.EqualTo(0xFFFF));
    }

    [Test]
    public void Data_including_its_own_checksum_verifies_to_zero()
    {
        byte[] data = [0x00, 0x01, 0xF2, 0x03, 0xF4, 0xF5, 0xF6, 0xF7, 0x22, 0x0D];
        Assert.That(InternetChecksum.Compute(data), Is.Zero);
    }

    [Test]
    public void Summing_in_pieces_equals_summing_at_once()
    {
        byte[] data = [0x00, 0x01, 0xF2, 0x03, 0xF4, 0xF5, 0xF6, 0xF7];
        uint sum = InternetChecksum.Add(0, data.AsSpan(0, 4));
        sum = InternetChecksum.Add(sum, data.AsSpan(4));
        Assert.That(InternetChecksum.Finish(sum), Is.EqualTo(InternetChecksum.Compute(data)));
    }

    [Test]
    public void Pseudo_header_sum_covers_addresses_protocol_and_length()
    {
        // 7F00 + 0001 + 7F00 + 0001 + 0011 + 000A = 0xFE1D, complemented = 0x01E2
        uint sum = InternetChecksum.PseudoHeaderSum(IPv4Address.Loopback, IPv4Address.Loopback, 17, 10);
        Assert.That(InternetChecksum.Finish(sum), Is.EqualTo(0x01E2));
    }
}
