namespace SimpleTcp;

/// <summary>The connection states of RFC 9293 3.3.2 (LISTEN lives in <see cref="TcpServer"/>).</summary>
public enum TcpState
{
    Closed,
    SynSent,
    SynReceived,
    Established,
    FinWait1,  // we sent FIN, waiting for its ACK
    FinWait2,  // our FIN is ACKed, waiting for the peer's FIN
    CloseWait, // the peer sent FIN, waiting for our application to close
    Closing,   // both sent FIN at the same time, waiting for the ACK of ours
    LastAck,   // the peer closed first, then we did; waiting for the ACK of our FIN
    TimeWait,  // all done; lingering so a lost final ACK can be resent and old segments die out
}

/// <param name="InitialRtoMs">Retransmission timeout before any round trip is measured (RFC 6298 says 1 second).</param>
/// <param name="MaxRetries">Retransmissions in a row without progress before giving up on the connection.</param>
/// <param name="Mss">Largest payload we accept per segment; sent to the peer in our SYN.</param>
/// <param name="ReceiveWindow">Receive buffer size. The window we advertise is whatever part of it is free.</param>
/// <param name="MinRtoMs">Floor for the measured timeout (RFC 6298 says 1 second; lower is fine for tests).</param>
/// <param name="MaxRtoMs">Ceiling for the timeout, including backoff.</param>
/// <param name="TimeWaitMs">How long TIME-WAIT lasts. RFC 9293 says 2 x MSL = 4 minutes; Linux uses 60 seconds.</param>
/// <param name="SendBufferSize">Bytes Send may queue before it blocks (sent-but-unacknowledged plus not-yet-sent).</param>
public sealed record TcpSettings(
    int InitialRtoMs = 1000,
    int MaxRetries = 5,
    ushort Mss = 1400,
    ushort ReceiveWindow = 65535,
    int MinRtoMs = 1000,
    int MaxRtoMs = 60_000,
    int TimeWaitMs = 60_000,
    int SendBufferSize = 64 * 1024);
