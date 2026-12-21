# FEAT-0007: Distributed RPC tracing

## Status

**PARTIAL** - the session instrumentation and focused automatic/explicit
compatibility tests are implemented. The full concurrency, failure,
cancellation, context-carrier, and metadata test matrix remains incomplete.

## Capability

RPC participants connect `System.Diagnostics.Activity` spans across a session.
Either participant can initiate a request or handle one. Applications configure
their own listeners and exporters to send spans to an analysis platform.

## Context

[FEAT-0001-022](FEAT-0001-Message-Format.md#feat-0001-022---traceparent-representation)
defines a length-prefixed ASCII traceparent field and requires the protocol
reader to preserve its value without W3C semantic validation.
[FEAT-0005](FEAT-0005-Rpc-Runtime.md) defines bidirectional sessions,
explicit traceparent request arguments, response correlation, and cancellation.
[ADR-004](../Architecture/ADR-004-Distributed-Tracing.md) describes the
instrumentation and compatibility boundaries.

The terms trace ID, span ID, trace flags, and remote parent refer to
[W3C Trace Context](https://www.w3.org/TR/trace-context/). A usable context has
a version the runtime supports and nonzero trace and span IDs. A listener is a
`System.Diagnostics.ActivityListener`. When a listener declines a server
Activity, a scoped async-flow context carrier preserves the remote context for
automatic outgoing requests without creating an Activity or span.

## Requirements

### FEAT-0007-001 - Traceparent interpretation

The runtime MUST map W3C version `00` Activity context to and from the
traceparent string. The mapping MUST preserve the sampled flag. An automatic
request with no usable context MUST send an empty traceparent. The runtime
MUST treat unsupported versions and zero trace or span IDs as no remote parent.
Invalid trace context MUST NOT cause the runtime to reject an otherwise valid
RPC. The protocol reader MUST preserve ASCII values without interpreting them.

**Security:** Trace context is untrusted. It MUST NOT authenticate a peer or
grant access. Errors MUST NOT expose the traceparent value.

**Acceptance:** W3C string vectors verify IDs and sampled flags. Tests cover
zero IDs, unsupported versions, the empty value, and protocol round trips of
semantically invalid ASCII values.

### FEAT-0007-002 - Automatic outbound propagation

The session MUST provide raw and typed request paths that obtain trace context
without requiring a caller-supplied traceparent. When an observable client
Activity is created, the request MUST carry that Activity's context. The
client Activity MUST be a child of the usable ambient W3C Activity, if one
exists. Without a usable ambient context, an observable client Activity MUST
start a new trace. When no client Activity is created, the automatic request
MUST propagate a usable ambient W3C context if one exists. An ambient
non-W3C Activity MUST NOT be serialized as a W3C parent.

**Security:** Automatically propagated identifiers are correlation metadata,
not proof of identity. The runtime MUST NOT add authorization, payloads, or
custom-header values to tracing metadata.

**Acceptance:** Tests cover raw and typed calls with and without ambient
Activity, listeners, and sampling; they check the transmitted context and
client Activity parent and kind. A non-W3C ambient Activity does not become
a W3C remote parent.

### FEAT-0007-003 - Inbound Activity context

For an inbound request with a usable traceparent, an observable server Activity
MUST use the received context as its remote parent. For an inbound request
without a usable traceparent, an observable server Activity MUST start a new
trace. The session MUST expose the server Activity as `Activity.Current` during
asynchronous request handling. When a valid remote context exists but no
server Activity is created by a listener, the session MUST make the received
context available to automatic outgoing requests throughout handling without
creating an Activity. An inbound request MUST NOT inherit an unrelated Activity
or carried context from session creation or the receive loop. The session MUST
restore the previous execution context when handling ends.

**Security:** A peer controls its incoming trace identifiers. A missing or
invalid context MUST NOT cause unrelated local traces to be joined.

**Acceptance:** Tests assert remote parent IDs, server Activity kind, async
`Activity.Current` when sampled, root behavior for invalid and absent contexts,
and restoration. When a listener declines an inbound Activity, tests assert
that `Activity.Current` remains empty and an automatic reverse request preserves
the received trace context.

### FEAT-0007-004 - Lifetime and isolation

An observable client Activity MUST cover the local automatic request until its
final response, local cancellation, or failure. An observable server Activity MUST
cover request dispatch through the response attempt or terminal failure.
Each runtime-owned Activity MUST end once on every completion path. Server
instrumentation MUST also cover requests rejected for missing handlers or
inbound capacity.
Concurrent requests and reverse requests MUST NOT exchange Activity contexts.
Existing correlation, late-response, and cancellation behavior MUST remain
unchanged. A late response MUST NOT revive or alter a completed client Activity.

**Security:** Context isolation prevents one request from being attributed to
an unrelated request. Failure reporting MUST NOT include credentials or payloads.

**Acceptance:** Tests cover concurrent and out-of-order calls, equal flow IDs in
opposite directions, nested reverse calls, session initialization, 501 and 503
responses, handler and send failures, cancellation, late replies, and shutdown.
They assert span lifetime and parentage as well as existing RPC outcomes.

### FEAT-0007-005 - Existing API and response compatibility

Existing request overloads that accept a traceparent string MUST continue to
send the exact supplied value. Responses MUST continue to echo the received
request traceparent. Final response correlation MUST continue to use the flow ID
and per-flow message ID in the outbound ID space. Cancellation responses MUST
continue to use the flow ID and their per-flow message IDs.
The automatic path MUST NOT use response traceparent as a new parent.

**Security:** Echoed values remain untrusted. Responses MUST NOT automatically
copy authorization.

**Acceptance:** Tests compare explicit request and response values exactly,
including invalid trace context. Existing request callers compile without
source changes. Tests verify automatic response correlation independently of
the response traceparent, including equal flow IDs in opposite directions and
multiple cancellation attempts within a flow.

### FEAT-0007-006 - Bounded tracing metadata

The runtime MUST use stable, low-cardinality Activity operation names. The
runtime MUST NOT add authorization, payloads, custom headers, raw traceparent
values, or arbitrary target strings as Activity tags. Automatic propagation
MUST NOT add or change `tracestate`, baggage, or other custom headers.
The runtime MUST NOT install an exporter, listener, or global sampling policy.

**Security:** Trace IDs enable cross-system correlation and may be sensitive.
Applications are responsible for securing transport and exported telemetry.
No exception message or stack trace is required in Activity tags.

**Acceptance:** Tests inspect emitted Activities and transmitted headers for
the prohibited metadata and verify that application-provided headers remain
unchanged. Tests confirm that no listener or exporter is installed by the
runtime.

## Design

### Scope and dependencies

The proposed design puts instrumentation in `RpcSession`, where both peers
send requests and dispatch inbound calls. `RpcSessionFactory` establishes
sessions and listeners with the same behavior. The protocol and transport
layers remain tracing-neutral. A separate automatic overload for each of the
raw and typed request paths avoids changing the meaning of the existing
explicit-string overloads. Existing callers must adopt an automatic path to get
automatically connected outbound client spans.

Use a library-owned `ActivitySource` with stable names and client/server kinds.
Incoming contexts are remote. When a listener declines a server Activity, a
scoped async-flow context carrier preserves the incoming context for automatic
outgoing requests. The carrier is not an Activity, does not create a span, and
does not bypass listener sampling. It does not guarantee that a central
platform receives every span. See ADR-004 for tradeoffs.

Only traceparent is propagated automatically. Tracestate and baggage are out of
scope. Applications may continue to use their own custom headers, but this
feature does not interpret them as tracing state.

### Configuration and diagnostics

Applications configure and subscribe to the Activity source. The proposed
design adds no exporter, metrics instrument, or diagnostic event code.
Failures retain the runtime's existing error and cancellation contracts.
Application code and telemetry processors must protect trace identifiers.

## Implementation Plan

1. Implement and test W3C context interpretation without changing the protocol
   codec or its acceptance of semantically invalid ASCII traceparent values.
2. Add compatible automatic raw and typed request paths and scoped, bidirectional
   session instrumentation. Resolve the exact Activity APIs and fallback behavior
   with listener, sampling, concurrency, and compatibility tests.
3. Consider migrating the diagnostic CLI's empty-trace request to the automatic
   path. Keep application exporter configuration separate.
4. Promote implemented requirements with behavioral tests, traceability, the
   validation ledger, and applicable NativeAOT verification.

## Metrics Impact

**Instruments:** none - Activity spans are traces, not metrics instruments.

**Emission points:** none for metrics. Planned spans surround outbound requests
and inbound dispatch.

**Tags:** No arbitrary target, authorization, payload, custom-header, or raw
traceparent values. Any additional tags require a bounded, reviewed contract.

**Privacy:** Trace identifiers can correlate operations across systems.
Tracestate and baggage are not propagated by this feature.

**Dashboards:** Applications own trace collection and analysis.

**Tests:** Planned tests inspect Activity metadata; no metrics tests are needed.

## Verification

Focused MSTest/MTP tests in
[DistributedTracingTests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Tests/DistributedTracingTests.cs)
cover automatic context, explicit invalid-value compatibility, and linked
client/server Activities. The [validation ledger](../validation-gaps.md)
records remaining portable and missing methods. The NativeAOT smoke host
checks automatic traceparent propagation, sampled client-to-server Activity
parentage, the remote-parent marker, and response echo on linux-x64. The
complete concurrency, failure, cancellation, and metadata matrix remains
incomplete.

## Diagrams

```text
participant A                       participant B
ambient Activity
  -> client Activity --traceparent--> server Activity
                                       -> nested client Activity
      server Activity <--traceparent--   (reverse request)
```

An unobserved intermediate participant can carry context through the scoped
context carrier without creating an intermediate span.
