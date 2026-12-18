# ADR-006: RPC session middleware boundary

## Status

Proposed. No middleware implementation or change to accepted decisions is
implied by this document.

## Context

[FEAT-0009](../Requirements/Planned/FEAT-0009-Rpc-Middleware.md) proposes
application-supplied middleware for wire tracing, flow tracing, exception
mapping, and similar session concerns. Sessions are bidirectional: either peer
can send requests, including reverse requests during handling or server
initialization. Existing flow correlation and bounded work are described in
[ADR-003](ADR-003-Rpc-Runtime-And-Transports.md). Existing Activity behavior
is described in [ADR-004](ADR-004-Distributed-Tracing.md).

[ADR-005](ADR-005-Generated-Interface-Bindings.md) chose an internal generated
dispatch seam and explicitly chose not to add a public middleware framework.
If this proposal is accepted, that specific decision requires an explicit,
limited revision or supersession. Generated dispatch and raw fallback must
continue to coexist; the proposal does not supersede the rest of ADR-005.

## Proposed decision

Configure an immutable pipeline before a session can process traffic.
Server-created sessions receive their configuration before initialization so
initialization requests use the same observation boundary. Existing session
entry points remain compatible and an empty configuration preserves behavior.

Wrap generated dispatch and raw fallback with an ordered inbound request
pipeline. A stage can invoke the next stage once or send a validated final
response itself. An application stage can report and map a later handler
exception before the final response starts. It cannot turn session cancellation
or a transport failure into a successful response.

Provide separate flow and frame observation rather than requiring tracing
middleware to wrap transport implementations. Flow events describe correlated
RPC lifecycle events in both request directions. Frame events describe complete
buffers at the session's transport boundary, not transport-specific framing.
Outbound attempt and outcome events do not claim remote receipt. Concurrent
outbound attempt order is not necessarily transport send order.

Dispatch observer work outside the receive loop. Bound retained event count
and bytes, including any frame snapshots. A full queue or throwing observer
faults the session and is exposed through existing session failure surfaces.
Applications must make observer code cancellation-aware and protect any data
they retain. The runtime neither installs telemetry exporters nor logs frames.

The proposed mapper must report caught handler exceptions. The interaction
with FEAT-0005-002's safe-500 requirement must be resolved at promotion; a
planned exception mapping rule does not alter that active requirement.

## Consequences

One session-level boundary covers client, server-created, raw, generated, and
reverse calls without changing the protocol or making a serializer mandatory.
It must coexist with existing Activity instrumentation rather than replacing it.
Configuration before session startup requires a compatible server-side path
that also applies during initialization.

Frame observation exposes potentially sensitive bytes to explicitly
configured trusted application code. A read-only, lifetime-safe asynchronous
observation boundary may need copies; finite byte and event bounds limit
retention. Faulting on observer overflow makes trace loss visible but can end
an otherwise usable connection. A failure reported after a send may occur after
the peer received the frame, so automatic retries would be unsafe.

Observer isolation cannot force arbitrary application callbacks to honor
cancellation. Shutdown awaits started callbacks; applications must write them
accordingly. No numeric performance claim is made. Focused concurrency,
failure, compatibility, privacy, and NativeAOT execution tests are needed
before the planned requirements become active.
