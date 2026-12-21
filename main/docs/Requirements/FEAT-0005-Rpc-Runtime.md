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
Request APIs MUST accept an explicit traceparent string. An empty string MUST
represent absent trace context. The session MUST send the supplied value
unchanged when it satisfies the protocol's ASCII and length rules.

**Security:** Applications own valid CBOR production. Protocol byte limits apply
before transmission. Serializer errors MUST NOT send a partial request.

**Acceptance:** Tests verify raw bytes, typed serialization, omitted arguments,
missing serializers, metadata rejection, and absence of Dahomey dependencies.
Tests also check explicit and empty traceparent values and invalid string
rejection before transmission.

### FEAT-0005-002 - Concurrent correlation and dispatch

Each peer MUST allocate distinct flow IDs for its simultaneously active outbound
flows. A peer MAY reuse a flow ID after the previous flow has ended.
Requests MUST use message ID and status zero. Responses MUST use the request flow
ID and message ID. A peer MUST ignore stale or unmatched well-formed responses.
Responses MUST echo the request traceparent without copying authorization.
Servers MUST initialize a session before dispatch. Handlers MAY respond out of
order but MUST send at most one final response per request.
An exception or missing response MUST be reported and produce a safe 500 when
no response has started and the connection remains usable.

**Security:** Malformed frames and invalid status codes MUST fail the session. Servers MUST
NOT automatically copy authorization into responses. A required error observer
makes session and handler failures visible.

**Acceptance:** Tests force out-of-order replies, validate response IDs and
payload lifetime, and exercise throwing, missing, and invalid responses.
Tests check that responses echo traceparent and do not copy authorization.

### FEAT-0005-003 - Limits, cancellation, and shutdown

The runtime MUST enforce configurable message and concurrency limits. Defaults
MUST be 16 MiB/message, 64 KiB/header, 16 payloads, 8 MiB/payload,
64 in-flight requests per direction/session, and 128 sessions/server. Capacity exhaustion
MUST fail explicitly. Requests MUST NOT retry or impose an implicit timeout.
Canceled sent requests MUST retain correlation capacity until response or
disconnect. Disconnect MUST fail pending requests. Shutdown MUST cancel and
await tracked session work. A request canceled before transmission MUST release
its pending slot without closing the session. Session initialization MUST be
canceled when the peer disconnects, and its cleanup MUST be awaited.
Disconnect MUST signal lifetime cancellation before awaiting notification cleanup.
A final response MUST release completed outbound work before becoming observable,
unless cancellation writes still reserve that flow.

**Security:** Limits bound admitted work, not arbitrary application delegates.
Handlers MUST honor cancellation. Applications MUST tune aggregate limits to
their deployment memory budget.

**Acceptance:** Tests check cancellation with late replies, capacity recovery,
disconnect failure, canceled initialization, shutdown of waiting work and
sequential requests at the in-flight limit.

### FEAT-0005-004 - Symmetric bidirectional sessions

After connection establishment, either peer MUST be able to send requests and
handle incoming requests over the same connection. `RpcSession` MUST own the
shared send, receive, dispatch, and correlation behavior. Connection setup
wrappers MUST NOT restrict request direction.

Outbound pending requests and inbound active requests MUST use separate ID
spaces. Opposite-direction requests MAY have equal IDs concurrently. The receive
loop MUST continue processing responses while application handlers await reverse
requests or overload responses await transport writes. Pending overload
responses MUST be bounded separately from active handlers; if that bound is
exhausted, the session MUST fail rather than block the receive loop or buffer
unbounded work. Server initialization MAY send and await requests; inbound application
dispatch MUST wait until that initialization finishes. A peer without an inbound
handler MUST respond 501 without disabling its outbound request path.

**Security:** A response MUST resolve only a locally pending request. Inbound
capacity and outbound capacity MUST be bounded separately. Handler failures
without an error observer MUST fault the session rather than disappear.

**Acceptance:** Tests overlap ID one in both directions, perform requests during
session initialization, await nested requests inside handlers, and verify 501
on sessions without handlers. Tests exercise simultaneous overload under write
backpressure. Native verification exercises a reverse request.

### FEAT-0005-005 - Long-running request flows

The initiator is the peer that sends a request. The receiver is the peer that
receives it. Either peer MAY initiate a flow. A long-running request MUST use
the same `req` envelope as an ordinary request. The request message ID MUST be
zero. The receiver MAY send `not` messages before its final `res`. Each
notification and final response MUST use the request flow ID and message ID.
Notifications MUST have status zero. The receiver MUST NOT send notifications
after its final response. The final response MUST terminate the flow.
The receiver MUST ignore a duplicate request ID while its flow is active.
The receiver MUST accept a reused flow ID after its previous flow has ended,
subject to the normal inbound capacity limit.

**Security:** Per-direction flow ID spaces prevent an opposite-direction flow
from resolving the wrong request. Message and concurrency limits apply.

**Acceptance:** Tests exercise ordered notifications, final response,
bidirectional correlation, active duplicates and completed ID reuse.

```mermaid
sequenceDiagram
    participant I as Initiator
    participant R as Receiver
    I->>R: REQ (flow F, message 0)
    R->>I: NOT (flow F, message 0)
    I->>R: CAN (flow F, message 1)
    opt Cancellation response
        R->>I: CRS (flow F, message 1; status 201 or 300-499)
    end
    R->>I: NOT (flow F, message 0)
    R->>I: RES (flow F, message 0)
```

### FEAT-0005-006 - Cancellation requests and responses

The initiator MAY send multiple `can` messages with the flow ID and a fresh,
increasing uint16 message ID for each attempt. A `can` MUST have status zero
and MAY contain target-specific payloads. The receiver MAY send one `crs` for
each `can`, echoing its flow and message IDs. A `crs` MUST use status 201 or
300 through 499. A `crs` MUST NOT end the flow. Notifications MAY follow a
`can` or `crs`. When `res` arrives, unresolved cancellation attempts MUST
complete with a local cancelled outcome. Well-formed messages that do not match
an active flow MUST be ignored. Invalid status codes MUST fail the
session. The runtime MUST bound pending cancellation attempts and reject
message ID exhaustion without reuse.

**Security:** Cancellation payloads are untrusted. Applications own target
authorization and cancellation decisions.

**Acceptance:** Tests exercise repeated attempts, different response statuses,
optional responses, completion races and the pending-attempt limit.

### FEAT-0005-007 - Bounded notification delivery

Notification callbacks MUST execute outside the receive loop and in wire
order. The final response MUST be exposed after accepted notifications have
been delivered. Pending cancellation attempts MUST be completed when the final
response arrives, independently of notification delivery. Applications MUST
be able to select a bounded queue that either fails the flow on overflow or
drops notifications. Dropped notifications MUST be observable. Overflow MUST
NOT prevent unrelated flows from progressing.
Duplicate final responses MUST NOT schedule additional cleanup work.
A notification canceled before transmission MUST NOT close the session.
Shutdown MUST release the session's pending-flow references after awaiting
notification delivery and queued cancellation writes, including for flows
that failed before receiving a final response.

**Security:** Bounded queues limit retained frame memory. Applications MUST
honor callback cancellation and choose limits for their memory budget.

**Acceptance:** Tests block a callback, exercise both overflow policies, and
verify that an unrelated request can complete. Tests cover duplicate final
responses, cancellation-aware cleanup on EOF and unsent notification cancellation.
Tests verify failed-flow retirement after notification cleanup on disposal and
peer disconnect.

### FEAT-0005-008 - Session establishment and listener ownership

A session factory MUST provide URI, reusable connector and open-connection
establishment. `ConnectAsync` MUST return after the first successful initialization.
`CreateSession` MUST allow configuration before `Start`. `Start` MUST launch once.
Offline requests MUST fail without buffering. A factory listener MUST start
accepting immediately and own its accepted sessions. It MUST expose its actual
endpoint and final completion. Configuration MUST precede traffic. Connection
initialization MUST permit reverse requests while inbound dispatch waits.
Shutdown MUST cancel initialization. Session completion and disposal initiated
outside initialization MUST await cleanup. Disposal initiated by an active
initializer MUST stop its connection without joining that initializer.
Disconnect notifications MUST report one reason per connection after cleanup.

**Security:** Limits and mandatory listener error reporting remain in force.
Setup and observer failures MUST remain visible.

**Acceptance:** Tests cover explicit startup, duplicate start, bidirectional
initialization, failed configuration, ownership, disconnect during setup and
initializers disposing their own sessions without blocking external cleanup.

### FEAT-0005-009 - Connection retry and isolation

Reconnect MUST be opt-in and apply only to URIs and reusable connectors.
Retry MUST use bounded exponential backoff with jitter and cancelable waits.
A stable Ready interval MUST reset the retry budget.
Only transient transport failures and remote EOF MAY trigger retries.
Protocol, application setup, observer failures and intentional shutdown MUST
NOT trigger retries. Requests and cancellation messages MUST NOT be replayed.
Each connection MUST own independent correlation, dispatch, tokens and bindings.
Pending flows MUST fail on disconnect. Old proxies and exported references MUST
NOT become valid on a later connection. Completion MUST span all retry attempts
and await final cleanup. Disconnect MUST cancel outstanding writes.
Retry MUST await their completion and transport disposal.
Exhaustion MUST expose the last failure.

**Security:** Retry is not authenticated peer continuity or wire-level resumption.
Applications MUST reinitialize bindings and obtain fresh remote proxies.

**Acceptance:** Tests cover initial failures, bounded delays, exhaustion, backoff
cancellation, flapping and stable reset, no replay, one-shot connections,
stale proxies and resumed bidirectional requests.

## Design

`RpcSessionFactory`, `RpcSessionListener`, `RpcSession`, `RpcOptions`, and
`IArgumentSerializer` live in `Mauve.Rpc`. The factory owns establishment policy;
the listener owns acceptance and session initialization. `RpcSession` owns the
logical relationship and delegates connected behavior to isolated connection
state. This intentionally replaces the removed `RpcClient` and `RpcServer` API.
[ADR-008](../Architecture/ADR-008-Session-Establishment-And-Reconnect.md) records
the breaking migration and reference lifetime boundary.
Each peer has its own outbound flow ID counter; message type distinguishes incoming
responses from independent incoming requests using the same flow ID. The counter
wraps and skips IDs still reserved by active or draining outbound flows.

`Request` deliberately keeps the requested name rather than
the usual `Async` suffix. Callers provide target, authorization, trace context,
custom headers, arguments, extra payloads, and cancellation; the runtime owns
flow and message IDs, message type, and request status.
`StartRequestAsync` exposes notifications and explicit cancellation.
`OnRequestFlowAsync` handles every incoming request; an immediate reply sends
only the final response, while a long-running flow may also send notifications.
`OnCancelAsync` handles cancellation requests. `RpcOptions` bounds pending
cancellations and the notification queue. The receiver serializes each flow's
outgoing messages. Cancellation tokens still cancel local waits; they do not
send a `can`.
Completed inbound IDs are not retained indefinitely. Ordered delivery and the
terminal response separate successive uses of an ID. The wire format cannot
distinguish a nonconforming late message from a previous flow after that ID is
reused. Handler cleanup and outgoing cancellation sends remain bounded and
tracked across flow completion.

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

See [RpcTests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Tests/RpcTests.cs) and the
[bidirectional tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Tests/BidirectionalTests.cs), plus the
[validation ledger](../validation-gaps.md). Tests must actually run to be evidence.

## Diagrams

```text
peer A RpcSession <-- requests + responses --> peer B RpcSession
  local pending IDs                           local pending IDs
  inbound active IDs                          inbound active IDs
```
