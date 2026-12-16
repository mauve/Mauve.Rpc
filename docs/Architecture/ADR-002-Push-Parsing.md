# ADR-002: Incremental push parsing

## Status

Accepted.

## Context

Messages can arrive in arbitrary transport chunks. The caller knows the frame
length, while the message header contains payload lengths. Whole-payload
buffering would add copies and may be expensive for large payloads.

## Decision

[FEAT-0003-001 through FEAT-0003-004](../Requirements/FEAT-0003-Push-Parsing.md#requirements)
define synchronous, single-use frame, message, and header push parsers.
Each parser reports a consumed-byte count and status. Declaring end of input
turns incomplete input into an error code. Callback exceptions propagate.

The header parser buffers a size-limited header and emits owned metadata.
Message and frame parsers deliver borrowed payload and frame chunks only
during callbacks. Receivers copy retained chunks. Events are tentative until
the whole message completes and its enclosing frame boundary is verified.
Contiguous readers adapt the parsers and translate
invalid input to exceptions.

## Consequences

The caller can preserve transport boundaries and avoid payload copies, while
retaining control over chunk ownership and backpressure between calls.
Header buffering costs one bounded copy; no performance measurement or
throughput claim is made. Synchronous receivers must return before more input
is consumed, and must discard earlier events if parsing fails.
