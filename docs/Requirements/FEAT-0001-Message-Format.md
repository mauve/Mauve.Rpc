# FEAT-0001: Message format

## Status

**ACTIVE**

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
The unreleased version 1 layout was subsequently changed to add identifiers
and payload framing. Earlier version 1 frames require re-encoding; the reader
does not reliably detect them. The fixed binary trace field was then replaced
by an ASCII traceparent string; FEAT-0001-014 and FEAT-0001-015 are retired
and replaced by FEAT-0001-021 and FEAT-0001-022. Earlier frames and callers
using the binary trace API require migration.

## Requirements

### FEAT-0001-012 - Frame and header boundaries

A frame MUST contain the header followed by its payload frames in descriptor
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
MAY be zero. For each payload, the header MUST contain a name string and a
content-type string, in that order. Payload names MUST
be nonempty and unique using case-sensitive ordinal comparison. Content types
MAY be empty except for the first payload.

When the count is nonzero, the first payload MUST be named `arguments` and
its content type MUST be `cbor`. Its size MAY be zero to indicate omitted
arguments; its descriptor remains present when later payloads exist. The
reader MUST reject a first descriptor that violates these rules. Each payload
frame MUST begin with a version byte. Version `0x01` MUST contain a uint32
content length followed by exactly that many content bytes. Version `0x02`
MUST contain zero or more nonempty chunks, each preceded by a uint16 byte
length, followed by a zero uint16 terminator. A reader MUST reject other
payload frame versions and truncated frames. The parser MUST leave all content
uninterpreted; decoding and validating CBOR arguments belongs to a separate
component.

**Security:** Unique names and exact lengths prevent ambiguous selection and
out-of-bounds reads. Content types do not authenticate payload contents.

**Acceptance:** Tests cover both framing versions, empty and multiple payloads,
invalid arguments metadata, duplicate names, empty content types, truncated
frames, unsupported versions, and opaque contents.

### FEAT-0001-018 - Resource limits and invalid input

The reader MUST enforce configured limits for total frame size, total header
size, payload count, and each payload content size. The frame limit MUST count
all wire bytes, including payload framing. The payload limit MUST count
content bytes across all chunks of a payload. It MUST reject input exceeding a
limit and MUST NOT return a partial message on invalid input.

**Security:** Limits bound resource use for untrusted frames.

**Acceptance:** Tests cover each limit and oversized declared payload sizes.

### FEAT-0001-019 - Writer envelope

A writer MUST serialize a frame that satisfies FEAT-0001-012,
FEAT-0001-013, FEAT-0001-016 through FEAT-0001-018, FEAT-0001-021,
and FEAT-0001-022. A writer MUST accept payload content incrementally. A caller
MUST select size-prefixed or chunked framing for each payload. The writer
MUST require each payload to end before the next payload begins. A
size-prefixed payload MUST contain its declared number of bytes. A chunked
payload MUST end with a zero length. The writer MUST reject completion until
every declared payload has ended.

**Security:** Metadata validation, exact boundaries and limits prevent
ambiguous or unbounded output. Failed writes may leave a partial frame.

**Acceptance:** Tests cover wire bytes, both modes, incremental content,
invalid input, limits, incomplete output and reader round trips.

### FEAT-0001-020 - Message identifiers

The message ID and sequence ID MUST be preserved as uint32 values. Callers
use the message ID to match responses to requests. The format layer MUST NOT
enforce sequence values. The current conversation convention uses sequence
zero for a request and one for a response.

**Security:** Correlation decisions belong to callers, not the format parser.

**Acceptance:** Tests cover little-endian IDs, boundary values and arbitrary
sequence values through readers and writer round trips.

### FEAT-0001-021 - Message header fields

After the size, the header MUST contain a three-byte ASCII message type
`req` or `res`, a uint32 message ID, a uint32 sequence ID, a uint16 status
code, and the traceparent, target, and authorization strings, in that order.
The target MUST NOT be empty. Authorization MAY be empty. A reader MUST reject
an unsupported message type or empty target.

**Security:** Authorization and trace context are untrusted and may be
sensitive. The parser MUST NOT include their contents in error messages.

**Acceptance:** Tests cover both message types, status boundaries, traceparent,
empty authorization, empty target, and invalid message types.

### FEAT-0001-022 - Traceparent representation

The traceparent MUST be a uint16 byte length followed by that many ASCII bytes.
An empty string MUST represent absent trace context. The reader and writer
MUST preserve the value without validating W3C trace context semantics. The
reader MUST reject a truncated or non-ASCII value. The writer MUST reject a
non-ASCII value or one longer than 65535 bytes before writing the header.

**Security:** Header limits bound untrusted traceparent values. The parser
MUST NOT include their contents in error messages.

**Acceptance:** Tests cover empty, W3C version `00`, extended, semantically
invalid, maximum-length, oversized, truncated, and non-ASCII values.

## Design

### Scope and dependencies

The contiguous message reader requires a complete frame. It owns the decoded
traceparent string and borrows payload memory from the frame; callers must keep
the frame alive and unchanged. Payload content is a `ReadOnlySequence<byte>` because
chunked frames interleave lengths and content. Multi-chunk payloads allocate
sequence metadata proportional to the number of wire chunks, bounded by the
frame limit; payload bytes are not copied. Incremental parsing and its
ownership rules are specified by [FEAT-0003](FEAT-0003-Push-Parsing.md).
Strings and collection metadata are allocated.
No throughput or allocation claim is made. The envelope does not depend on a
CBOR library. Generated-input verification follows
[ADR-001](../Architecture/ADR-001-Parser-Fuzzing.md).

### Configuration and diagnostics

The reader and writer require nonnegative limits. The reader raises
`FormatException` for invalid frames and limit violations without returning a
partial message. The writer rejects invalid metadata and limit violations and
propagates stream errors. The format does not define fixed deployment limits
or diagnostic codes. The writer validates metadata before writing its bounded
header and streams payloads asynchronously. The caller owns the stream and
must discard incomplete or failed output.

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
[writer tests](../../tests/Mauve.Rpc.Protocol.Tests/MessageWriterTests.cs),
[fuzz tests](../../tests/Mauve.Rpc.Protocol.Tests/MessageReaderFuzzTests.cs),
and the [validation ledger](../validation-gaps.md). Source declarations do
not establish that a test ran.

## Diagrams

Fields appear in wire order. Multibyte integers are little-endian. Each
string consists of a uint16 byte length followed by that many ASCII bytes.
Variable-length and repeated fields are shown schematically, not to scale.

```mermaid
---
config:
  packet:
    showBits: false
---
packet-beta
0-7: "version (8)"
8-31: "total header size (24)"
32-55: "type: req or res (24)"
56-87: "message ID (32)"
88-119: "sequence ID (32)"
120-135: "status code (16)"
136-151: "traceparent length (16)"
152-183: "traceparent bytes (variable)"
184-199: "target length (16)"
200-231: "target bytes (variable)"
232-263: "authorization string (variable)"
264-271: "custom-header count (8)"
272-303: "key + value strings (repeated)"
304-311: "payload count (8)"
312-343: "name + content type strings (repeated)"
344-375: "payload frames (in descriptor order)"
```
