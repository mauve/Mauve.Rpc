# FEAT-0004: Framed socket transports

## Status

**ACTIVE**

## Capability

Transport-independent framed connections carry RPC messages over raw TCP or
Unix-domain sockets.

## Context

These transports add framing around the unchanged
[message format](FEAT-0001-Message-Format.md).
They provide neither encryption nor authentication.
[ADR-003](../Architecture/ADR-003-Rpc-Runtime-And-Transports.md) records ownership.

## Requirements

### FEAT-0004-001 - Stream framing

A connection MUST deliver frames reliably and in serialized send order.
A connection MUST prefix each message with its uint32 little-endian byte length,
excluding the prefix. It MUST serialize writes and read complete frames across
arbitrary stream splits. It MUST reject zero or oversized lengths before
allocating content. EOF between frames MUST return no frame; EOF within a frame
MUST fail. Received memory MUST remain valid after subsequent reads and disposal.
A failed started write or incomplete read MUST close the connection.
Cancellation before a write starts MUST be distinguishable from a possibly
partial write and MUST leave the connection usable.

**Security:** A configured positive frame limit bounds untrusted allocations.
Callers MUST keep send buffers unchanged until the send completes.

**Acceptance:** Framing tests check wire bytes, fragmentation, consecutive frames,
truncation, size boundaries, concurrent writers, and real socket exchanges.

### FEAT-0004-002 - TCP endpoints

The TCP transport MUST connect and listen using `tcp://IP:PORT/`, including
bracketed IPv6 addresses. It MUST reject credentials, non-root paths, queries,
fragments, and nonnumeric addresses. A listener MAY bind port zero and MUST
expose its assigned endpoint. Connect and accept MUST support cancellation.

**Security:** TCP is plaintext. Applications own peer authentication and network
access control.

**Acceptance:** Tests use a real ephemeral loopback listener and reject invalid
endpoint forms before connecting.

### FEAT-0004-003 - Unix endpoints and ownership

The Unix transport MUST use `unix:///absolute/path.sock` without an authority,
credentials, query, fragment, or embedded NUL. Unsupported platforms MUST fail
explicitly. It MUST NOT unlink endpoint paths, including on disposal. A caller
MUST remove its own stale socket only after establishing ownership and shutdown.

**Security:** Not unlinking avoids deleting pre-existing or replacement files.
Applications MUST use directories with appropriate access permissions.

**Acceptance:** Tests perform a real socket exchange and verify preservation of
pre-existing and replacement files. Unsupported environments are not passes.

### FEAT-0004-004 - Transport factories and close signals

Transport factories MUST declare URI support without network I/O.
Runtime URI resolution MUST reject zero or multiple matching registrations.
Factories MUST create owned connections and listeners with the configured frame
limit. TCP and Unix factories MUST preserve their endpoint validation rules.
An optional transport close signal MUST retain its reason and error for later
observers. It MUST NOT consume frames or require a second reader.
Stream transports MUST signal observed EOF, fatal I/O or local disposal.

**Security:** Explicit registration avoids dynamic discovery. Invalid endpoints
and frame limits MUST fail before network acquisition.

**Acceptance:** Factory tests reject unsupported and ambiguous URIs. Framing and
session tests exercise close reasons, cancellation and initialization shutdown.

## Design

Shared contracts and framing live in `Mauve.Rpc.Transport`; concrete transports
live in separate TCP and Unix projects. A connection owns its duplex stream;
listeners transfer accepted connection ownership. The default frame limit is
16 MiB. Validation errors and socket failures propagate as exceptions.

Unix binds use a caller-owned endpoint wrapper to disable .NET's automatic
path deletion, which does not check whether the bound path has been replaced.
This intentionally requires explicit stale-socket cleanup.

## Metrics Impact

**Instruments:** none - this initial transport API exposes failures directly.

**Emission points:** none.

**Tags:** none.

**Privacy:** No payload or credential logging.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See [TransportTests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Tests/TransportTests.cs) and the
[validation ledger](../validation-gaps.md). Source links do not establish runs.

## Diagrams

```text
stream = [uint32 length][message bytes][uint32 length][message bytes]...
```
