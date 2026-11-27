# Roadmap: async API, TLS 1.2, HTTP, FTP/FTPS, SSH/SFTP

The next layers on top of our own TCP/IP. The same rules apply as before: no `System.Net` (that rules
out `SslStream`, `HttpClient` and friends), no outside packages, tests first, and every protocol
proven against a real implementation over `tun0`.

```
  HTTP/1.1      FTP · FTPS        SFTP
      │           │    │            │
      │           │   TLS 1.2      SSH-2 (transport, auth, channels)
      │           │    │  └─ X.509 certificate validation
      └───────────┴────┴────────────┘
        async, event-driven TcpStream / UdpPort
        TCP · UDP · ICMP · IPv4 · TUN     (done)
```

> **A note on names.** **FTPS** is FTP protected by TLS. **SFTP** is not FTP and doesn't use TLS:
> it's a file protocol that runs inside an **SSH** connection, and SSH has its own encryption and key
> exchange. So TLS serves HTTPS and FTPS, and SSH (built separately) serves SFTP.

## Decisions

| Decision | Choice |
|---|---|
| Cryptography | **Math primitives come from .NET** (`System.Security.Cryptography`): AES, AES-GCM, SHA-256/384, HMAC, ECDH P-256, ECDSA, RSA, `RandomNumberGenerator`. **Everything else is ours**: TLS and SSH protocol logic, key derivation (PRF, SSH key expansion), AES-CTR mode, record and packet formats, ASN.1/DER, X.509 parsing and validation. Not allowed: `SslStream`, `X509Certificate2`, `X509Chain`, anything in `System.Net.Security`. Hand-written primitives (a big-integer library, AES, SHA) could be an optional stretch, never for real use. |
| Roles | **Client and server** for every protocol: our client against real servers, and real clients against our servers. |
| Order | **Async core first**. Everything above it is built once, on the async API. |
| Platform | Built and interop-tested on Linux over `tun0`. Everything above TCP only needs a `Stream`, so it also runs over the Windows `UdpLink` stack, with no extra work. |
| Out of scope | TLS 1.3, HTTP/2, certificate revocation (CRL/OCSP), TLS session resumption, renegotiation, client certificates, SSH agent forwarding, port forwarding, shells and terminals. |

## Interop partners

| Protocol | Our client against | Our server against | Status in WSL |
|---|---|---|---|
| TLS | `openssl s_server` | `openssl s_client`, `curl` | Installed |
| HTTP(S) | `python3 -m http.server`, `openssl s_server -WWW` | `curl` | Installed |
| FTP / FTPS | `vsftpd` | `curl ftp://`, `curl --ssl-reqd ftp://` | **Needs** `sudo apt install vsftpd` |
| SSH / SFTP | OpenSSH `sshd` | OpenSSH `sftp`, `ssh`, `curl sftp://` | **Needs** `sudo apt install openssh-server` |

Test certificates (a small test CA, intermediates, server certs, broken variants) are made once with
`openssl` and committed as fixtures, with the script that made them.

---

## Phase A — Async, event-driven core

Today every stack runs a thread, shares a lock with API calls, and blocks callers with
`Monitor.Wait`. Phase A turns that into an **event loop**: one thread owns all protocol state, and
nothing else touches it.

- [x] **A1. Event loop.**
  - One loop thread per `TcpStack` owns every connection and listener. API calls post commands into
    its queue; a small reader thread posts incoming packets. The loop sleeps until work arrives or the
    next timer is due, so there's no polling.
  - A timer queue holds each connection's next deadline (retransmit, probe, TIME-WAIT), instead of
    checking every connection every 5 ms.
  - The lock and `Monitor.Wait` are gone. Blocking calls wait on requests the loop completes, and a
    timeout withdraws the request on the loop, so data arriving at that moment is never lost.
  - Disposing a stack releases every waiting call with `ObjectDisposedException`.
  - (Planned as an `eventfd` beside the TUN device. Not needed: the loop never polls the link,
    because the reader thread does that.)
  - **Done when** every existing test passes unchanged: they're the safety net for this rewrite.
- [ ] **A2. Async API.**
  - Calls: `ConnectAsync`, `AcceptAsync`, `ReceiveAsync`, `SendAsync`, `CloseAsync`, with
    `ValueTask` and `CancellationToken`.
  - Events: `Connected`, `DataReceived`, `Closed`.
  - `TcpStream` overrides `ReadAsync`/`WriteAsync`; UDP gets `ReceiveAsync`.
  - The blocking methods stay, as thin wrappers.
  - **Done when** a test holds **1,000 connections at once on one loop thread**, each echoing data,
    and real `nc` sessions over `tun0` still work.
- [ ] **A3. Back-pressure and cancellation.**
  - Cancelling a pending receive, accept or connect cleans up properly.
  - Slow consumers can't make memory grow without limit.
  - **Done when** there are tests for cancellation in every state, and a fast writer against a stalled
    reader stays at constant memory.

## Phase B — Crypto foundations

- [ ] **B1. ASN.1 DER and PEM.**
  - A reader and writer for the DER encoding of X.690: tag, length, value, nesting, integers, bit
    strings, OIDs, times, strings.
  - PEM armor.
  - **Done when** it round-trips real certificates and keys, and rejects malformed lengths, indefinite
    lengths and trailing bytes.
- [ ] **B2. The crypto boundary.** Small wrappers over the .NET primitives, each checked against
  published test vectors:
  - the TLS 1.2 PRF (P_SHA256)
  - AES-GCM
  - AES-CTR, built on AES block encryption
  - ECDH P-256 with raw point encoding (SEC1)
  - ECDSA signatures converted between DER and raw formats
  - RSA PKCS#1 v1.5 and PSS signature checks

  Keys are parsed with our DER reader, then handed to .NET as raw parameters.

## Phase C — X.509 certificate validation

- [ ] **C1. Certificate parsing** (RFC 5280):
  - the signed part (TBS), names, validity, public key (RSA or EC), signature algorithm
  - extensions: subject alternative names, basic constraints, key usage, extended key usage,
    authority and subject key identifiers
- [ ] **C2. Trust store.** Root certificates come from a PEM bundle: `/etc/ssl/certs/ca-certificates.crt`
  on Linux, or a bundle file you point it at.
- [ ] **C3. Path validation and host names.**
  - Build the chain from leaf to a trusted root, and check every signature.
  - Check validity dates, that each issuer is a CA, path length limits, `keyCertSign` and `serverAuth`.
  - Reject unknown critical extensions.
  - Match the host name (RFC 6125/9525): DNS names in the SAN, the wildcard rules, IP addresses.
  - **Done when** every one of these fixtures gets the right answer, each with its own reason code:
    a valid chain, expired, not yet valid, wrong host, wildcard edge cases, missing intermediate,
    untrusted self-signed, tampered signature, non-CA intermediate, path length exceeded, wrong EKU.
    Also a few real public chains (captured with `openssl s_client -showcerts`) validated against the
    system bundle at a fixed date.

## Phase D — TLS 1.2

Scope: RFC 5246, with only the modern pieces:
- **Cipher suites:** `ECDHE_RSA_WITH_AES_128_GCM_SHA256` and `ECDHE_ECDSA_WITH_AES_128_GCM_SHA256`,
  with ECDHE over P-256 (RFC 8422).
- **Extensions:** SNI (RFC 6066), signature_algorithms, supported_groups, extended master secret
  (RFC 7627), renegotiation_info (RFC 5746).

- [ ] **D1. Record layer.** The 5-byte record header; handshake messages split across, or packed
  into, records; alerts; size limits.
- [ ] **D2. Handshake messages.** Encode and decode ClientHello (with the extensions above),
  ServerHello, Certificate, ServerKeyExchange, ServerHelloDone, ClientKeyExchange, ChangeCipherSpec
  and Finished.
- [ ] **D3. Key schedule.** Master secret (the extended version), key block, Finished
  `verify_data`, all checked against test vectors.
- [ ] **D4. Record protection.** AES-128-GCM with the explicit nonce, and associated data of
  sequence number, type, version and length. Each direction has its own sequence counter.
- [ ] **D5. Client.**
  - Handshake with `openssl s_server` on 10.0.0.1, over our TCP over `tun0`.
  - Check the server's signature over its key exchange, and validate its certificate (Phase C).
  - **Done when** we talk to `openssl s_server` with both RSA and ECDSA certificates, and refuse bad
    certificates with the right alert.
- [ ] **D6. Server.** Our test certificate and key; `openssl s_client` and `curl --cacert` connect to us.
- [ ] **D7. `TlsStream` and robustness.**
  - An async `Stream` over TLS.
  - `close_notify` handling.
  - The right alert for every failure: bad MAC, unexpected message, protocol version, handshake failure.
  - Refuse renegotiation.
  - A garbage-input fuzz test, which must never crash or hang.

## Phase E — HTTP/1.1

- [ ] **E1. Messages** (RFC 9110/9112).
  - Request and response lines, header fields, bodies by `Content-Length` and by chunked transfer
    encoding.
  - Limits on line, header and body sizes.
  - Strict parsing: reject conflicting `Content-Length` values and bad chunk sizes.
- [ ] **E2. Server.**
  - Request routing, keep-alive connections, serving static files from a sandboxed folder.
  - **Done when** `curl` gets files over `http://` and `https://` (with our TLS), including several
    requests on one connection.
- [ ] **E3. Client.**
  - GET, POST, keep-alive, redirects (with a limit), and `https://` with certificate validation.
  - **Done when** it works against `python3 -m http.server`, `openssl s_server -WWW` and our own server.

## Phase F — FTP and FTPS

- [ ] **F1. The control protocol** (RFC 959): commands, multi-line replies, reply codes, the session
  state machine.
- [ ] **F2. Server.**
  - Commands: USER, PASS, PWD, CWD, CDUP, TYPE, PASV, EPSV (RFC 2428), LIST, NLST, RETR, STOR, DELE,
    MKD, RMD, SIZE, QUIT.
  - A separate TCP data connection for each transfer, and everything confined to one root folder.
  - **Done when** `curl ftp://` lists, downloads and uploads.
- [ ] **F3. Client.** The same commands, in passive mode. **Done when** it works against `vsftpd` and
  against our own server.
- [ ] **F4. FTPS** (explicit, RFC 4217).
  - Upgrade the control connection with `AUTH TLS`, then `PBSZ 0` and `PROT P`.
  - Every data connection runs TLS too.
  - **Done when** `curl --ssl-reqd ftp://` works against our server, and our client works against
    `vsftpd` with SSL enabled.

## Phase G — SSH-2 and SFTP

SSH is a second, separate secure protocol, about as large as TLS.

- [ ] **G1. Transport basics** (RFC 4253, data types from RFC 4251): the version exchange, the binary
  packet format with padding, and KEXINIT algorithm negotiation.
- [ ] **G2. Key exchange.**
  - `ecdh-sha2-nistp256` (RFC 5656), the exchange hash, and the host key signature
    (`ecdsa-sha2-nistp256`, or `rsa-sha2-256` from RFC 8332).
  - Key derivation, NEWKEYS, and checking the host key against a pinned SHA-256 fingerprint
    (`known_hosts` style).
- [ ] **G3. Packet protection.** `aes128-ctr` with `hmac-sha2-256` (RFC 6668): CTR mode is ours, and
  MAC sequence numbers are counted per direction. Optionally also `aes256-gcm@openssh.com`.
- [ ] **G4. User authentication** (RFC 4252): password, and public key (ECDSA).
- [ ] **G5. Connection protocol** (RFC 4254): channels, window adjustments, the `session` channel,
  and the `sftp` subsystem request.
- [ ] **G6. SFTP client** (version 3, from the `draft-ietf-secsh-filexfer-02` draft).
  - Operations: init, open, read, write, close, opendir, readdir, stat, remove, mkdir, rename.
  - **Done when** it uploads and downloads files against OpenSSH `sshd`, checked with SHA-256.
- [ ] **G7. SSH server with the SFTP subsystem.**
  - Our host key, password and public-key logins, files confined to one folder.
  - **Done when** OpenSSH `sftp` and `curl sftp://` both work against it.

## Phase H — Hardening and documentation

- [ ] **H1. Fuzzing.** Random and mutated input for every parser (DER, X.509, TLS records, HTTP,
  FTP replies, SSH packets): the result must be a clean rejection, never a crash, a hang or runaway
  memory.
- [ ] **H2. Limits and timeouts.** Idle, handshake and request timeouts; connection limits; slow-client
  protection.
- [ ] **H3. Documentation.** README sections for each layer, and an updated study guide.

---

## Size

About **32 milestones**:

| Phase | Milestones |
|---|---|
| Async core | 3 |
| Crypto foundations | 2 |
| X.509 | 3 |
| TLS 1.2 | 7 |
| HTTP | 3 |
| FTP/FTPS | 4 |
| SSH/SFTP | 7 |
| Hardening | 3 |

TLS and SSH are the big ones. The milestone with the most risk is **A1**, because it rewrites the
concurrency model under everything that already works. The existing 250 tests are what make that
safe.

## What you'll need to do

- `sudo apt install vsftpd` before F3, and `sudo apt install openssh-server` before G6, inside WSL.
  Each also needs a small config change (a test user or folder, a listening address), which we'll
  write down when we get there.
- Run `sudo bash scripts/tun-up.sh` whenever WSL has restarted.
