# simple-netlib

A TCP/IP stack written from scratch in C#. It doesn't use `System.Net` or any networking library;
the only thing underneath is Windows itself (`ws2_32.dll`), called through hand-written P/Invoke.

It is three libraries stacked on top of each other:

```
 ┌──────────────────────────────────────────────────────────────┐
 │  SimpleTcp          TcpStack · TcpServer · TcpConnection     │  handshake, retransmission, flow and
 │                     TcpStream (a System.IO.Stream)           │  congestion control, graceful close
 ├──────────────────────────────────────────────────────────────┤
 │  SimpleUdp          UdpSocket                                │  our own UDP header + checksum
 ├──────────────────────────────────────────────────────────────┤
 │  SimpleNetSockets   NetSocket · IPv4Address · IpEndpoint     │  hand-written Winsock bindings
 ├──────────────────────────────────────────────────────────────┤
 │  Windows            ws2_32.dll (raw IP sockets)              │
 └──────────────────────────────────────────────────────────────┘
```

Every header, checksum, sequence number, timer and state transition above Windows is our code.
It's a learning project: the point is to see exactly how TCP works by building every piece of it.

## Contents

- [Why does TCP sit on top of UDP?](#why-does-tcp-sit-on-top-of-udp)
- [Requirements](#requirements)
- [Quick start](#quick-start)
- [Using it](#using-it)
- [How it works](#how-it-works)
  - [SimpleNetSockets](#simplenetsockets-talking-to-windows)
  - [SimpleUdp](#simpleudp-our-own-udp)
  - [SimpleTcp](#simpletcp-our-own-tcp)
- [How it was built](#how-it-was-built)
- [Project layout](#project-layout)
- [Limitations](#limitations)
- [References](#references)

## Why does TCP sit on top of UDP?

Normally TCP and UDP are siblings, both sitting directly on IP. Here TCP rides *inside* UDP, because
of one Windows rule: since Windows XP SP2, **raw sockets may not send TCP packets**. UDP over raw
sockets is still allowed.

So SimpleUdp builds real UDP datagrams and sends them as raw IP packets. SimpleTcp builds real TCP
segments (proper header, checksum and all) and carries each one as the payload of one of our
UDP datagrams. In Wireshark you'll see UDP packets with TCP segments inside them.

The cost: real TCP programs (`curl`, a browser) can't talk to our TCP. Our TCP only talks to our TCP.

## Requirements

- Windows (the bottom layer calls `ws2_32.dll`).
- .NET 9 SDK.
- **Administrator** for anything that touches the real network. Raw sockets need it.
  Everything else, including almost all of the TCP tests, runs without it (see
  [testing without Administrator](#testing-without-administrator)).

## Quick start

```powershell
cd simple-netlib
dotnet build
dotnet test                              # 186 tests; the 15 that need Administrator are skipped
```

From an **Administrator** terminal, run the tests that use real sockets:

```powershell
dotnet test --filter Category=Admin
```

Then try the echo demo, also as Administrator, in two terminals:

```powershell
dotnet run --project src/SimpleTcp.Demo -- server 9000
```

```powershell
dotnet run --project src/SimpleTcp.Demo -- client 9000
```

Type lines in the client and they come back from the server. An empty line closes the connection.
The demo uses 127.0.0.1 only. `9000` is the UDP port the server's stack listens on; inside it, the
echo service is on TCP port 7.

## Using it

### TCP

A `TcpStack` is one host. It owns a link (how packets get in and out) and runs one background thread
for incoming segments and timers.

```csharp
using SimpleNetSockets;
using SimpleTcp;

// Server: a stack on UDP 127.0.0.1:9000, listening on TCP port 80.
using var serverStack = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, 9000)));
using var listener = serverStack.Listen(80);

// Client: a stack on any free UDP port, connecting to that server.
using var clientStack = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, 0)));
TcpConnection client = clientStack.Connect(serverStack.LocalHost, 80, timeoutMs: 5000);
TcpConnection server = listener.Accept(timeoutMs: 5000);

client.Send("hello"u8);                          // blocks only if the send buffer is full
var buffer = new byte[1024];
int n = server.Receive(buffer, timeoutMs: 5000); // waits for at least one byte; 0 = peer closed

client.Close();   // graceful: queued data goes first, then FIN
server.Abort();   // or hard: send RST and drop everything
```

A remote host is a link endpoint (IP **and UDP port**, because TCP rides on UDP), and the TCP port is
separate. `stack.LocalHost` is what other stacks connect to.

As a `Stream`, so the standard readers and writers work:

```csharp
using var stream = connection.GetStream();       // disposing it closes the connection
using var reader = new StreamReader(stream);
using var writer = new StreamWriter(stream) { AutoFlush = true };

writer.WriteLine("ping");
string? reply = reader.ReadLine();               // null once the peer closes
```

`TcpStream` supports `ReadTimeout` and `WriteTimeout`. It can't seek.

**Timeouts**: `-1` (`Timeout.Infinite`) waits forever. Running out of time throws
`NetException` with `NetError.TimedOut`.

**Settings**: pass a `TcpSettings` to the stack. Defaults follow the RFCs:

| Setting | Default | Meaning |
|---|---|---|
| `InitialRtoMs` | 1000 | Retransmission timeout before any round trip is measured |
| `MinRtoMs` / `MaxRtoMs` | 1000 / 60000 | Bounds for the measured timeout |
| `MaxRetries` | 5 | Timeouts in a row without progress before the connection fails |
| `Mss` | 1400 | Largest segment payload we accept; told to the peer in our SYN |
| `ReceiveWindow` | 65535 | Receive buffer size; the advertised window is its free part |
| `SendBufferSize` | 65536 | How much `Send` queues before it blocks |
| `TimeWaitMs` | 60000 | How long TIME-WAIT lasts (Linux uses 60 s; the RFC says 4 min) |

### Testing without Administrator

`TcpStack` takes any `ILink`, so it can run on an in-memory network instead of real sockets:

```csharp
var network = new InMemoryNetwork();
var a = new TcpStack(network.Attach(new IpEndpoint(IPv4Address.Parse("10.0.0.1"), 1)));
var b = new TcpStack(network.Attach(new IpEndpoint(IPv4Address.Parse("10.0.0.2"), 1)));
```

To test against a bad network, wrap a link in `LossyLink`. It drops, duplicates and delays
(and so reorders) what it receives, driven by a seed so a failing run can be replayed exactly:

```csharp
var faults = new LinkFaults(Seed: 42, DropRate: 0.1, DuplicateRate: 0.05, MaxDelayMs: 10);
var lossy = new TcpStack(new LossyLink(network.Attach(host), faults));
```

### UDP

```csharp
using SimpleUdp;

using var server = new UdpSocket(new IpEndpoint(IPv4Address.Loopback, 9000)); // needs Administrator
using var client = new UdpSocket(new IpEndpoint(IPv4Address.Loopback, 0));   // port 0 = pick one

client.SendTo("ping"u8, server.LocalEndpoint);
server.ReceiveTimeoutMs = 2000;                       // 0 = wait forever
byte[] payload = server.Receive(out IpEndpoint from);
```

A `UdpSocket` must be bound to a specific address, not `0.0.0.0`. The address goes into every
checksum and picks the interface we listen on.

The pure packet helpers need no sockets: `UdpPacket.Build` / `TryParse`, `UdpHeader`,
`IPv4Header.TryParse` and `InternetChecksum`.

### Sockets

`NetSocket` is a thin wrapper over a Winsock socket:

```csharp
using var udp = NetSocket.Udp();                    // Windows builds the UDP header
using var raw = NetSocket.Raw(NetSocket.ProtocolUdp); // we build it; needs Administrator

udp.Bind(new IpEndpoint(IPv4Address.Loopback, 0));
udp.SendTo(bytes, destination);
int n = udp.ReceiveFrom(buffer, out IpEndpoint from);
raw.SetReceiveAll(true);                            // see every IP packet on the interface
```

`IPv4Address` (`Parse`, `TryParse`, `GetBytes`, `Loopback`, `Any`) and `IpEndpoint` are value types
that compare by value, so they work as dictionary keys.

### Errors

Everything throws `NetException`. Its `Error` property names the cause and `NativeCode` keeps the
Winsock number:

| `NetError` | When |
|---|---|
| `AccessDenied` | Raw sockets without Administrator |
| `AddressInUse` | Port already bound / listened on |
| `TimedOut` | A timeout ran out, or a connection gave up retransmitting |
| `ConnectionRefused` | The peer answered our SYN with RST (nothing listening) |
| `ConnectionReset` | The peer reset an open connection |
| `ConnectionAborted` | We called `Abort()` |

## How it works

### SimpleNetSockets: talking to Windows

[`Native/Winsock.cs`](src/SimpleNetSockets/Native/Winsock.cs) declares the handful of `ws2_32.dll`
functions we need (`WSAStartup`, `socket`, `bind`, `sendto`, `recvfrom`, `setsockopt`, `WSAIoctl`,
`getsockname`, `closesocket`). It also lays out `sockaddr_in` by hand: family, then port and address
in **network byte order** (big-endian). Our own byte-swap converts between that and the machine's
order.

[`NetSocket`](src/SimpleNetSockets/NetSocket.cs) wraps a socket handle: `Udp()` for a normal
datagram socket, `Raw(protocol)` for a raw IP socket. Every failing call becomes a `NetException`
built from `GetLastPInvokeError()`. Receive timeouts use `SO_RCVTIMEO`, and receive-all mode is the
`SIO_RCVALL` ioctl.

### SimpleUdp: our own UDP

**Building a datagram** ([`UdpPacket.Build`](src/SimpleUdp/UdpPacket.cs)): an 8-byte header (source
port, destination port, length, checksum), then the payload. The checksum
([`InternetChecksum`](src/SimpleUdp/InternetChecksum.cs), RFC 1071) is the one's-complement sum of
16-bit words over a *pseudo-header* (source IP, destination IP, protocol, length) plus the datagram.
Including the IPs means a packet delivered to the wrong host fails its checksum. A computed checksum
of 0 is sent as `0xFFFF`, because 0 means "no checksum" in UDP. TCP reuses the same checksum code.

**Sending and receiving** ([`UdpSocket`](src/SimpleUdp/UdpSocket.cs)) uses three Windows sockets:

| Socket | Kind | Job |
|---|---|---|
| Reservation | normal UDP | Holds our port, so no other program takes it, and so Windows doesn't answer our traffic with ICMP "port unreachable". Never read. |
| Sender | raw | We hand it our UDP header + payload; Windows adds only the IP header. |
| Listener | raw + receive-all | Sees every IP packet on the interface. |

For each packet the listener sees, we parse the IPv4 header ourselves
([`IPv4Header`](src/SimpleUdp/IPv4Header.cs): version, header length, total length, header checksum).
We keep only UDP packets for our address and port with a valid checksum, and drop everything else.

### SimpleTcp: our own TCP

#### The stack

[`TcpStack`](src/SimpleTcp/TcpStack.cs) runs one background thread. It waits up to 5 ms for a
packet, handles it, then runs every connection's timers. That 5 ms is also the timer granularity.
API calls from your threads take the **same lock**, so all connection state is only ever touched
under it. Blocking calls (`Accept`, `Connect`, `Receive`, a full `Send`) wait with `Monitor.Wait`,
which releases the lock while waiting.

An incoming segment is matched by (local port, remote host, remote port):

1. a known connection → its state machine;
2. else a listening port → a SYN creates a new connection;
3. else → reply with RST (unless it was a RST).

Outgoing connections get a local port from 49152–65535. Every connection starts at a random initial
sequence number.

#### The wire format

[`TcpSegment`](src/SimpleTcp/TcpSegment.cs) writes and parses the 20-byte header: ports, sequence,
acknowledgment, data offset, flags, window, checksum. The only option we use is **MSS**. Others,
such as timestamps, are skipped when parsing. Malformed input (bad checksum, impossible header
length, option lengths that would loop or overrun) is rejected.

Sequence numbers ([`SeqNum`](src/SimpleTcp/SeqNum.cs)) are 32-bit and wrap around. `a < b` means "a is
less than half the number space behind b", so comparisons stay correct across the wrap
(`0xFFFFFFFF < 0` is true).

#### Connection states

[`TcpConnection`](src/SimpleTcp/TcpConnection.cs) follows the state machine and segment-processing
order of RFC 9293 (section 3.10):

```
                          Connect()                         SYN arrives at a listener
   CLOSED ──────────────► SYN-SENT                CLOSED ──────────────────────► SYN-RECEIVED
                             │ SYN-ACK in, ACK out                                    │ ACK in
                             ▼                                                        ▼
                         ESTABLISHED ◄──────────────────────────────────────────── ESTABLISHED
                             │
            Close() ─────────┴───────── peer's FIN arrives
               │                               │
               ▼                               ▼
          FIN-WAIT-1 ── peer's FIN ──►     CLOSE-WAIT
           │      (before our FIN is ACKed)     │ Close()
           │ our FIN ACKed     │                ▼
           ▼                   ▼            LAST-ACK
          FIN-WAIT-2        CLOSING             │ our FIN ACKed
           │ peer's FIN        │ our FIN ACKed  ▼
           ▼                   ▼             CLOSED
          TIME-WAIT ◄──────────┘
           │ TimeWaitMs passes
           ▼
          CLOSED
```

#### Opening: the 3-way handshake

The client sends SYN (with our MSS), the server answers SYN-ACK, and the client sends ACK. Every
incoming segment is first checked against our receive window (the four cases in RFC 9293 3.10.7.4).
A few rules protect against old or forged segments:

- A RST is only believed in SYN-SENT if it acknowledges our SYN.
- A SYN arriving on an open connection gets a *challenge ACK* (RFC 5961), not a reset.
- If our SYN-ACK was lost and the client resends its SYN, we resend the SYN-ACK at once.
- If the client's final ACK was lost, the server's resent SYN-ACK makes the client ACK again.

#### Sending and receiving data

- `Send` copies into a bounded send buffer. Data goes out in segments of at most the peer's MSS,
  while unacknowledged bytes stay under **min(peer's window, congestion window)**. The last segment of
  a write carries PSH.
- The peer's window is only updated by segments at least as new as the last one that set it (the
  SND.WL1/WL2 rule), so a delayed old segment can't shrink it.
- Every in-order segment is ACKed. Bytes we already have are trimmed off overlapping segments.
- Segments after a gap wait in a [`ReassemblyQueue`](src/SimpleTcp/ReassemblyQueue.cs) and are
  released in order once the gap fills. Each one triggers a duplicate ACK, which tells the sender
  what's missing.

#### Reliability

- **Retransmission timeout** ([`RtoEstimator`](src/SimpleTcp/RtoEstimator.cs), RFC 6298): measure
  round-trip time on one segment at a time, smooth it (SRTT) and track its variation (RTTVAR).
  The timeout is RTO = SRTT + 4·RTTVAR, kept within the min/max settings. Retransmitted segments are
  never measured (Karn's rule), and each timeout doubles the RTO.
- **On timeout**: go back and resend from the oldest unacknowledged byte. We remember the highest
  byte ever sent, so a late ACK for the originals is still accepted.
- After `MaxRetries` timeouts in a row with no progress, the connection fails with `TimedOut`.
- One timer covers whatever is outstanding: SYN, SYN-ACK, data or FIN.

#### Closing

- `Close()` queues our FIN right after the last queued byte. It takes one sequence number, so it is
  retransmitted like data until ACKed.
- A FIN that arrives ahead of missing data is remembered and only takes effect once the gap fills.
  After that, `Receive` returns 0.
- The side that closes first waits in **TIME-WAIT**, so it can re-ACK the peer's FIN if our last ACK
  was lost. A RST in TIME-WAIT is ignored (RFC 1337).
- `Abort()` sends a RST and closes immediately.

#### Flow control

The receive buffer is bounded, and the window we advertise is its free space. A slow reader shrinks
the window down to 0, and segments past the window's edge are cut. When reading frees space, we only
announce it once the window has grown by at least min(buffer/2, MSS). Announcing every few bytes
would make the sender send tiny segments ("silly window syndrome").

When the peer's window is 0, a **persist timer** probes it with backoff, forever. The probe carries
sequence number SND.UNA − 1, which is outside the peer's window, so the peer must reply with its
current window. That's the Linux approach; it uses up no data. `Send` blocks while the send buffer
is full.

#### Congestion control

[`CongestionControl`](src/SimpleTcp/CongestionControl.cs) is Reno (RFC 5681), plus NewReno partial ACKs
(RFC 6582):

- **Initial window**: min(4·MSS, max(2·MSS, 4380 bytes)) (RFC 3390).
- **Slow start**: +1 MSS per ACK, which doubles the window each round trip, until it reaches `ssthresh`.
- **Congestion avoidance**: then about +1 MSS per round trip.
- **Fast retransmit**: the 3rd duplicate ACK resends the missing segment at once.
  ssthresh = flight/2 and cwnd = ssthresh + 3·MSS. Each further duplicate adds one MSS.
- **Partial ACK** in recovery: resend the next hole too. A **full ACK** ends recovery at ssthresh.
- **Timeout**: cwnd drops to 1 MSS and slow start begins again.

An ACK only counts as a duplicate if it acknowledges nothing new, carries nothing, leaves the window
unchanged and arrives while data is outstanding. Window updates and probe replies don't trigger fast
retransmit.

#### Links

TCP only needs an [`ILink`](src/SimpleTcp/Link/ILink.cs): send a packet, receive a packet with a
timeout.

| Link | What it is |
|---|---|
| `UdpLink` | The real one: one TCP segment per datagram of our `UdpSocket` |
| `InMemoryNetwork` | Queues in memory; behaves like IP (packets to nobody vanish) |
| `LossyLink` | Wraps any link and damages its incoming traffic, reproducibly from a seed |

## How it was built

### Rules

1. **Nothing from `System.Net`.** Every project also removes the `System.Net.Http` import that .NET
   adds by default, so it isn't even in scope. General .NET pieces that aren't networking are allowed:
   `System.IO.Stream`, threading, `Stopwatch`/`TickCount64`, `RandomNumberGenerator`,
   `BinaryPrimitives`.
2. **NUnit is the only outside package**, and only in the test projects.
3. **Tests first.** Every feature started as a failing test (shown red, usually as a build failure
   because the type didn't exist yet). Then came just enough code to make it pass, and the suite was
   rerun several times to catch timing-dependent flakiness.
4. **Administrator-only tests** are marked `[Category("Admin")]` and report as *Ignored* without
   elevation, so a normal `dotnet test` stays green.

### Order of work

Each layer was finished and proven on real packets before the next one started:

| # | Step | Proven by |
|---|---|---|
| 1 | Winsock bindings, `IPv4Address`, `NetSocket` | UDP round trip on loopback, plus an experiment proving raw send and receive-all work |
| 2 | UDP packets: checksum, header, build/parse, IPv4 header | Hand-computed checksums, a real captured IPv4 header |
| 3 | `UdpSocket` over raw sockets | Exchanges with a normal Windows UDP socket in both directions |
| 4 | TCP wire format: `SeqNum`, `TcpSegment` | A SYN segment computed byte-for-byte by hand |
| 5 | Links: `ILink`, in-memory network, lossy link, `UdpLink` | Seeded drop/duplicate/delay behaviour |
| 6 | Handshake, `TcpStack`, `TcpServer` | Wire tests of every SYN/ACK/RST rule; 20 % loss |
| 7 | Data transfer | MSS splitting, window limits, a 1 MB transfer |
| 8 | Reliability | RTO numbers from RFC 6298, reassembly, 256 KB at 10 % loss |
| 9 | Closing, `TcpStream` | Every close sequence in the state diagram, step by step |
| 10 | Flow control | Window shrinking and announcing, zero-window probing, a 2 KB reader |
| 11 | Congestion control | Exact Reno/NewReno numbers; slow start counted segment by segment |
| 12 | TCP over real `UdpLink`, echo demo | 1 MB over raw sockets, intact, both sides closed cleanly |

### Kinds of tests

- **Unit tests** for the pure pieces, with numbers worked out by hand: checksums, headers, `SeqNum`,
  `ByteBuffer`, `ReassemblyQueue`, `RtoEstimator`, `CongestionControl`.
- **Wire tests** (`*WireTests.cs`): a hand-driven peer
  ([`RawPeer`](tests/SimpleTcp.Tests/HandshakeWireTests.cs)) sends segments we write byte-for-byte and
  checks every field of every reply. This is how each RFC rule is pinned down.
- **End-to-end tests**: two stacks on an in-memory network, often through `LossyLink` with several
  seeds. Large transfers are checked with SHA-256.
- **Administrator tests**: the same scenarios over real raw sockets.

| Project | Tests | Need Administrator |
|---|---|---|
| SimpleNetSockets.Tests | 26 | 2 |
| SimpleUdp.Tests | 34 | 9 |
| SimpleTcp.Tests | 141 | 4 |

## Project layout

```
simple-netlib/
├── SimpleNetLib.sln
├── src/
│   ├── SimpleNetSockets/     Native/Winsock.cs, NetSocket, IPv4Address, IpEndpoint, NetException
│   ├── SimpleUdp/            UdpSocket, UdpPacket, UdpHeader, IPv4Header, InternetChecksum
│   ├── SimpleTcp/            TcpStack, TcpServer, TcpConnection, TcpStream, TcpSegment, SeqNum,
│   │   │                     TcpSettings, RtoEstimator, CongestionControl, ReassemblyQueue, ByteBuffer
│   │   └── Link/             ILink, UdpLink, InMemoryNetwork, LossyLink
│   └── SimpleTcp.Demo/       line-echo server and client
└── tests/
    ├── SimpleNetSockets.Tests/
    ├── SimpleUdp.Tests/
    └── SimpleTcp.Tests/
```

Each library references only the one below it: SimpleTcp → SimpleUdp → SimpleNetSockets.

## Limitations

**Not implemented at all**: IPv6, IP fragmentation (keep datagrams under the MTU; the default
MSS of 1400 does), TCP options other than MSS (no window scaling, so windows are at most 64 KB; no
SACK; no timestamps), keep-alive, urgent data, and interop with real TCP (see
[why](#why-does-tcp-sit-on-top-of-udp)).

**Known shortcuts**. Each is marked in the code with a `// shortcut:` comment that says when it
would need fixing:

| Where | Shortcut |
|---|---|
| `TcpConnection` | Simultaneous open (both sides send SYN at once) isn't supported |
| `TcpConnection` | No Nagle algorithm: small writes go out as small segments |
| `TcpConnection` | FIN-WAIT-2 has no timeout: a peer that never closes keeps the connection open |
| `TcpConnection` | Zero-window probing never gives up, even if the peer has vanished |
| `TcpStack` | No backlog limit: a SYN flood creates unbounded half-open connections |
| `TcpServer` | Connections mid-handshake when the listener closes are left to time out |
| `CongestionControl` | No window reset after an idle period |
| `ReassemblyQueue` | A plain list scanned on every take (fine for one window's worth) |
| `UdpSocket` | Every socket has its own receive-all listener and sees all traffic |

**Performance**: plain Reno recovers slowly from several losses in one window. Our receiver also
answers every duplicated segment with a duplicate ACK, which can trigger fast retransmits that
aren't needed. On the in-memory network with 10 % loss and 5 % duplication, 256 KB takes about
2–3 seconds. SACK would fix most of this.

## References

| RFC | Used for |
|---|---|
| [791](https://www.rfc-editor.org/rfc/rfc791) | IPv4 header |
| [768](https://www.rfc-editor.org/rfc/rfc768) | UDP |
| [1071](https://www.rfc-editor.org/rfc/rfc1071) | Internet checksum |
| [9293](https://www.rfc-editor.org/rfc/rfc9293) | TCP: format, states, segment processing, flow control |
| [6298](https://www.rfc-editor.org/rfc/rfc6298) | Retransmission timeout |
| [5681](https://www.rfc-editor.org/rfc/rfc5681) | Congestion control (Reno) |
| [6582](https://www.rfc-editor.org/rfc/rfc6582) | NewReno partial ACKs |
| [3390](https://www.rfc-editor.org/rfc/rfc3390) | Initial congestion window |
| [5961](https://www.rfc-editor.org/rfc/rfc5961) | Challenge ACKs |
| [1337](https://www.rfc-editor.org/rfc/rfc1337) | Ignoring RST in TIME-WAIT |
