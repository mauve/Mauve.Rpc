# FEAT-0003: Push parsing

## Status

**ACTIVE**

## Capability

Callers can incrementally parse a caller-delimited frame, a message, or a
message header, or use contiguous-memory readers built on those parsers.

## Context

Transport framing remains outside the
[message format](FEAT-0001-Message-Format.md). The caller supplies the frame
length. [ADR-002](../Architecture/ADR-002-Push-Parsing.md) records memory,
ownership, and error-handling decisions.

## Requirements

### FEAT-0003-001 - Incremental input

Each public push parser MUST accept arbitrarily split input chunks. It MUST
report how many bytes it consumed from each chunk and whether it needs more
data, completed, or failed. It MUST leave bytes following its item
unconsumed. A frame parser MUST use the caller-supplied frame length and MUST
NOT interpret frame contents. A message parser MUST parse one message;
callers MUST enforce its enclosing frame boundary.

**Security:** Exact consumption preserves frame and message boundaries.

**Acceptance:** Tests cover every split point, empty chunks, byte-at-a-time
input, and chunks containing bytes after an item.

### FEAT-0003-002 - Parsing errors and end of input

Push parsers MUST report invalid configuration, malformed input, limit
violations, and declared premature end of input using error codes rather than
throwing for those conditions. Completion and error states MUST be terminal.
Exceptions thrown by application receiver callbacks MUST propagate.

**Security:** Explicit errors avoid interpreting invalid input as success.
Error codes MUST NOT include sensitive input.

**Acceptance:** Tests cover malformed and truncated inputs, configured
limits, sticky terminal states, and callback exceptions.

### FEAT-0003-003 - Receiver delivery and ownership

The header parser MUST emit one validated owned header. The message parser
MUST emit its header, then each payload start, zero or more nonempty payload
chunks, and payload end, in wire order. The frame parser MUST emit frame
chunks in wire order. A payload or frame chunk MUST borrow input memory and
MUST be valid for the duration of its callback. Receivers MUST copy data
they retain after the callback. A message receiver MUST treat events as
tentative until parsing completes and the enclosing frame boundary is verified.

**Security:** Bounded header buffering and borrowed payload chunks prevent
unbounded payload copies. Tentative events do not prove the full frame valid.

**Acceptance:** Tests cover delivery order, empty payloads, chunk lifetimes,
and incomplete messages after earlier callbacks.

### FEAT-0003-004 - Contiguous readers

Public frame, header, and message readers MUST use their corresponding push
parsers. Readers MUST reject invalid or incomplete inputs. The message reader
MUST reject bytes after the complete message in its frame and MUST preserve
its borrowed payload-memory contract.

**Security:** Readers MUST NOT return partial messages for malformed input.

**Acceptance:** Reader regression tests cover complete input, truncation,
trailing bytes, limits, and borrowed payloads.

## Design

### Scope and dependencies

Push parsers are synchronous, single-use, and not thread-safe or reentrant.
Header parsing buffers up to the
configured header limit and materializes an owned header; frame and payload
chunks are not copied. The frame parser separates caller-supplied frame
boundaries only; it does not validate message bytes. The message parser
composes the header parser but leaves frame-boundary enforcement to its caller.
The contiguous message reader enforces that boundary.

### Configuration and diagnostics

The parser returns a status, a consumed-byte count, and a bounded error code.
Calling `Finish` declares end of input. After completion or error, subsequent
calls return the same terminal status and consume no bytes. Readers translate
parse errors to `FormatException`; they may also throw argument exceptions
for invalid reader configuration.

## Metrics Impact

**Instruments:** none - parsing defines no runtime metrics.

**Emission points:** none.

**Tags:** none.

**Privacy:** Headers and payloads may contain secrets; error codes do not
include their contents.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See [push parser tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs),
[fuzz tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Protocol.Tests/PushParserFuzzTests.cs),
and the [validation ledger](../validation-gaps.md). Source links do not
establish that a test ran.

## Diagrams

```mermaid
flowchart LR
    S["Transport bytes"] --> F["FrameParser: caller length"]
    F --> M["MessageParser"]
    M --> H["HeaderParser"]
    H --> R["Receiver: owned header"]
    M --> P["Receiver: borrowed payload chunks"]
```
