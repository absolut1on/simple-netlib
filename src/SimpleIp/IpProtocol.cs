namespace SimpleIp;

/// <summary>The IPv4 "protocol" field: which layer above IP a packet belongs to (IANA protocol numbers).</summary>
public static class IpProtocol
{
    public const byte Icmp = 1;
    public const byte Tcp = 6;
    public const byte Udp = 17;
}
