# FEAT-0005: Request and response runtime

## Status

**ACTIVE**

## Capability

Connected peers correlate concurrent requests and dispatch requests to async
application handlers, independently of which peer established the connection.

## Context

The runtime composes the existing protocol and transport interfaces without
referencing a concrete transport or CBOR implementation.
[ADR-003](../Architecture/ADR-003-Rpc-Runtime-And-Transports.md) records boundaries.

## Requirements

### FEAT-0005-001 - Raw and typed requests

A session MUST offer raw CBOR and generic argument request overloads. The generic
overload MUST use an optional application-supplied serializer-neutral interface.
Non-null typed arguments without a serializer MUST fail before sending. Null
typed arguments and empty raw bytes MUST produce an empty first
`arguments`/`cbor` payload. Other payloads MUST retain their order.
The runtime MUST NOT decode argument contents or depend on Dahomey.Cbor.

**Security:** Applications own valid CBOR production. Protocol byte limits apply
before transmission. Serializer errors MUST NOT send a partial request.

**Acceptance:** Tests verify raw bytes, typed serialization, omitted arguments,
missing serializers, metadata rejection, and absence of Dahomey dependencies.

### FEAT-0005-002 - Concurrent correlation and dispatch

Each peer MUST allocate unique outbound IDs without reuse during a connection lifetime.
Requests MUST use sequence and status zero. Responses MUST use the request ID
and sequence one. A peer MUST reject responses without an outstanding outbound ID.
Servers MUST initialize a session before dispatch. Handlers MAY respond out of
order but MUST send at most one final response per request.
An exception or missing response MUST be reported and produce a safe 500 when
no response has started and the connection remains usable.

**Security:** Invalid conversation metadata MUST fail the session. Servers MUST
NOT automatically copy authorization into responses. A required error observer
makes session and handler failures visible.

**Acceptance:** Tests force out-of-order replies, validate response IDs and
payload lifetime, and exercise throwing, missing, and invalid responses.

### FEAT-0005-003 - Limits, cancellation, and shutdown

The runtime MUST enforce configurable message and concurrency limits. Defaults
MUST be 16 MiB/message, 64 KiB/header, 16 payloads, 8 MiB/payload,
64 in-flight requests per direction/session, and 128 sessions/server. Capacity exhaustion
MUST fail explicitly. Requests MUST NOT retry or impose an implicit timeout.
Canceled sent requests MUST retain correlation capacity until response or
disconnect. Disconnect MUST fail pending requests. Shutdown MUST cancel and
await tracked session work.

**Security:** Limits bound admitted work, not arbitrary application delegates.
Handlers MUST honor cancellation. Applications MUST tune aggregate limits to
their deployment memory budget.

**Acceptance:** Tests check cancellation with late replies, capacity recovery,
disconnect failure, and shutdown of a waiting handler.

### FEAT-0005-004 - Symmetric bidirectional sessions

After connection establishment, either peer MUST be able to send requests and
handle incoming requests over the same connection. `RpcSession` MUST own the
shared send, receive, dispatch, and correlation behavior. Connection setup
wrappers MUST NOT restrict request direction.

Outbound pending requests and inbound active requests MUST use separate ID
spaces. Opposite-direction requests MAY have equal IDs concurrently. The receive
loop MUST continue processing responses while application handlers await reverse
requests. Server initialization MAY send and await requests; inbound application
dispatch MUST wait until that initialization finishes. A peer without an inbound
handler MUST respond 501 without disabling its outbound request path.

**Security:** A response MUST resolve only a locally pending request. Inbound
capacity and outbound capacity MUST be bounded separately. Handler failures
without an error observer MUST fault the session rather than disappear.

**Acceptance:** Tests overlap ID one in both directions, perform requests during
session initialization, await nested requests inside handlers, and verify 501
on sessions without handlers. Native verification exercises a reverse request.

## Design

`RpcClient`, `RpcServer`, `RpcSession`, `RpcOptions`, and `IArgumentSerializer`
live in `Mauve.Rpc`. `RpcSession` owns both request overloads and all connected
behavior. `RpcClient` is a thin convenience subclass for an established local
connection; `RpcServer` owns listening and session initialization only.
Each peer has its own outbound ID counter; message type distinguishes incoming
responses from independent incoming requests using the same ID.

`Request` deliberately keeps the requested name rather than
the usual `Async` suffix. Callers provide target, authorization, trace context,
custom headers, arguments, extra payloads, and cancellation; the runtime owns
IDs, message type, sequence, and request status.

Outbound messages are buffered once before framing to validate before network
output. MemoryStream capacity may exceed encoded length due to growth. Received
frames use stable GC-owned arrays, not returned pooled buffers. A response stays
valid after client disposal. This incurs bounded per-message buffering; no
throughput or allocation performance claim is made.

Error callbacks receive exceptions for application-controlled diagnostics.
Applications MUST redact sensitive details. Client `Completion` and disposal
propagate terminal connection failures. Idle peer EOF completes normally; EOF
with outstanding requests faults them and completion. Raw transports provide no
authorization. Without a handler, 501 is an explicit unsupported-operation
response. An installed handler must report failures through its error observer
or the session faults; a configured observer permits a safe 500 and continued use.

## Metrics Impact

**Instruments:** none - callbacks and completion tasks expose runtime failures.

**Emission points:** none.

**Tags:** none.

**Privacy:** The runtime does not log message contents.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See [RpcTests](../../tests/Mauve.Rpc.Tests/RpcTests.cs) and the
[bidirectional tests](../../tests/Mauve.Rpc.Tests/BidirectionalTests.cs), plus the
[validation ledger](../validation-gaps.md). Tests must actually run to be evidence.

## Diagrams

```text
peer A RpcSession <-- requests + responses --> peer B RpcSession
  local pending IDs                           local pending IDs
  inbound active IDs                          inbound active IDs
```
