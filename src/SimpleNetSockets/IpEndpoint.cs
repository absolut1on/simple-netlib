namespace SimpleNetSockets;

public readonly record struct IpEndpoint(IPv4Address Address, ushort Port)
{
    public override string ToString() => $"{Address}:{Port}";
}
