namespace SimpleNetSockets;

/// <summary>Errors we care about by name. Values are the Winsock error codes.</summary>
public enum NetError
{
    Unknown = 0,
    AccessDenied = 10013,
    MessageTooLong = 10040,
    AddressInUse = 10048,
    AddressNotAvailable = 10049,
    ConnectionAborted = 10053,
    ConnectionReset = 10054,
    TimedOut = 10060,
    ConnectionRefused = 10061,
}

public sealed class NetException : Exception
{
    public NetError Error { get; }
    public int NativeCode { get; }

    public NetException(int nativeCode)
        : this(nativeCode, Enum.IsDefined(typeof(NetError), nativeCode) ? (NetError)nativeCode : NetError.Unknown) { }

    private NetException(int nativeCode, NetError error) : base($"Winsock error {nativeCode} ({error}).")
    {
        NativeCode = nativeCode;
        Error = error;
    }
}
