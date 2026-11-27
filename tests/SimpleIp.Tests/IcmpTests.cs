namespace SimpleIp.Tests;

// RFC 792 echo request / echo reply.
public class IcmpTests
{
    // type 8 (echo request), code 0, checksum, identifier 0x1234, sequence 1, data "hi".
    // Words 0800 + 1234 + 0001 + 6869 = 0x829E, so the checksum is 0x7D61.
    private static byte[] EchoRequest() => [0x08, 0x00, 0x7D, 0x61, 0x12, 0x34, 0x00, 0x01, 0x68, 0x69];

    [Test]
    public void An_echo_request_gets_a_reply_with_the_same_identifier_sequence_and_data()
    {
        bool ok = Icmp.TryMakeEchoReply(EchoRequest(), out var reply);

        // type 0 (echo reply); words 0000 + 1234 + 0001 + 6869 = 0x7A9E, so the checksum is 0x8561.
        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(reply, Is.EqualTo(new byte[] { 0x00, 0x00, 0x85, 0x61, 0x12, 0x34, 0x00, 0x01, 0x68, 0x69 }));
        });
    }

    [Test]
    public void Odd_length_data_still_gets_a_valid_reply()
    {
        byte[] request = [0x08, 0x00, 0, 0, 0x00, 0x07, 0x00, 0x02, 0x61, 0x62, 0x63];
        FixChecksum(request);

        Assert.Multiple(() =>
        {
            Assert.That(Icmp.TryMakeEchoReply(request, out var reply), Is.True);
            Assert.That(InternetChecksum.Compute(reply), Is.Zero, "a valid message sums to zero");
        });
    }

    [Test]
    public void A_corrupted_request_gets_no_reply()
    {
        byte[] request = EchoRequest();
        request[^1] ^= 0xFF;
        Assert.That(Icmp.TryMakeEchoReply(request, out _), Is.False);
    }

    [Test]
    public void Messages_other_than_echo_request_get_no_reply()
    {
        byte[] reply = [0x00, 0x00, 0x85, 0x61, 0x12, 0x34, 0x00, 0x01, 0x68, 0x69];
        Assert.That(Icmp.TryMakeEchoReply(reply, out _), Is.False, "never answer a reply, or two hosts ping-pong forever");
    }

    [Test]
    public void A_message_shorter_than_the_header_is_rejected()
    {
        Assert.That(Icmp.TryMakeEchoReply([0x08, 0x00, 0x00], out _), Is.False);
    }

    [Test]
    public void Destination_unreachable_has_type_3_the_code_and_the_quoted_bytes()
    {
        byte[] quoted = [0x45, 0x00, 0x00, 0x1C, 0xAA, 0xBB];

        byte[] message = Icmp.MakeDestinationUnreachable(Icmp.PortUnreachable, quoted);

        Assert.Multiple(() =>
        {
            Assert.That(message[0], Is.EqualTo(3), "type 3: destination unreachable");
            Assert.That(message[1], Is.EqualTo(3), "code 3: port unreachable");
            Assert.That(message[4..8], Is.EqualTo(new byte[4]), "4 unused bytes");
            Assert.That(message[8..], Is.EqualTo(quoted));
            Assert.That(InternetChecksum.Compute(message), Is.Zero, "checksum is valid");
        });
    }

    private static void FixChecksum(byte[] message)
    {
        message[2] = message[3] = 0;
        ushort checksum = InternetChecksum.Compute(message);
        message[2] = (byte)(checksum >> 8);
        message[3] = (byte)checksum;
    }
}
