# FEAT-0009: RPC session middleware

## Status

**PLANNED**

## Capability

Applications can configure middleware for a bidirectional RPC session. The
middleware can observe request flows and encoded frames, short-circuit inbound
requests, and map inbound handler exceptions to responses. Applications supply
the middleware; this feature does not provide a tracing exporter or a built-in
exception mapper.

## Context

[FEAT-0005](../FEAT-0005-Rpc-Runtime.md) owns session behavior, request
correlation, long-running flows, cancellation, and failure handling.
[FEAT-0007](../FEAT-0007-Distributed-Tracing.md) owns the existing Activity
instrumentation and traceparent behavior.
[FEAT-0008](../FEAT-0008-Generated-Interface-Bindings.md) owns generated
dispatch and typed calls. [ADR-006](../../Architecture/ADR-006-Rpc-Session-Middleware.md)
proposes the middleware boundary and records its tradeoffs.

A *flow* is one request, its notifications and cancellation attempts, and its
final response or local failure. Either peer can initiate a flow. *Inbound*
and *outbound* describe the direction of a request relative to one session,
not the direction of every message in that flow. A *frame* is the complete
message buffer passed to or returned by `ITransportConnection`; it excludes
transport-specific length prefixes. An observer is application code that
receives flow or frame events.

## Requirements

### FEAT-0009-001 - Session configuration

An application MUST be able to configure middleware before a session starts
processing traffic. The same capability MUST apply to `RpcSession`,
sessions established by `RpcSessionFactory`, and accepted sessions. Accepted sessions MUST
use their configured pipeline during session initialization, including
outbound requests sent by initialization. A session's middleware configuration
MUST remain fixed for its lifetime. With no middleware configured, existing
session behavior MUST remain unchanged.

**Security:** Middleware configuration MUST be local to the session. A peer
MUST NOT be able to install or change middleware through a wire message.

**Acceptance:** Planned tests configure each session entry point, including an
initialization request. They check that sessions do not share configuration
unless the application supplies it and that an empty pipeline preserves
existing request and failure behavior.

### FEAT-0009-002 - Inbound request pipeline

The session MUST invoke inbound middleware in registration order around
generated dispatch and the raw fallback handler. Middleware that invokes the
next stage MUST observe its completion before its own completion. A stage MUST
NOT invoke its next stage more than once for the same request. Middleware MAY
short-circuit an inbound request by sending its final response without invoking
the next stage. A stage that returns without a final response MUST use the
existing missing-response failure behavior.

The pipeline MUST run outside the receive loop. It MUST permit a handler or
middleware stage to await a reverse request. The session MUST retain its
existing final-response, notification ordering, correlation, capacity, and
shutdown rules.

**Security:** Short-circuit responses MUST pass the same status, payload,
correlation, and size validation as handler responses. Middleware MUST NOT
grant access merely because a peer supplied a target or other metadata.

**Acceptance:** Planned tests verify registration and unwind order, rejection
of a second next-stage invocation, short-circuiting, missing responses, reverse
requests, generated dispatch, and raw fallback. Tests exercise concurrent flows
and the single-final-response rule.

### FEAT-0009-003 - Bidirectional flow observation

An application MUST be able to observe inbound and outbound flow lifecycles
without intercepting request handling. Flow events MUST identify the local
request direction and flow ID. Events for cancellation messages MUST also
identify the per-flow message ID. Events MUST distinguish request start,
notification, cancellation request, cancellation response, final response,
local cancellation, failure, and local flow completion. Events MUST
distinguish messages sent from messages received. The observer MUST receive
events for each flow in the order the session records them.

Flow events for received messages MUST describe messages accepted for a
correlated flow, not stale or unmatched messages. A final response event MUST
NOT imply that accepted notification callbacks have finished. A local
cancellation event MUST NOT imply that the remote flow ended or that a wire
cancellation was sent. For an outbound flow, local completion MUST follow
completion of accepted notification delivery or its failure. For an inbound
flow, local completion MUST follow request-stage completion. The session MUST
NOT claim to observe cancellation of a wait performed outside the session API.

**Security:** Flow IDs are session-local correlation values, not identities or
authorization evidence. Flow observation MUST NOT implicitly log or export
request metadata or contents.

**Acceptance:** Planned tests cover both request directions, equal IDs in
opposite directions, generated and raw calls, notifications, repeated
cancellation attempts, final-response races, local cancellation, failed
notification delivery, and unmatched messages. They verify the distinction
between a final response and local delivery completion. Tests verify per-flow
event ordering without assuming a global order across concurrent flows.

### FEAT-0009-004 - Encoded frame observation

An application MUST be able to opt in to observing complete inbound and
outbound frames. Frame observation MUST be disabled by default. An inbound
frame event MUST describe a frame returned by the transport, including a frame
that the message reader later rejects. An outbound attempt event MUST describe
the encoded frame submitted to the transport. Each attempt MUST have a
corresponding outcome that distinguishes successful send, cancellation before
transmission, and other failure. A successful send MUST NOT be described as
remote receipt.

Frame access MUST be read-only for observers. The frame contract MUST state the
valid access lifetime and whether an observer must copy bytes for later use.
An observer MUST NOT be able to alter bytes used by the session. Inbound frame
events MUST preserve transport receive order. The contract MUST NOT represent
the observation order of concurrent outbound attempts as transport send order.

**Security:** Frames can contain authorization, headers, payloads, and trace
identifiers. The runtime MUST NOT log or export frame contents automatically.
Applications that enable frame observation are responsible for protecting and
redacting retained data.

**Acceptance:** Planned tests compare observed bytes with the buffers at the
transport boundary for requests, responses, notifications, cancellation
messages, and malformed inbound frames. Tests distinguish send outcomes,
exercise concurrent sends, and verify that observer access cannot change
transmitted or parsed bytes.

### FEAT-0009-005 - Bounded observation and failure

The session MUST dispatch observer code outside the receive loop. Observer
work retained by the session MUST have finite event-count and byte bounds.
Bounds MUST include retained frame data. The session MUST fault when an
observer queue reaches a bound or an observer throws. The session MUST expose
that failure through its completion task and fail affected pending work.
An observer failure after a successful send MUST NOT be reported as proof
that the frame was not sent. The runtime MUST NOT retry that send.

When observation remains healthy, each accepted event MUST be delivered once.
When shutdown or observation failure prevents delivery, the session MUST NOT
represent the resulting event stream as complete.

Shutdown MUST signal cancellation to observer work and await the work it
started. Observers MUST honor cancellation. The session MUST release retained
observation data after the work completes or is discarded during shutdown.

**Security:** Bounded retention limits memory consumed by untrusted traffic.
Explicit failure prevents silent loss from being mistaken for a complete wire
trace. Applications MUST treat observers as trusted code.

**Acceptance:** Planned tests block an observer, exhaust each configured
bound, and verify session failure and pending-work cleanup. Tests cover an
observer exception after a successful send, cancellation-aware shutdown,
and reverse-request progress while an observer is delayed but capacity remains.

### FEAT-0009-006 - Exception mapping

Inbound middleware MAY catch an exception from a later request stage and map
it to one validated final response before a final response has started.
The middleware MUST report the caught exception through the configured error
observer. Without an error observer, the session MUST retain the existing
handler-failure behavior instead of silently mapping the exception. A mapped
response MUST NOT include exception details unless application middleware
explicitly supplies them.

Middleware MUST NOT map session-lifetime cancellation to an ordinary response.
An exception after a final response has started MUST NOT cause a second
response. An exception thrown by a mapper or error observer MUST remain
observable through the existing failure path. Transport and protocol failures
MUST retain their existing session-failure behavior.

**Security:** The mapper is application-owned and MUST NOT expose secrets or
internal exception details to an untrusted peer. Mapping MUST NOT bypass
response validation or authorization checks.

**Acceptance:** Planned tests cover a mapped handler exception, an absent or
throwing error observer, a throwing mapper, session cancellation, a failure
after a final response starts, and send or protocol failure. Tests verify the
reported original exception, response status and payload, and absence of a
second final response.

### FEAT-0009-007 - Compatibility and existing tracing

Middleware MUST apply to requests initiated by either peer. Existing public
callers MUST remain source and binary compatible. The middleware feature MUST
NOT change the wire format or require a concrete serializer. The feature MUST
preserve the existing explicit traceparent and Activity contracts. It MUST
remain compatible with NativeAOT without runtime code generation or
metadata-dependent reflection.

**Security:** Existing message validation and per-direction limits MUST apply
when middleware is enabled. Middleware MUST NOT automatically copy
authorization into responses or telemetry.

**Acceptance:** Planned compatibility tests exercise existing callers and
traceparent behavior with no middleware and with middleware enabled. Planned
NativeAOT execution exercises configured middleware on an actual bidirectional
exchange. Tests verify existing limits and response authorization behavior.

## Design

### Scope and dependencies

The proposed design has an ordered inbound request pipeline and separate
observation hooks for flow events and frames. Observation is not itself a
second request pipeline. Both peers use the same session semantics.

The exact public types and registration syntax are not fixed here. They must
allow configuration before traffic begins without changing existing
constructor signatures or their meaning. Server configuration must be
available before `OnSessionAsync` runs. Middleware instances can be invoked
concurrently; applications must make shared instances safe for concurrent use.

Frame observers see RPC message buffers, not TCP or Unix framing prefixes.
An asynchronous observer may require a bounded snapshot to isolate the
session's bytes and preserve their lifetime. The implementation must account
for that memory in its byte bound. No numerical performance claim is made.

Exception mapping handles an exception within the inbound pipeline. The active
runtime requirement currently specifies a reported exception and safe 500 for
a handler failure. Promotion must resolve whether the mapped case requires a
narrow amendment to [FEAT-0005-002](../FEAT-0005-Rpc-Runtime.md#feat-0005-002---concurrent-correlation-and-dispatch).
Until then, the active requirement remains unchanged.

### Configuration and diagnostics

No observers are installed by default. Configured observation limits must be
finite and validated before the session starts. Invalid configuration must
fail explicitly. Observer failures use session completion and pending-work
failure; this proposal adds no logging provider or diagnostic event code.
Applications own observer scheduling, storage, and redaction beyond the
bounded work performed by the session.

## Implementation Plan

1. Resolve the proposed architecture and active-requirement interaction before
   promoting behavior. Design a compatible pre-start registration API.
2. Implement the inbound pipeline and bounded observation boundary without
   blocking the receive loop or changing existing tracing and correlation.
3. Add focused behavioral and compatibility tests, applicable NativeAOT
   execution, feature traceability, and validation-ledger entries.
4. Promote implemented requirements with their tests and evidence; leave any
   unimplemented requirements in `Planned/`.

## Metrics Impact

**Instruments:** none - application observers own their telemetry.

**Emission points:** none for metrics. Configured observers receive flow or
frame events at the specified boundaries.

**Tags:** none are added by the runtime.

**Privacy:** Frames and request context can contain secrets and sensitive
application data. Observation is opt-in and does not imply safe storage.

**Dashboards:** Applications own any dashboards and exporters.

**Tests:** Planned tests check that the runtime does not emit frame contents
or request metadata to logs or telemetry by default.

## Verification

The acceptance cases above are planned, not observed test evidence.
Implementation requires behavioral tests and traceability under the
[feature lifecycle](../README.md), plus the applicable
[validation targets](../../validation-targets.md). NativeAOT-sensitive
behavior requires execution of a published native executable.

## Diagrams

```mermaid
flowchart LR
    Caller[Local caller] --> Outbound[Outbound flow] --> OutFrame[Outbound frame]
    InFrame[Inbound frame] --> Parser[Message parser] --> Pipeline[Inbound middleware pipeline]
    Pipeline --> Dispatch[Dispatch]
    Dispatch --> Generated[Generated dispatch]
    Dispatch --> Raw[Raw fallback handler]
    Outbound -.-> FlowObserver[Flow observer]
    Pipeline -.-> FlowObserver
    OutFrame -.-> FrameObserver[Frame observer]
    InFrame -.-> FrameObserver
```

Both sides can initiate a flow. Observation events do not imply peer receipt.
