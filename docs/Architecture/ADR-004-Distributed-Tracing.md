# ADR-004: Activity context across RPC sessions

## Status

Proposed. The behavior in this decision is not implemented.

## Context

[FEAT-0007](../Requirements/Planned/FEAT-0007-Distributed-Tracing.md) proposes
connecting distributed traces across RPC participants. The existing message
format contains a length-prefixed ASCII traceparent. The protocol reader preserves
ASCII values, while `RpcSession.Request` requires callers to supply one.
Responses echo that value. Sessions are bidirectional: either endpoint can
send requests, including reverse requests from inside a handler.
[ADR-003](ADR-003-Rpc-Runtime-And-Transports.md) describes the runtime boundary,
correlation, and cancellation behavior.

Automatically replacing explicit traceparent values would change an existing public
contract. Starting an Activity without an appropriate remote parent could join
unrelated traces. Requiring a listener on every participant would break
context propagation through unobserved intermediaries.

## Proposed decision

Implement tracing at the session boundary rather than in protocol readers,
writers, or transports. A library-owned `ActivitySource` creates client and
server Activities with stable, low-cardinality names. Incoming requests use a
remote parent decoded from the traceparent field. The handler executes with its
server Activity current, including across awaits. Reverse requests use the same
outbound mechanism as forward requests.

Add separate automatic raw and typed request paths. Keep existing explicit-string
overloads and their wire behavior unchanged. The automatic path writes the
client Activity context when one is created; otherwise it forwards a usable
ambient W3C context. If neither exists, it writes an empty string.
Existing callers must opt into the automatic path to obtain connected client
spans. Final responses continue to echo the request value and resolve by flow
ID and per-flow message ID within the outbound ID space. Opposite-direction
flows use separate ID spaces.

Interpret valid W3C version `00` traceparent strings as Activity contexts and
mark incoming contexts as remote. Zero IDs, unsupported versions, and unusable
context mean no remote parent; they do not invalidate the RPC. Protocol-layer
validation and ASCII value preservation remain unchanged. The automatic path
cannot use a non-W3C Activity as a W3C parent. The variable-length field can
represent extensions, but future semantics still require runtime support.

When a valid remote parent is received but `ActivitySource.StartActivity`
returns no Activity, use a scoped propagation-only Activity as the initial
design for making the context available to the handler and its outgoing calls.
It must not install a listener or override a global sampling decision. A
propagation-only Activity may introduce an intermediate span ID that no
exporter records. Verify this behavior, including listener-declined sampling,
before finalizing the implementation. Without a usable remote parent and
without an observable server Activity, do not manufacture a trace.

Inbound execution must be isolated from Activities captured during session
creation or receive-loop execution. In particular, passing a default parent to
an API that falls back to `Activity.Current` is not sufficient to guarantee a
new root. Scope and restore context correctly across asynchronous dispatch,
capacity rejection, handlerless requests, exceptions, and cancellation.
Do not let concurrent requests or bidirectional requests share mutable
Activity state.

Client spans end when the local request returns, fails, or is canceled.
Server spans cover dispatch through the response attempt or terminal failure.
A sent request may retain its correlation slot after local cancellation under
ADR-003; a late response does not extend or modify its completed client span.
Do not infer HTTP status semantics for arbitrary RPC status values. Avoid
exception messages and other sensitive values in telemetry.

The design propagates traceparent only. It does not automatically transmit
tracestate or baggage, alter custom headers, install an exporter, or send
telemetry to a central platform. Applications choose listeners, sampling,
exporters, and transport protection. Trace context is untrusted and cannot
authorize a request.

## Consequences

Existing explicit-string callers do not automatically produce connected
outbound client spans. Adoption requires the new automatic path. This Activity
proposal does not itself change the wire layout. The earlier unreleased binary
layout is incompatible with the current string layout and requires migration.

An unobserved participant can keep a trace connected, but a propagation-only
Activity can leave an unexported intermediate span in the graph. The design
must respect listener sampling and must not present propagation-only context as
an exported span. Tracestate-dependent vendor behavior and baggage propagation
are not provided.

Activity creation and context conversion add work and may allocate. The design
does not add payload copies or dependencies and makes no numeric performance
claim. NativeAOT and compatibility remain subject to focused verification.
Tracing metadata excludes credentials, payloads, custom headers, arbitrary
targets, and raw traceparent values.

Acceptance conditions and planned tests are in
[FEAT-0007](../Requirements/Planned/FEAT-0007-Distributed-Tracing.md). They are
not evidence of an implementation or a passing test run.
