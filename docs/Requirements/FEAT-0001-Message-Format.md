# FEAT-0001: Message format

## Status

**PARTIAL**

The version 1 reader is implemented. A writer remains
[planned](Planned/FEAT-0001-Remaining-Message-Format.md).

## Capability

Mauve.Rpc messages carry a binary header followed by zero or more named
payloads, inside a frame supplied by a transport or separate framing protocol.

## Context

This feature defines bytes inside a frame, not stream framing, status-code
meanings, or conversation flows. CBOR is the format in
[RFC 8949](https://www.rfc-editor.org/rfc/rfc8949).

This layout replaces the earlier, unreleased CBOR-header proposal. Its
requirements FEAT-0001-001 through FEAT-0001-011 are retired: they described
that incompatible envelope, its variable-width integers, typed CBOR headers,
and its planned writer and leap-second support. New requirement IDs below
describe the replacement. Existing frames using the earlier proposal require
re-encoding; the reader does not attempt automatic format detection.

## Requirements

### FEAT-0001-012 - Frame and header boundaries

A frame MUST contain the header followed by its payload blobs in descriptor
order. The header MUST start with version `0x01` and a uint24 total header
size. The size MUST include the version and the size field. The reader MUST
reject an unsupported version, a truncated frame, an incorrectly sized
header, and bytes after the complete message.

**Security:** Exact boundaries prevent data from being silently omitted or
treated as another message.

**Acceptance:** Tests cover empty and multiple payloads, truncation, invalid
sizes, unsupported versions, and trailing data.

### FEAT-0001-013 - Integers and text

All multibyte unsigned integers MUST use little-endian byte order. Every
length-prefixed string MUST consist of a uint16 byte length followed by that
many ASCII bytes. A reader MUST reject non-ASCII bytes in these strings.

**Security:** Fixed widths and strict ASCII checks prevent overflow and
replacement-character ambiguity.

**Acceptance:** Tests cover integer byte order, string length boundaries,
truncation, and non-ASCII rejection.

### FEAT-0001-014 - Fixed header fields

After the size, the header MUST contain a three-byte ASCII message type
`req` or `res`, a uint16 status code, and 26 traceparent bytes, in that order.
The header MUST then contain the target and authorization strings, in that
order. The target MUST NOT be empty. Authorization MAY be empty. A reader
MUST reject an unsupported message type or empty target.

**Security:** Authorization and trace context are untrusted and may be
sensitive. The parser MUST NOT include their contents in error messages.

**Acceptance:** Tests cover both message types, status boundaries, trace
bytes, empty authorization, empty target, and invalid message types.

### FEAT-0001-015 - Trace context

The traceparent bytes MUST consist of one version byte, 16 trace-ID bytes,
eight span-ID bytes, and one trace-flags byte. The reader MUST NOT reject
these bytes based on W3C trace context semantic rules.

**Security:** Fixed length prevents truncated trace context from being
accepted. The bytes are untrusted.

**Acceptance:** Tests cover preservation of all 26 bytes, including values
that are not semantically valid W3C trace contexts.

### FEAT-0001-016 - Custom headers

After authorization, the header MUST contain a byte custom-header count,
followed by that many key and value string pairs. A key MUST be a nonempty
ASCII HTTP field-name token as defined by
[RFC 9110 sections 5.1 and 5.6.2](https://www.rfc-editor.org/rfc/rfc9110).
A value MAY be empty. A reader MUST reject identical keys. A reader MUST
compare names case-insensitively and use the last value when differently
spelled keys compare equal.

**Security:** Restricted names and duplicate handling prevent ambiguous
header lookup. Values remain untrusted.

**Acceptance:** Tests cover key syntax, ASCII validation, duplicate keys,
case-insensitive lookup, and empty values.

### FEAT-0001-017 - Payload descriptors and blobs

After custom headers, the header MUST contain a byte payload count. The count
MAY be zero. For each payload, the header MUST contain a uint32 payload size,
a name string, and a content-type string, in that order. Payload names MUST
be nonempty and unique using case-sensitive ordinal comparison. Content types
MAY be empty except for the first payload.

When the count is nonzero, the first payload MUST be named `arguments` and
its content type MUST be `cbor`. Its size MAY be zero to indicate omitted
arguments; its descriptor remains present when later payloads exist. The
reader MUST reject a first descriptor that violates these rules. Blob sizes
MUST match their descriptors. The parser MUST leave all blobs uninterpreted;
decoding and validating CBOR arguments belongs to a separate component.

**Security:** Unique names and exact lengths prevent ambiguous selection and
out-of-bounds reads. Content types do not authenticate payload contents.

**Acceptance:** Tests cover zero payloads, empty arguments, multiple blobs,
invalid arguments metadata, duplicate names, empty content types, truncated
blobs, and opaque contents.

### FEAT-0001-018 - Resource limits and invalid input

The reader MUST enforce configured limits for total frame size, total header
size, payload count, and each payload size. It MUST reject input exceeding a
limit and MUST NOT return a partial message on invalid input.

**Security:** Limits bound resource use for untrusted frames.

**Acceptance:** Tests cover each limit and oversized declared payload sizes.

## Design

### Scope and dependencies

The contiguous message reader requires a complete frame. It borrows the
traceparent and payload memory from that frame; callers must keep the frame
alive and unchanged. Incremental parsing and its ownership rules are specified
by [FEAT-0003](FEAT-0003-Push-Parsing.md). Strings and collection metadata
are allocated. Payloads are not copied.
No throughput or allocation claim is made. The envelope does not depend on a
CBOR library. Generated-input verification follows
[ADR-001](../Architecture/ADR-001-Parser-Fuzzing.md).

### Configuration and diagnostics

The reader requires nonnegative limits. Invalid frames and limit violations
raise `FormatException` without returning a partial message. The format does
not define fixed deployment limits or diagnostic codes.

## Implementation Plan

1. Implement the planned writer.
2. Extend focused boundary tests and fuzzing as the format evolves.

## Metrics Impact

**Instruments:** none - the wire format does not define runtime metrics.

**Emission points:** none.

**Tags:** none.

**Privacy:** Authorization, headers and payloads may contain sensitive data.
They must not be exposed through metrics.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See [reader tests](../../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs),
[fuzz tests](../../tests/Mauve.Rpc.Protocol.Tests/MessageReaderFuzzTests.cs),
and the [validation ledger](../validation-gaps.md). Source declarations do
not establish that a test ran.

## Diagrams

Fixed prefix, shown in wire order. Bit positions identify bytes on the wire;
multibyte integers are little-endian.

```mermaid
packet-beta
0-7: "version (8)"
8-31: "total header size (24)"
32-55: "type: req or res (24)"
56-71: "status code (16)"
72-279: "traceparent (208)"
280-295: "target length (16)"
```

The remainder is variable-length. Each string below is its uint16 length
followed by that many ASCII bytes; each payload descriptor precedes all blobs.

```mermaid
flowchart LR
    P["Fixed prefix + target length"] --> T["target bytes"]
    T --> A["authorization string"]
    A --> C["custom-header count: byte"]
    C --> H["key + value strings, repeated"]
    H --> N["payload count: byte"]
    N --> D["size: uint32 + name + content type, repeated"]
    D --> B["payload blobs in descriptor order"]
```
