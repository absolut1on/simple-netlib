# simple-netlib

A TCP/IP stack written from scratch in C#. It doesn't use `System.Net` or any networking library.
Below our code there is only the operating system, called through hand-written P/Invoke:
`ws2_32.dll` on Windows, `libc` on Linux.

It runs two ways:

```
        On Linux (WSL2) — the real thing                 On Windows — a workaround
 ┌────────────────────────────────────────┐   ┌────────────────────────────────────────┐
 │ SimpleTcp   TcpStack · TcpConnection   │   │ SimpleTcp   TcpStack · TcpConnection   │
 │             TcpStream                  │   │             TcpStream                  │
 │    │ IpLink                            │   │    │ UdpLink: each segment in a datagram│
 │ SimpleUdp   UdpLayer · UdpPort         │   │ SimpleUdp   UdpSocket                  │
 │    │                                   │   │    │                                   │
 │ SimpleIp    IpStack: IPv4, ICMP (ping) │   │ SimpleNetSockets  raw Winsock sockets  │
 │    │ TunDevice                         │   │    │                                   │
 │ Linux       /dev/net/tun (libc)        │   │ Windows     ws2_32.dll                 │
 └────────────────────────────────────────┘   └────────────────────────────────────────┘
   Talks to real Linux: ping, nc, curl           Talks only to itself
```

On Linux every header from IPv4 upward is ours: IP, ICMP, UDP and TCP. `ping`, `nc` and `curl`
talk to it. On Windows, TCP rides inside our own UDP, because Windows won't let programs send raw
TCP. It's a learning project: the point is to see exactly how TCP/IP works by building every piece.

## Contents

- [Why two ways?](#why-two-ways)
- [Requirements](#requirements)
- [Quick start](#quick-start)
- [Using it](#using-it)
- [How it works](#how-it-works)
  - [SimpleNetSockets](#simplenetsockets-windows-sockets)
  - [SimpleIp](#simpleip-our-own-ip-and-the-tun-device)
  - [SimpleUdp](#simpleudp-our-own-udp)
  - [SimpleTcp](#simpletcp-our-own-tcp)
- [How it was built](#how-it-was-built)
- [Project layout](#project-layout)
- [Limitations](#limitations)
- [References](#references)

## Why two ways?

**Windows** won't let raw sockets send TCP packets (since Windows XP SP2), though UDP is still allowed.
So on Windows our TCP segments travel as the payload of our own UDP datagrams. In Wireshark you see
UDP packets with TCP segments inside them, and only our TCP can talk to our TCP.

**Linux** has **TUN devices**: virtual network cards whose other end is a program. We create `tun0`,
give the kernel `10.0.0.1`, and our stack answers as `10.0.0.2`. The kernel routes every packet for
`10.0.0.2` into our process as raw bytes, and sends on whatever we write back. The kernel doesn't own
`10.0.0.2`, so its own TCP never interferes. That means our IPv4, ICMP, UDP and TCP talk to
the **real** Linux TCP/IP stack and its tools.

## Requirements

- .NET 9 SDK (on Windows, and inside WSL for the Linux side).
- **Linux side**: WSL2 (or any Linux) with `/dev/net/tun`, plus `ip`, `nc` (OpenBSD netcat),
  `curl` and `tcpdump` for checking. Creating `tun0` needs root once; after that your user opens
  it without root.
- **Windows side**: **Administrator** for anything that uses raw sockets.

Everything else (most of the tests) runs anywhere, without root or Administrator.

## Quick start

```powershell
cd simple-netlib
dotnet build
dotnet test       # on Windows: Linux-only and Administrator-only tests are skipped
```

### Linux (WSL)

Create `tun0` once (it disappears when WSL restarts). Inside WSL:

```bash
sudo bash scripts/tun-up.sh     # kernel 10.0.0.1, our stack 10.0.0.2, owned by your user
```

Then run the tests. The Winsock tests are Windows-only, so filter them out:

```bash
dotnet test tests/SimpleIp.Tests
dotnet test tests/SimpleUdp.Tests --filter 'Category!=Admin'
dotnet test tests/SimpleTcp.Tests --filter 'Category!=Admin'
```

Windows and WSL can build this same folder: Linux builds go to `bin-linux/` and `obj-linux/`
(see `Directory.Build.props`), so neither overwrites the other. `sudo bash scripts/tun-down.sh`
removes `tun0`.

### Windows

From an **Administrator** terminal, run the tests that use real raw sockets:

```powershell
dotnet test --filter Category=Admin
```

Then the echo demo, also as Administrator, in two terminals:

```powershell
dotnet run --project src/SimpleTcp.Demo -- server 9000
```

```powershell
dotnet run --project src/SimpleTcp.Demo -- client 9000
```

Type lines in the client and they come back from the server. An empty line closes the connection.

## Using it

### The Linux stack

```csharp
using SimpleIp;
using SimpleNetSockets;
using SimpleTcp;
using SimpleUdp;

using var ip  = new IpStack(TunDevice.Open("tun0"), IPv4Address.Parse("10.0.0.2")); // answers ping
var udp       = new UdpLayer(ip);
using var tcp = new TcpStack(new IpLink(ip, IpProtocol.Tcp));
```

- **ICMP**: once the `IpStack` exists, `ping 10.0.0.2` gets replies.
- **UDP**: `udp.Bind(7000)` gives a `UdpPort` with `SendTo`, `Receive` and `ReceiveTimeoutMs`.
  `Bind(0)` picks a free port. Try it with `echo hi | nc -u 10.0.0.2 7000`.
- **TCP**: `tcp.Listen(80)`, then `Accept`; or `tcp.Connect(new IpEndpoint(IPv4Address.Parse("10.0.0.1"), 0), 9000, 5000)`.
  At the IP level a host is just an address, so remote hosts here have port 0; the TCP port is the
  separate argument. Try `nc 10.0.0.2 80` or `curl http://10.0.0.2/` against a listener.

### TCP (both ways)

`TcpStack` works the same whichever link it sits on.

```csharp
using var listener = server.Listen(80);
TcpConnection client = clientStack.Connect(server.LocalHost, 80, timeoutMs: 5000);
TcpConnection conn   = listener.Accept(timeoutMs: 5000);

client.Send("hello"u8);                          // blocks only if the send buffer is full
int n = conn.Receive(buffer, timeoutMs: 5000);   // waits for at least one byte; 0 = peer closed

client.Close();   // graceful: queued data goes first, then FIN
conn.Abort();     // or hard: send RST and drop everything
```

As a `Stream`, so the standard readers and writers work:

```csharp
using var stream = connection.GetStream();       // disposing it closes the connection
using var reader = new StreamReader(stream);
using var writer = new StreamWriter(stream) { AutoFlush = true };

writer.WriteLine("ping");
string? reply = reader.ReadLine();               // null once the peer closes
```

`TcpStream` supports `ReadTimeout` and `WriteTimeout`. It can't seek.

**Timeouts**: `-1` (`Timeout.Infinite`) waits forever. Running out of time throws `NetException`
with `NetError.TimedOut`. (The UDP sockets use `0` for "forever", like Winsock.)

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

### The Windows stack

```csharp
using var serverStack = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, 9000))); // Administrator
using var clientStack = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, 0)));
```

A remote host is a UDP endpoint (IP **and** UDP port), because TCP rides on UDP. `UdpSocket` and
`NetSocket` can also be used directly; see [SimpleNetSockets](#simplenetsockets-windows-sockets).

### Testing without root or Administrator

Every layer runs in memory:

| Piece | What it is |
|---|---|
| `QueuePacketDevice` | A fake TUN device: `Inject` a packet as if the kernel sent it, `NextWritten` to see replies |
| `PacketWire.Create()` | Two packet devices joined like a cable, so two `IpStack`s can talk |
| `InMemoryNetwork` | Links for `TcpStack` that pass packets through in-memory queues |
| `LossyLink` | Wraps any link and drops, duplicates and delays (so reorders) what it receives, reproducibly from a seed |

```csharp
var faults = new LinkFaults(Seed: 42, DropRate: 0.1, DuplicateRate: 0.05, MaxDelayMs: 10);
var lossy = new TcpStack(new LossyLink(network.Attach(host), faults));
```

### Errors

Everything throws `NetException`. Its `Error` property names the cause and `NativeCode` keeps the
Winsock number. The TUN device throws `TunException`, which carries the Linux `Errno`.

| `NetError` | When |
|---|---|
| `AccessDenied` | Raw sockets without Administrator |
| `AddressInUse` | Port already bound / listened on |
| `TimedOut` | A timeout ran out, or a connection gave up retransmitting |
| `ConnectionRefused` | The peer answered our SYN with RST (nothing listening) |
| `ConnectionReset` | The peer reset an open connection |
| `ConnectionAborted` | We called `Abort()` |

## How it works

### SimpleNetSockets: Windows sockets

[`Native/Winsock.cs`](src/SimpleNetSockets/Native/Winsock.cs) declares the `ws2_32.dll` functions we
need and lays out `sockaddr_in` by hand, with port and address in **network byte order**.
[`NetSocket`](src/SimpleNetSockets/NetSocket.cs) wraps a socket handle: `Udp()` for a normal datagram
socket, `Raw(protocol)` for a raw IP socket, plus receive timeouts (`SO_RCVTIMEO`) and receive-all
mode (`SIO_RCVALL`). [`IPv4Address`](src/SimpleNetSockets/IPv4Address.cs) and `IpEndpoint` are value
types that compare by value; both platforms use them.

### SimpleIp: our own IP, and the TUN device

**The TUN device** ([`Linux/TunDevice.cs`](src/SimpleIp/Linux/TunDevice.cs)):

1. It calls libc `open("/dev/net/tun")` through our own bindings ([`Linux/Libc.cs`](src/SimpleIp/Linux/Libc.cs)).
2. The `TUNSETIFF` ioctl attaches it to `tun0`. It passes a hand-built 40-byte `struct ifreq`: the
   name, then the flags `IFF_TUN | IFF_NO_PI`, meaning "IP packets, no extra prefix".
3. After that, each `read` is one whole IPv4 packet and each `write` sends one. `poll` gives reads
   a timeout.

**The stack** ([`IpStack`](src/SimpleIp/IpStack.cs)) runs one thread that reads packets and checks
each one ([`IPv4Header`](src/SimpleIp/IPv4Header.cs)): version 4, sane lengths, valid header checksum,
addressed to us, not a fragment. Anything else is dropped silently, as IP does. Good packets go to
the handler registered for their protocol number, as an `IpPacket` (parsed header plus raw bytes).

- **Sending** ([`IPv4Packet.Build`](src/SimpleIp/IPv4Packet.cs)): a 20-byte header with TTL 64 and
  Don't Fragment set. The identification stays 0, which RFC 6864 allows when Don't Fragment is set.
  The header checksum is the RFC 1071 Internet checksum
  ([`InternetChecksum`](src/SimpleIp/InternetChecksum.cs)), shared with UDP and TCP.
- **ICMP** ([`Icmp`](src/SimpleIp/Icmp.cs), RFC 792): echo requests are answered with echo replies
  carrying the same identifier, sequence and data. That's what makes `ping` work. Replies are never
  answered, so two hosts can't ping-pong forever.
- **Errors**: `SendUnreachable` sends ICMP "destination unreachable", quoting the offending packet's
  IP header and first 8 data bytes. UDP uses it for closed ports.
- **[`IpLink`](src/SimpleIp/Link/IpLink.cs)** lets TCP use the IP stack as its link: each segment is
  the payload of one IP packet with protocol 6. `TcpStack` itself didn't change at all.

### SimpleUdp: our own UDP

**Datagrams** ([`UdpPacket`](src/SimpleUdp/UdpPacket.cs)): an 8-byte header (ports, length, checksum)
and the payload. The checksum also covers a *pseudo-header* of source IP, destination IP, protocol
and length, so a packet delivered to the wrong host fails it. A computed checksum of 0 is sent as
`0xFFFF`, because 0 means "no checksum" in UDP.

**On Linux** ([`UdpLayer`](src/SimpleUdp/UdpLayer.cs)): registers for protocol 17 on `IpStack` and
keeps a port table.
- A datagram with a bad checksum is dropped.
- One for an open port joins that port's queue. The queue holds up to 1024 datagrams, like a socket's
  receive buffer; beyond that, new ones are dropped.
- One for a closed port gets ICMP **port unreachable** (RFC 1122 4.1.3.1). The interop test checks
  that the Linux kernel accepts it as valid, using the kernel's own counter for these messages.

**On Windows** ([`UdpSocket`](src/SimpleUdp/UdpSocket.cs)) uses three Windows sockets:

| Socket | Kind | Job |
|---|---|---|
| Reservation | normal UDP | Holds our port and stops Windows answering our traffic with ICMP "port unreachable". Never read. |
| Sender | raw | We hand it our UDP header + payload; Windows adds only the IP header. |
| Listener | raw + receive-all | Sees every IP packet on the interface; we parse and filter them ourselves. |

### SimpleTcp: our own TCP

#### The stack

[`TcpStack`](src/SimpleTcp/TcpStack.cs) runs one background thread. It waits up to 5 ms for a
packet, handles it, then runs every connection's timers, so timers fire with 5 ms granularity. API
calls take the **same lock**, so connection state is only touched under it. Blocking calls wait with
`Monitor.Wait`, which releases the lock while waiting.

An incoming segment is matched by (local port, remote host, remote port):

1. a known connection → its state machine;
2. else a listening port → a SYN creates a new connection;
3. else → reply with RST (unless it was a RST).

Outgoing connections get local ports from 49152–65535, starting at a random one (RFC 6056).
Starting at a fixed port would make a new stack reuse connections a peer still holds in TIME-WAIT.
Every connection starts at a random initial sequence number.

#### The wire format

[`TcpSegment`](src/SimpleTcp/TcpSegment.cs) writes and parses the 20-byte header. The only option we
use is **MSS**. Others are skipped when parsing: Linux offers SACK, timestamps and window scaling in
its SYN, and since we never send them back, it falls back to plain TCP. Malformed input (bad
checksum, impossible header length, bad option lengths) is rejected.

Sequence numbers ([`SeqNum`](src/SimpleTcp/SeqNum.cs)) are 32-bit and wrap around. `a < b` means
"a is less than half the number space behind b", so comparisons stay correct across the wrap.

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

SYN (with our MSS), SYN-ACK, ACK. Every incoming segment is first checked against our receive window
(the four cases in RFC 9293 3.10.7.4). A few rules protect against old or forged segments:

- A RST is only believed in SYN-SENT if it acknowledges our SYN.
- A SYN on an open connection gets a *challenge ACK* (RFC 5961), not a reset.
- If our SYN-ACK was lost, the client's repeated SYN makes us resend it at once.
- If the client's final ACK was lost, our repeated SYN-ACK makes it ACK again.

#### Sending and receiving data

- `Send` copies into a bounded send buffer. Data goes out in segments of at most the peer's MSS, while
  unacknowledged bytes stay under **min(peer's window, congestion window)**. The last segment of a
  write carries PSH.
- The peer's window is only updated by segments at least as new as the last one that set it (the
  SND.WL1/WL2 rule), so a delayed old segment can't shrink it.
- Every in-order segment is ACKed. Bytes we already have are trimmed off overlapping segments.
- Segments after a gap wait in a [`ReassemblyQueue`](src/SimpleTcp/ReassemblyQueue.cs) and are
  released in order once it fills. Each one triggers a duplicate ACK, which tells the sender what's
  missing.

#### Reliability

- **Retransmission timeout** ([`RtoEstimator`](src/SimpleTcp/RtoEstimator.cs), RFC 6298): measure
  round-trip time on one segment at a time, smooth it (SRTT) and track its variation (RTTVAR).
  RTO = SRTT + 4·RTTVAR, kept within the min/max settings. Retransmitted segments are never measured
  (Karn's rule), and each timeout doubles the RTO.
- **On timeout**: go back and resend from the oldest unacknowledged byte. We remember the highest byte
  ever sent, so a late ACK for the originals is still accepted.
- After `MaxRetries` timeouts in a row with no progress, the connection fails with `TimedOut`.

#### Closing

- `Close()` queues our FIN right after the last queued byte. It takes one sequence number, so it is
  retransmitted like data until ACKed.
- A FIN that arrives ahead of missing data waits until the gap fills. After that, `Receive` returns 0.
- The side that closes first waits in **TIME-WAIT**, to re-ACK the peer's FIN if our last ACK was
  lost. A RST in TIME-WAIT is ignored (RFC 1337).
- `Abort()` sends a RST and closes immediately.

#### Flow control

The receive buffer is bounded, and the window we advertise is its free space. Segments past the
window's edge are cut. When reading frees space, we only announce it once the window has grown by at
least min(buffer/2, MSS), to avoid "silly window syndrome". When the peer's window is 0, a
**persist timer** probes it with backoff, forever. Each probe carries sequence number SND.UNA − 1,
which forces a reply carrying the current window. `Send` blocks while the send buffer is full.

#### Congestion control

[`CongestionControl`](src/SimpleTcp/CongestionControl.cs) is Reno (RFC 5681), plus NewReno partial
ACKs (RFC 6582):

- **Initial window**: min(4·MSS, max(2·MSS, 4380 bytes)) (RFC 3390).
- **Slow start**: +1 MSS per ACK until the window reaches `ssthresh`.
- **Congestion avoidance**: then about +1 MSS per round trip.
- **Fast retransmit**: the 3rd duplicate ACK resends at once. ssthresh = flight/2 and
  cwnd = ssthresh + 3·MSS. Each further duplicate adds one MSS.
- **Partial ACK**: resend the next hole too. A **full ACK** ends recovery.
- **Timeout**: cwnd drops to 1 MSS and slow start begins again.

Window updates and probe replies don't count as duplicate ACKs.

## How it was built

### Rules

1. **Nothing from `System.Net`.** Every project also removes the `System.Net.Http` import that .NET
   adds by default. General .NET pieces that aren't networking are allowed: `System.IO.Stream`,
   threading, `TickCount64`, `RandomNumberGenerator`, `BinaryPrimitives`, `Process` (for interop
   tests).
2. **NUnit is the only outside package**, and only in the test projects.
3. **Tests first.** Every feature started as a failing test. Then came just enough code to make it
   pass, and the suite was rerun several times to catch timing-dependent flakiness.
4. **Tests that need special access skip themselves** instead of failing:
   - `[Category("Admin")]`: raw Windows sockets; reported as *Ignored* without Administrator.
   - `[Category("Tun")]`: the real `tun0`; reported as *Ignored* on Windows or when `tun0` is missing.

### Order of work

| # | Step | Proven by |
|---|---|---|
| 1 | Winsock bindings, `IPv4Address`, `NetSocket` | UDP round trip on loopback; raw send and receive-all experiments |
| 2 | UDP packets: checksum, header, build/parse | Hand-computed checksums, a real captured IPv4 header |
| 3 | `UdpSocket` over raw Windows sockets | Exchanges with a normal Windows UDP socket in both directions |
| 4 | TCP wire format: `SeqNum`, `TcpSegment` | A SYN segment computed byte for byte by hand |
| 5 | Links: in-memory network, lossy link, `UdpLink` | Seeded drop/duplicate/delay behaviour |
| 6 | Handshake, `TcpStack`, `TcpServer` | Wire tests of every SYN/ACK/RST rule; 20 % loss |
| 7 | Data transfer | MSS splitting, window limits, a 1 MB transfer |
| 8 | Reliability | RTO numbers from RFC 6298, reassembly, 256 KB at 10 % loss |
| 9 | Closing, `TcpStream` | Every close sequence in the state diagram |
| 10 | Flow control | Window shrinking and announcing, zero-window probing |
| 11 | Congestion control | Exact Reno/NewReno numbers; slow start counted segment by segment |
| 12 | TCP over real `UdpLink`, echo demo | 1 MB over raw Windows sockets, both sides closed cleanly |
| 13 | IP layer split into `SimpleIp`; TUN device, IPv4, ICMP | A real header reproduced byte for byte; **Linux `ping` answered** |
| 14 | UDP over our own IP | **Linux `nc -u`** both ways; the kernel accepts our ICMP port unreachable |
| 15 | TCP over our own IP (`IpLink`) | **Linux `nc`** both ways, **1 MB each way** intact, **`curl`** fetches a page |

### Kinds of tests

- **Unit tests** for the pure pieces, with numbers worked out by hand: checksums, headers, ICMP,
  `SeqNum`, `ByteBuffer`, `ReassemblyQueue`, `RtoEstimator`, `CongestionControl`.
- **Wire tests** (`*WireTests.cs`): a hand-driven peer ([`RawPeer`](tests/SimpleTcp.Tests/HandshakeWireTests.cs))
  sends segments written byte for byte and checks every field of every reply. This is how each RFC
  rule is pinned down.
- **End-to-end tests**: whole stacks in memory, often through `LossyLink` with several seeds; large
  transfers are checked with SHA-256.
- **Interop tests**: the `Tun` tests start real Linux tools (`ping`, `nc`, `curl`) against our stack.
  They also read the kernel's own counters (`/proc/net/snmp`) to confirm it accepted our ICMP messages.
  The `Admin` tests run over real raw Windows sockets.

| Project | Tests | `Admin` (Windows) | `Tun` (Linux) |
|---|---|---|---|
| SimpleNetSockets.Tests | 26 | 2 | — |
| SimpleIp.Tests | 53 | — | 4 |
| SimpleUdp.Tests | 36 | 9 | 3 |
| SimpleTcp.Tests | 136 | 4 | 5 |

## Project layout

```
simple-netlib/
├── SimpleNetLib.sln
├── Directory.Build.props     keeps Linux build output (bin-linux/, obj-linux/) apart from Windows'
├── scripts/                  tun-up.sh, tun-down.sh
├── src/
│   ├── SimpleNetSockets/     IPv4Address, IpEndpoint, NetException, NetSocket, Native/Winsock.cs
│   ├── SimpleIp/             IpStack, IPv4Packet, IPv4Header, IpPacket, Icmp, InternetChecksum, IpProtocol
│   │   ├── Linux/            Libc (P/Invoke), TunDevice
│   │   └── Link/             ILink, IpLink, InMemoryNetwork, LossyLink, PacketWire, QueuePacketDevice
│   ├── SimpleUdp/            UdpLayer + UdpPort (Linux), UdpSocket (Windows), UdpPacket, UdpHeader
│   ├── SimpleTcp/            TcpStack, TcpServer, TcpConnection, TcpStream, TcpSegment, SeqNum,
│   │   │                     TcpSettings, RtoEstimator, CongestionControl, ReassemblyQueue, ByteBuffer
│   │   └── Link/             UdpLink
│   └── SimpleTcp.Demo/       line-echo server and client (Windows)
└── tests/
    ├── SimpleNetSockets.Tests/
    ├── SimpleIp.Tests/
    ├── SimpleUdp.Tests/
    └── SimpleTcp.Tests/
```

Each library references the one below it: SimpleTcp → SimpleUdp → SimpleIp → SimpleNetSockets.

## Limitations

**Not implemented**:
- IPv6.
- IPv4 fragment reassembly. Fragments are dropped; our packets set Don't Fragment.
- IP options.
- ARP and Ethernet. TUN works with IP packets, so neither is needed; a TAP device would need both.
- TCP options other than MSS: no window scaling (so windows are at most 64 KB), no SACK, no timestamps.
- Keep-alive and urgent data.
- On Windows, interop with real TCP.

**Not yet verified**: all Linux interop tests use a clean link. Behaviour under real loss (for
example `tc netem` on `tun0`, which needs root) is only covered by our simulated `LossyLink`.

**Known shortcuts**. Each is marked in the code with a `// shortcut:` comment:

| Where | Shortcut |
|---|---|
| `IpStack` | No fragment reassembly |
| `IpStack` | Unknown protocols are dropped without ICMP "protocol unreachable" |
| `TcpConnection` | Simultaneous open (both sides send SYN at once) isn't supported |
| `TcpConnection` | No Nagle algorithm: small writes go out as small segments |
| `TcpConnection` | FIN-WAIT-2 has no timeout: a peer that never closes keeps the connection open |
| `TcpConnection` | Zero-window probing never gives up, even if the peer has vanished |
| `TcpStack` | No backlog limit: a SYN flood creates unbounded half-open connections |
| `TcpServer` | Connections mid-handshake when the listener closes are left to time out |
| `CongestionControl` | No window reset after an idle period |
| `ReassemblyQueue` | A plain list scanned on every take (fine for one window's worth) |
| `UdpSocket` | Every Windows socket has its own receive-all listener and sees all traffic |

**Performance**: plain Reno recovers slowly from several losses in one window. Our receiver also
answers every duplicated segment with a duplicate ACK, which can trigger fast retransmits that aren't
needed. On the in-memory network with 10 % loss and 5 % duplication, 256 KB takes about 2–3 seconds.
On a clean `tun0`, 1 MB to or from Linux takes about 0.1 s.

## References

| Source | Used for |
|---|---|
| [RFC 791](https://www.rfc-editor.org/rfc/rfc791) | IPv4 |
| [RFC 792](https://www.rfc-editor.org/rfc/rfc792) | ICMP: echo, destination unreachable |
| [RFC 768](https://www.rfc-editor.org/rfc/rfc768) | UDP |
| [RFC 1071](https://www.rfc-editor.org/rfc/rfc1071) | Internet checksum |
| [RFC 1122](https://www.rfc-editor.org/rfc/rfc1122) | Host requirements (dropping bad packets, port unreachable) |
| [RFC 6864](https://www.rfc-editor.org/rfc/rfc6864) | The IPv4 identification field |
| [RFC 9293](https://www.rfc-editor.org/rfc/rfc9293) | TCP: format, states, segment processing, flow control |
| [RFC 6298](https://www.rfc-editor.org/rfc/rfc6298) | Retransmission timeout |
| [RFC 5681](https://www.rfc-editor.org/rfc/rfc5681) | Congestion control (Reno) |
| [RFC 6582](https://www.rfc-editor.org/rfc/rfc6582) | NewReno partial ACKs |
| [RFC 3390](https://www.rfc-editor.org/rfc/rfc3390) | Initial congestion window |
| [RFC 5961](https://www.rfc-editor.org/rfc/rfc5961) | Challenge ACKs |
| [RFC 1337](https://www.rfc-editor.org/rfc/rfc1337) | Ignoring RST in TIME-WAIT |
| [RFC 6056](https://www.rfc-editor.org/rfc/rfc6056) | Choosing ephemeral ports |
| Linux kernel `Documentation/networking/tuntap.rst` | The TUN device |
