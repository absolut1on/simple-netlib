namespace SimpleNetSockets;

/// <summary>An IPv4 address. <see cref="Value"/> reads left to right: 127.0.0.1 is 0x7F000001.</summary>
public readonly record struct IPv4Address
{
    public static readonly IPv4Address Any = new(0, 0, 0, 0);
    public static readonly IPv4Address Loopback = new(127, 0, 0, 1);

    public uint Value { get; }

    public IPv4Address(uint value) => Value = value;

    public IPv4Address(byte a, byte b, byte c, byte d)
        : this((uint)a << 24 | (uint)b << 16 | (uint)c << 8 | d) { }

    public static IPv4Address FromBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 4) throw new ArgumentException("An IPv4 address is exactly 4 bytes.", nameof(bytes));
        return new(bytes[0], bytes[1], bytes[2], bytes[3]);
    }

    /// <summary>The 4 bytes in network order (most significant first).</summary>
    public byte[] GetBytes() => [(byte)(Value >> 24), (byte)(Value >> 16), (byte)(Value >> 8), (byte)Value];

    public static IPv4Address Parse(string text) =>
        TryParse(text, out var address) ? address : throw new FormatException($"'{text}' is not a valid IPv4 address.");

    public static bool TryParse(string text, out IPv4Address address)
    {
        address = default;
        var parts = text.Split('.');
        if (parts.Length != 4) return false;

        uint value = 0;
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3 || !part.All(char.IsAsciiDigit)) return false;
            int octet = int.Parse(part);
            if (octet > 255) return false;
            value = value << 8 | (uint)octet;
        }

        address = new IPv4Address(value);
        return true;
    }

    public override string ToString() => $"{Value >> 24}.{(Value >> 16) & 0xFF}.{(Value >> 8) & 0xFF}.{Value & 0xFF}";
}
