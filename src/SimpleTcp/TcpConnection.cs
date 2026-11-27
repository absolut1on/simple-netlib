using SimpleNetSockets;
using static SimpleTcp.TcpStack;

namespace SimpleTcp;

/// <summary>
/// One TCP connection and its control block (RFC 9293 3.3.1). Public members take the stack's
/// Gate; everything internal or private runs with it already held.
/// </summary>
public sealed class TcpConnection
{
    private const ushort DefaultMss = 536; // RFC 9293 3.7.1: assume this when the peer sends no MSS option

    private readonly TcpStack _stack;
    private readonly TcpServer? _listener; // set for connections opened by a peer's SYN
    private volatile TcpState _state = TcpState.Closed;

    // Send sequence space: ISS = our first number, UNA = oldest unacknowledged, NXT = next to send,
    // MAX = highest ever sent (NXT goes back to UNA on a timeout; MAX doesn't).
    // WL1/WL2 = seq/ack of the segment that last set the window, so older segments can't shrink it.
    private SeqNum _iss, _sndUna, _sndNxt, _sndMax, _sndWl1, _sndWl2;
    private ushort _sndWnd, _peerMss = DefaultMss;
    // Receive sequence space: IRS = peer's first number, NXT = next we expect.
    private SeqNum _irs, _rcvNxt;

    // Bytes from SND.UNA onward: sent-but-unacknowledged, then not-yet-sent. Capped at SendBufferSize.
    private readonly ByteBuffer _sendBuffer = new();
    // Bytes received in order that the application hasn't read yet. Capped at ReceiveWindow:
    // the window we advertise is the free space, so the peer can never overfill it.
    private readonly ByteBuffer _receiveBuffer = new();
    // RCV.NXT + window in the last segment we sent: the furthest byte the peer believes it may send.
    private SeqNum _advertisedEdge;

    // Persist timer (RFC 9293 3.8.6.1): while the peer's window is 0, probe it now and then so
    // we hear when it opens, even if the ACK announcing that gets lost.
    private long _probeAt = long.MaxValue;
    private int _probeIntervalMs;
    // Bytes received after a gap, waiting for the gap to fill.
    private readonly ReassemblyQueue _reassembly = new();

    // Closing. Our FIN goes right after the last queued byte; the peer's FIN may arrive before
    // data that's still missing, so we remember where it sits until RCV.NXT gets there.
    private SeqNum? _finSeq;
    private SeqNum? _peerFinAt;
    private bool _peerFinReceived;
    private long _timeWaitUntil;

    // Created once the peer's MSS is known.
    private CongestionControl _congestion = null!;

    // One retransmission timer for whatever is outstanding: SYN, SYN-ACK, data or FIN (RFC 6298).
    private readonly RtoEstimator _rto;
    private long _retransmitAt = long.MaxValue;
    private int _retries;
    // Round-trip timing of one segment at a time: sampled when the ACK reaches _timedEnd.
    private SeqNum? _timedEnd;
    private long _timedAt;

    internal ConnectionKey Key { get; }
    internal NetError? Error { get; private set; }

    public TcpState State => _state;
    public ushort LocalPort => Key.LocalPort;
    public IpEndpoint RemoteHost => Key.RemoteHost;
    public ushort RemotePort => Key.RemotePort;

    internal TcpConnection(TcpStack stack, ConnectionKey key, TcpServer? listener)
    {
        _stack = stack;
        Key = key;
        _listener = listener;
        var settings = stack.Settings;
        _rto = new RtoEstimator(settings.InitialRtoMs, settings.MinRtoMs, settings.MaxRtoMs, TickMs);
    }

    /// <summary>Free space in the receive buffer, which is what we let the peer send.</summary>
    private ushort ReceiveWindow => (ushort)Math.Max(0, _stack.Settings.ReceiveWindow - _receiveBuffer.Count);

    // States where we may still put data or our FIN on the wire, and where the peer may still send data.
    private bool CanTransmit => _state is TcpState.Established or TcpState.CloseWait
        or TcpState.FinWait1 or TcpState.Closing or TcpState.LastAck;
    private bool PeerMaySend => _state is TcpState.Established or TcpState.FinWait1 or TcpState.FinWait2;

    // ---- Application API ----

    public TcpStream GetStream() => new(this);

    /// <summary>
    /// Queues bytes for sending and sends as much as the peer's window allows right away. Blocks while
    /// the send buffer is full. Throws TimedOut after <paramref name="timeoutMs"/> (-1 = forever);
    /// by then some of the bytes may already be queued.
    /// </summary>
    public void Send(ReadOnlySpan<byte> data, int timeoutMs = Timeout.Infinite)
    {
        lock (_stack.Gate)
        {
            long deadline = timeoutMs < 0 ? long.MaxValue : Environment.TickCount64 + timeoutMs;
            int queued = 0;
            while (true)
            {
                if (Error is { } error) throw new NetException((int)error);
                if (_state is not (TcpState.Established or TcpState.CloseWait))
                    throw new InvalidOperationException($"Cannot send in state {_state}.");

                int room = _stack.Settings.SendBufferSize - _sendBuffer.Count;
                int take = Math.Min(room, data.Length - queued);
                if (take > 0)
                {
                    _sendBuffer.Append(data.Slice(queued, take));
                    queued += take;
                    TrySend();
                }
                if (queued == data.Length) return;

                int left = timeoutMs < 0 ? -1 : (int)Math.Max(0, deadline - Environment.TickCount64);
                _stack.WaitUntil(() => _sendBuffer.Count < _stack.Settings.SendBufferSize || Error is not null
                    || _state is not (TcpState.Established or TcpState.CloseWait), left);
            }
        }
    }

    /// <summary>
    /// Waits for at least one byte and returns up to buffer.Length of them. Returns 0 once the peer
    /// has closed and everything it sent has been read. -1 waits forever. Throws TimedOut.
    /// </summary>
    public int Receive(Span<byte> buffer, int timeoutMs)
    {
        if (buffer.IsEmpty) return 0;
        lock (_stack.Gate)
        {
            _stack.WaitUntil(() => _receiveBuffer.Count > 0 || _peerFinReceived || Error is not null, timeoutMs);
            if (_receiveBuffer.Count > 0)
            {
                int read = _receiveBuffer.Read(buffer);
                MaybeAnnounceWindow();
                return read;
            }
            if (Error is { } error) throw new NetException((int)error);
            return 0;
        }
    }

    // Reading freed space. Tell the peer, but only once the window has grown by at least
    // min(half the buffer, one MSS): announcing every few bytes would make the peer send
    // tiny segments ("silly window syndrome", RFC 9293 3.8.6.2.2).
    private void MaybeAnnounceWindow()
    {
        if (!PeerMaySend) return;
        int growth = (_rcvNxt + ReceiveWindow) - _advertisedEdge;
        if (growth >= Math.Min(_stack.Settings.ReceiveWindow / 2, _stack.Settings.Mss))
            SendAck();
    }

    /// <summary>
    /// Graceful close: no more sending from our side. Queued data is still delivered, then our FIN.
    /// Receiving keeps working until the peer closes too. Returns without waiting.
    /// </summary>
    public void Close()
    {
        lock (_stack.Gate)
        {
            switch (_state)
            {
                case TcpState.Established: _state = TcpState.FinWait1; break;
                case TcpState.CloseWait: _state = TcpState.LastAck; break;
                default: return; // already closing or closed
            }
            _finSeq = _sndUna + _sendBuffer.Count;
            TrySend();
        }
    }

    /// <summary>Hard close: tell the peer with a RST and drop everything, sent or not.</summary>
    public void Abort()
    {
        lock (_stack.Gate)
        {
            if (_state == TcpState.Closed) return;
            if (_state != TcpState.SynSent)
                _stack.SendReset(Key, _sndNxt, default, TcpFlags.Rst);
            Fail(NetError.ConnectionAborted);
        }
    }

    // ---- Opening ----

    internal void OpenActive()
    {
        StartSequenceSpace();
        _state = TcpState.SynSent;
        SendSyn();
    }

    internal void OpenPassive(TcpSegment syn)
    {
        LearnPeer(syn);
        StartSequenceSpace();
        _state = TcpState.SynReceived;
        SendSynAck();
    }

    // Our SYN takes up one sequence number, so data starts at ISS + 1.
    private void StartSequenceSpace()
    {
        _iss = NewInitialSequence();
        _sndUna = _iss;
        _sndNxt = _sndMax = _iss + 1;
        StartTiming(_sndMax);
        ArmTimer();
    }

    private void LearnPeer(TcpSegment syn)
    {
        _irs = syn.Sequence;
        _rcvNxt = syn.Sequence + 1;
        _peerMss = syn.Mss ?? DefaultMss;
        _congestion = new CongestionControl(_peerMss);
    }

    private void BecomeEstablished(TcpSegment segment)
    {
        _sndUna = segment.Acknowledgment;
        OnProgress(segment.Acknowledgment);
        SetSendWindow(segment);
        _state = TcpState.Established;
        _stack.WakeWaiters();
    }

    // ---- Incoming segments (RFC 9293 3.10.7) ----

    internal void OnSegment(TcpSegment segment)
    {
        if (_state == TcpState.SynSent) OnSegmentInSynSent(segment);
        else OnSegmentSynchronized(segment);
    }

    private void OnSegmentInSynSent(TcpSegment segment)
    {
        bool hasAck = segment.Flags.HasFlag(TcpFlags.Ack);
        if (hasAck && (segment.Acknowledgment <= _iss || segment.Acknowledgment > _sndNxt))
        {
            // Acknowledges something we never sent: probably an old connection's segment.
            if (!segment.Flags.HasFlag(TcpFlags.Rst))
                _stack.SendReset(Key, segment.Acknowledgment, default, TcpFlags.Rst);
            return;
        }

        if (segment.Flags.HasFlag(TcpFlags.Rst))
        {
            // Only believe a RST that acknowledges our SYN; anyone could forge one without the ACK.
            if (hasAck) Fail(NetError.ConnectionRefused);
            return;
        }

        // shortcut: simultaneous open (a SYN without ACK while we're in SYN-SENT) is not supported; dropped.
        if (segment.Flags.HasFlag(TcpFlags.Syn) && hasAck)
        {
            LearnPeer(segment);
            BecomeEstablished(segment);
            SendAck();
        }
    }

    private void OnSegmentSynchronized(TcpSegment segment)
    {
        // 1. Is it inside our receive window?
        if (!IsAcceptable(segment))
        {
            // The peer retransmitted its SYN: our SYN-ACK was lost, so resend it right away.
            if (_state == TcpState.SynReceived && segment.Flags.HasFlag(TcpFlags.Syn) && segment.Sequence == _irs)
                SendSynAck();
            // Otherwise an ACK tells the peer where we really are. This also answers a lost final
            // handshake ACK, already-received data, and a retransmitted FIN in TIME-WAIT.
            else if (!segment.Flags.HasFlag(TcpFlags.Rst))
                SendAck();
            return;
        }

        // 2. Reset.
        if (segment.Flags.HasFlag(TcpFlags.Rst))
        {
            switch (_state)
            {
                case TcpState.TimeWait:
                    break; // RFC 1337: ignore, or a stray RST could cut TIME-WAIT short
                case TcpState.SynReceived when _listener is not null:
                    Forget(); // passive open: the listener simply carries on
                    break;
                case TcpState.Closing or TcpState.LastAck:
                    Finish(); // we were closing anyway
                    break;
                default:
                    Fail(NetError.ConnectionReset);
                    break;
            }
            return;
        }

        // 4. A SYN inside the window is never legitimate here: challenge ACK (RFC 5961 4.2).
        if (segment.Flags.HasFlag(TcpFlags.Syn))
        {
            SendAck();
            return;
        }

        // 5. Acknowledgment.
        if (!segment.Flags.HasFlag(TcpFlags.Ack)) return;

        if (_state == TcpState.SynReceived)
        {
            if (segment.Acknowledgment <= _sndUna || segment.Acknowledgment > _sndNxt)
            {
                _stack.SendReset(Key, segment.Acknowledgment, default, TcpFlags.Rst);
                return;
            }
            BecomeEstablished(segment);
            _listener?.Enqueue(this);
            // Keep going: this ACK may carry data too.
        }

        if (segment.Acknowledgment > _sndMax)
        {
            SendAck(); // acknowledges bytes we never sent
            return;
        }
        if (segment.Acknowledgment >= _sndUna)
        {
            // RFC 5681 2: a duplicate ACK acknowledges nothing new, carries nothing, leaves the window
            // alone, and arrives while data is outstanding. Window updates and probe replies don't count.
            bool duplicate = segment.Acknowledgment == _sndUna && segment.SequenceLength == 0
                && segment.Window == _sndWnd && _sndMax > _sndUna;

            if (segment.Acknowledgment > _sndUna)
            {
                int acked = segment.Acknowledgment - _sndUna;
                // The ACK can cover our FIN too, which takes a sequence number but no buffer space.
                _sendBuffer.Discard(Math.Min(acked, _sendBuffer.Count));
                _sndUna = segment.Acknowledgment;
                OnProgress(segment.Acknowledgment);
                if (_congestion.OnNewAck(acked, segment.Acknowledgment, _sndMax - _sndUna))
                    RetransmitFirst();
                _stack.WakeWaiters(); // a blocked Send may have room now
            }
            else if (duplicate && _congestion.OnDuplicateAck(_sndMax - _sndUna, _sndMax))
            {
                RetransmitFirst(); // fast retransmit: don't wait for the timer
            }
            UpdateSendWindow(segment);
        }
        // An older ACK (below SND.UNA) is a duplicate: ignore it but still take any data.

        if (_finSeq is { } fin && _sndUna > fin) // our FIN is acknowledged
        {
            switch (_state)
            {
                case TcpState.FinWait1: _state = TcpState.FinWait2; break;
                case TcpState.Closing: EnterTimeWait(); break;
                case TcpState.LastAck: Finish(); return;
            }
        }

        // 7. Data, and 8. FIN.
        if (PeerMaySend)
        {
            bool fitsWindow = segment.Payload.Length == 0 || ReceiveData(segment);
            // A FIN past the window's edge didn't arrive as far as we're concerned; the peer will resend it.
            if (segment.Flags.HasFlag(TcpFlags.Fin) && fitsWindow)
            {
                _peerFinAt ??= segment.Sequence + segment.Payload.Length;
                if (!TryTakePeerFin()) SendAck(); // FIN arrived ahead of missing data: duplicate ACK
            }
        }

        TrySend();
    }

    // RFC 9293 3.10.7.4, the four cases of segment length vs receive window.
    private bool IsAcceptable(TcpSegment segment)
    {
        int length = segment.SequenceLength;
        bool InWindow(SeqNum n) => n >= _rcvNxt && n < _rcvNxt + ReceiveWindow;

        if (length == 0)
            return ReceiveWindow == 0 ? segment.Sequence == _rcvNxt : InWindow(segment.Sequence);
        return ReceiveWindow != 0 && (InWindow(segment.Sequence) || InWindow(segment.Sequence + (length - 1)));
    }

    /// <summary>Takes the segment's bytes, cut at the window's right edge. False if some were cut.</summary>
    private bool ReceiveData(TcpSegment segment)
    {
        var payload = segment.Payload;
        int insideWindow = (_rcvNxt + ReceiveWindow) - segment.Sequence;
        bool fits = insideWindow >= payload.Length;
        if (!fits) payload = payload[..Math.Max(insideWindow, 0)];

        _reassembly.Add(segment.Sequence, payload);
        var ready = _reassembly.TakeFrom(_rcvNxt);
        if (ready.Length > 0)
        {
            _receiveBuffer.Append(ready);
            _rcvNxt += ready.Length;
            _stack.WakeWaiters();
        }
        // Either a new cumulative ACK, or, if this segment came after a gap, a duplicate ACK
        // that tells the sender what's still missing.
        SendAck();
        TryTakePeerFin(); // a FIN that was waiting for this data
        return fits;
    }

    /// <summary>Takes the peer's FIN once every byte before it has arrived. True if taken.</summary>
    private bool TryTakePeerFin()
    {
        if (_peerFinReceived || _peerFinAt is not { } fin || _rcvNxt != fin) return false;

        _rcvNxt = fin + 1;
        _peerFinReceived = true;
        SendAck();
        switch (_state)
        {
            case TcpState.Established: _state = TcpState.CloseWait; break;
            case TcpState.FinWait1: _state = TcpState.Closing; break; // our FIN isn't ACKed yet
            case TcpState.FinWait2: EnterTimeWait(); break;
        }
        _stack.WakeWaiters(); // Receive can now return 0
        return true;
    }

    // ---- Sending data ----

    private void SetSendWindow(TcpSegment segment)
    {
        _sndWnd = segment.Window;
        _sndWl1 = segment.Sequence;
        _sndWl2 = segment.Acknowledgment;
    }

    // RFC 9293 3.10.7.4: only a segment at least as new as the last window update may change the window.
    private void UpdateSendWindow(TcpSegment segment)
    {
        if (_sndWl1 < segment.Sequence || (_sndWl1 == segment.Sequence && _sndWl2 <= segment.Acknowledgment))
            SetSendWindow(segment);
    }

    /// <summary>
    /// Sends unsent bytes in MSS-sized segments while both the peer's window and the congestion
    /// window have room, then our FIN if due.
    /// </summary>
    private void TrySend()
    {
        if (!CanTransmit) return;
        int window = Math.Min(_sndWnd, _congestion.Cwnd);
        while (true)
        {
            int inFlight = _sndNxt - _sndUna;
            int unsent = _sendBuffer.Count - inFlight;
            int length = Math.Min(Math.Min(unsent, window - inFlight), _peerMss);
            if (length <= 0) break;

            var payload = _sendBuffer.Peek(inFlight, length).ToArray();
            var flags = TcpFlags.Ack | (length == unsent ? TcpFlags.Psh : TcpFlags.None);
            Transmit(_sndNxt, _rcvNxt, flags, null, payload);
            Sent(_sndNxt + length);
        }
        // shortcut: no sender-side silly-window avoidance (Nagle); small writes go out as small segments.

        // All data is out: the FIN goes next. It takes a sequence number, so it's retransmitted like data.
        if (_finSeq is { } fin && _sndNxt == fin)
        {
            SendControl(fin, _rcvNxt, TcpFlags.Fin | TcpFlags.Ack, null);
            Sent(fin + 1);
        }

        // Data waiting, nothing in flight, and the peer's window is shut: nothing will ever ACK us,
        // so switch from the retransmission timer to the persist timer.
        if (_sndWnd == 0 && _sndNxt == _sndUna && _sendBuffer.Count > 0)
        {
            StopTimer();
            if (_probeAt == long.MaxValue)
            {
                _probeIntervalMs = _rto.RtoMs;
                _probeAt = Environment.TickCount64 + _probeIntervalMs;
            }
        }
        else
        {
            _probeAt = long.MaxValue;
        }
    }

    /// <summary>Resends the oldest unacknowledged segment (data, or our FIN) without touching SND.NXT.</summary>
    private void RetransmitFirst()
    {
        _timedEnd = null; // Karn: don't time a segment we've sent twice
        int length = Math.Min(Math.Min(_sndMax - _sndUna, _sendBuffer.Count), _peerMss);
        if (length > 0)
            Transmit(_sndUna, _rcvNxt, TcpFlags.Ack, null, _sendBuffer.Peek(0, length).ToArray());
        else if (_finSeq is { } fin && _sndUna == fin)
            SendControl(fin, _rcvNxt, TcpFlags.Fin | TcpFlags.Ack, null);
    }

    private void Sent(SeqNum end)
    {
        if (end > _sndMax)
        {
            if (_timedEnd is null) StartTiming(end); // only time new data (Karn's algorithm)
            _sndMax = end;
        }
        _sndNxt = end;
        if (_retransmitAt == long.MaxValue) ArmTimer();
    }

    // ---- Timers ----

    private void StartTiming(SeqNum end)
    {
        _timedEnd = end;
        _timedAt = Environment.TickCount64;
    }

    private void ArmTimer() => _retransmitAt = Environment.TickCount64 + _rto.RtoMs;

    private void StopTimer() => _retransmitAt = long.MaxValue;

    /// <summary>SND.UNA just moved forward to <paramref name="ack"/>.</summary>
    private void OnProgress(SeqNum ack)
    {
        if (_timedEnd is { } end && ack >= end)
        {
            _rto.AddSample(Environment.TickCount64 - _timedAt);
            _timedEnd = null;
        }
        _retries = 0;
        // After a go-back, the peer may acknowledge originals we haven't resent yet.
        if (_sndNxt < _sndUna) _sndNxt = _sndUna;
        if (_sndUna == _sndMax) StopTimer();
        else ArmTimer(); // RFC 6298 5.3: restart for the remaining outstanding data
    }

    private void EnterTimeWait()
    {
        _state = TcpState.TimeWait;
        StopTimer();
        _timeWaitUntil = Environment.TickCount64 + _stack.Settings.TimeWaitMs;
    }

    internal void OnTick(long now)
    {
        if (_state == TcpState.TimeWait)
        {
            if (now >= _timeWaitUntil) Finish();
            return;
        }

        if (now >= _probeAt)
        {
            // An already-acknowledged sequence number is outside the peer's window, so it must answer
            // with an ACK carrying its current window (the way Linux probes). No data is used up.
            // shortcut: probes never give up, so a peer that vanishes during a zero window keeps us probing.
            SendControl(_sndUna + -1, _rcvNxt, TcpFlags.Ack, null);
            _probeIntervalMs = Math.Min(_probeIntervalMs * 2, _stack.Settings.MaxRtoMs);
            _probeAt = now + _probeIntervalMs;
        }

        if (now < _retransmitAt) return;

        if (_retries == _stack.Settings.MaxRetries)
        {
            if (_state == TcpState.SynReceived && _listener is not null) Forget(); // half-open: just disappear
            else Fail(NetError.TimedOut);
            return;
        }

        _retries++;
        _rto.Backoff();
        _timedEnd = null; // Karn: an ACK now can't tell us which transmission it answers
        _retransmitAt = now + _rto.RtoMs;

        if (_state == TcpState.SynSent) SendSyn();
        else if (_state == TcpState.SynReceived) SendSynAck();
        else if (CanTransmit)
        {
            // Go back: resend everything outstanding from the oldest unacknowledged byte.
            // If the window has shut meanwhile, TrySend switches to probing instead.
            _congestion.OnTimeout(_sndMax - _sndUna); // back to one segment, then slow start
            _sndNxt = _sndUna;
            TrySend();
        }
        // shortcut: FIN-WAIT-2 has no timer, so a peer that never closes keeps us there forever
        // (Linux gives up after 60 s, see tcp_fin_timeout).
    }

    // ---- Outgoing control segments ----

    private void SendSyn() => SendControl(_iss, default, TcpFlags.Syn, _stack.Settings.Mss);
    private void SendSynAck() => SendControl(_iss, _rcvNxt, TcpFlags.Syn | TcpFlags.Ack, _stack.Settings.Mss);
    private void SendAck() => SendControl(_sndNxt, _rcvNxt, TcpFlags.Ack, null);

    private void SendControl(SeqNum sequence, SeqNum acknowledgment, TcpFlags flags, ushort? mss) =>
        Transmit(sequence, acknowledgment, flags, mss, []);

    // Every segment we send advertises our current window; remember how far it lets the peer go.
    private void Transmit(SeqNum sequence, SeqNum acknowledgment, TcpFlags flags, ushort? mss, byte[] payload)
    {
        ushort window = ReceiveWindow;
        _advertisedEdge = _rcvNxt + window;
        _stack.Send(new TcpSegment(LocalPort, RemotePort, sequence, acknowledgment, flags, window, mss, payload), RemoteHost);
    }

    // ---- Ending ----

    private void Forget()
    {
        StopTimer();
        _stack.Forget(this);
    }

    /// <summary>Normal end of a closed connection.</summary>
    private void Finish()
    {
        _state = TcpState.Closed;
        Forget();
        _stack.WakeWaiters();
    }

    internal void Fail(NetError error)
    {
        Error = error;
        Finish();
    }
}
