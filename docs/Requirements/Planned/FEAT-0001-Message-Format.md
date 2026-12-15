# FEAT-0001: Message format

## Status

**PLANNED**

The message format and its verification are not implemented. This document
proposes version 1 of the wire format.

## Capability

Mauve.Rpc messages carry a structured header and zero or more named binary
payloads. A message is serialized to bytes inside a frame supplied by a
transport or a separate framing protocol.

## Context

The message format defines the bytes inside a frame. It does not define the
framing used on a byte stream, message-type assignments, conversation flows,
status-code meanings, or runtime APIs. Those concerns belong to separate
features.

CBOR means the format defined by [RFC 8949](https://www.rfc-editor.org/rfc/rfc8949).
The word "uint" below means the message format's length and count encoding,
not a CBOR integer. Sizes and lengths count bytes.

## Requirements

### FEAT-0001-001 - Message envelope

A writer MUST serialize each message as the following fields in order:

1. A one-byte header version, `0x01`.
2. A uint header size and a CBOR message header of that size.
3. A uint payload count.
4. For each payload, a uint payload-header size, a CBOR payload header of
   that size, and a blob.

A blob MUST consist of a uint byte length followed by exactly that many
payload bytes. A message MAY have zero payloads. A payload MAY be empty.
A reader MUST reject an unsupported header version. A reader MUST reject
a truncated message. A reader MUST reject bytes after the complete message
in its frame.

**Security:** Exact boundaries prevent truncated or trailing data from being
silently treated as part of another message.

**Acceptance:** Planned tests cover empty and multiple payloads, empty blobs,
unsupported versions, truncation at each field, and trailing frame bytes.

### FEAT-0001-002 - Length and count integers

A uint MUST occupy 2, 4, or 8 bytes. The two most significant bits of its
first byte MUST identify its total width: `00` for 2 bytes, `01` for 4 bytes,
and `11` for 8 bytes. The prefix `10` is reserved. A version 1 reader MUST
reject a uint with the reserved prefix.

The remaining six bits of the first byte MUST hold the least-significant six
value bits. Each subsequent byte MUST hold the next eight more-significant
bits, in little-endian order. The value ranges are `0..16383`,
`0..1073741823`, and `0..4611686018427387903`, respectively. A writer MUST
use the shortest width that represents the value. A reader MUST accept a
valid value encoded at a longer width.

For example, `00 01` encodes 64 in the 2-byte form.

**Security:** Readers must check widths and values before using them as
lengths or counts, rather than allowing overflow or out-of-bounds access.

**Acceptance:** Planned tests cover width boundaries, the largest value,
overlong encodings, the reserved prefix, truncated encodings, and the
little-endian example.

### FEAT-0001-003 - CBOR header boundaries and encoding

Each message header and payload header MUST be a CBOR map with text keys.
Each declared header size MUST contain exactly one complete map. A reader
MUST reject an incomplete map, an invalid CBOR item, or trailing bytes within
the declared header size.

A writer MUST use the core deterministic encoding requirements in RFC 8949,
section 4.2.1, for each header map and its contents. A reader MUST accept
valid non-deterministic CBOR that otherwise satisfies this specification.
A writer MUST NOT emit duplicate keys in a header map.

A reader MUST match defined message-header and payload-header field names
case-sensitively. A reader MUST reject a header map containing identical
text keys, including unrecognized keys. A reader MUST ignore unrecognized
fields otherwise. A writer MUST omit an optional field when it has no value.
A reader MUST reject CBOR null for a known optional field.

**Security:** Header boundaries and schema checks prevent ambiguous parsing.
Unknown fields remain untrusted input even when ignored.

**Acceptance:** Planned tests cover deterministic output, valid
non-deterministic input, unknown fields, rejection of identical text keys
in message and payload headers, null optional fields, non-text keys,
malformed CBOR, and bytes outside the enclosed map.

### FEAT-0001-004 - Message header

The message header MUST contain `message_type` and `target`.
`message_type` MUST be a CBOR unsigned integer in the range `0..16777215`.
The 24-bit value constraint does not require a three-byte CBOR encoding.
`target` MUST be a nonempty CBOR text string.

The optional `status_code` field MUST be a CBOR unsigned integer in the
range `0..255`. The optional `headers` field MUST be a CBOR map as defined
in FEAT-0001-006. When `headers` is absent, a reader MUST treat it as an
empty map. The optional `traceparent` field is defined in FEAT-0001-005.
A reader MUST reject a missing required field or a field with an invalid
type or value.

**Security:** Required fields and bounded numeric values prevent malformed
headers from being interpreted as valid messages.

**Acceptance:** Planned tests cover required fields, type and range
boundaries, empty targets, optional fields, and omitted `headers`.

### FEAT-0001-005 - Trace context bytes

When present, `traceparent` MUST be a CBOR byte string containing exactly
26 bytes. Its layout MUST be one version byte, 16 trace-ID bytes, eight
span-ID bytes, and one trace-flags byte, in that order. A reader MUST reject
any other length. A reader MUST NOT reject the field based on W3C trace
context semantic rules in this version.

**Security:** Length validation prevents interpreting truncated or
oversized trace context as the defined layout. The field is untrusted data.

**Acceptance:** Planned tests cover the byte layout, lengths around 26, and
acceptance of 26-byte values regardless of W3C semantic validity.

### FEAT-0001-006 - Custom headers

Each key in `headers` MUST be a nonempty ASCII HTTP field-name token as
defined by `field-name` and `token` in
[RFC 9110, sections 5.1 and 5.6.2](https://www.rfc-editor.org/rfc/rfc9110).
Custom header names MUST be compared using ASCII case-insensitive comparison.
A writer MUST NOT emit names that compare equal. A reader MUST reject
identical text keys in the `headers` map. When differently spelled custom
header names compare equal, a reader MUST use the last value in map order.

Each custom header value MUST be one of:

- A CBOR boolean or text string.
- A CBOR native unsigned or negative integer. This permits unsigned values
  through `18446744073709551615` and negative values down to
  `-18446744073709551616`.
- A CBOR floating-point value, including NaN and positive or negative
  infinity.
- A CBOR tag 0 containing an RFC 3339 date-time string with an offset.
  The representation MUST preserve the offset.

A reader MUST reject other custom header value types, including CBOR bignum
tags 2 and 3. A reader MUST reject invalid custom header names.

**Security:** Restricted names and explicit value types limit ambiguous
interpretation. Native CBOR integer values can exceed signed 64-bit ranges;
implementations must not silently truncate them.

**Acceptance:** Planned tests cover ASCII token syntax, rejection of
identical text keys, case-insensitive collisions between differently spelled
names, each supported type, integer limits, non-finite floats, offset
date-times, unsupported values, and bignum rejection.

### FEAT-0001-007 - Payload headers and content

Each payload header MUST contain a nonempty CBOR text string named `name`.
Payload names MUST be unique within a message using case-sensitive ordinal
comparison. A reader MUST reject a message with duplicate payload names.

The optional `content_type` field MUST be a nonempty CBOR text string. It
has no further syntax restriction in this format. When it is absent, a reader
MUST treat the content type as `application/octet-stream`. Payload bytes
MAY contain arbitrary data and are not restricted to CBOR or JSON.

**Security:** Unique names prevent ambiguous payload selection. A content
type is untrusted metadata and does not establish that payload bytes are
safe or valid for that type.

**Acceptance:** Planned tests cover empty and missing names, case-sensitive
name comparison, duplicate names, absent and invalid content types, and
arbitrary binary and empty payloads.

### FEAT-0001-008 - Resource limits and invalid input

Implementations MUST enforce their configured limits for message size,
header sizes, payload count, and payload sizes. A reader MUST reject a
message that exceeds an applicable configured limit. This format does not
set fixed protocol-wide limits for those resources. A reader MUST reject
invalid input rather than return a successful partial message.

**Security:** Limits bound resource use for untrusted frames. Rejection
prevents malformed data from producing success-shaped partial results.

**Acceptance:** Planned tests cover configured limits and values just above
them, oversized declared lengths, invalid input, and absence of partial
success after rejection.

## Design

### Scope and dependencies

The format depends on CBOR and an enclosing frame. Structured payload
serialization and framing are separate from this message format. Message
types, conversations, and status-code semantics are also out of scope.

The length prefix on each blob permits multiple arbitrary payloads to be
separated without interpreting their contents. Deterministic output supports
consistent encodings while allowing compatible readers to accept valid
non-deterministic CBOR.

### Configuration and diagnostics

Implementations own their resource-limit configuration and failure
reporting. This specification does not define fixed limit values or
diagnostic codes.

## Implementation Plan

1. Implement version 1 serialization and parsing, including configured
   resource limits and explicit failures.
2. Add requirement-linked behavioral tests and update traceability,
   validation gaps, and feature status when requirements are implemented.

## Metrics Impact

**Instruments:** none - this wire-format specification does not define
runtime metrics.

**Emission points:** none.

**Tags:** none.

**Privacy:** Headers and payloads may contain sensitive data; implementations
must not expose them through metrics.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

The acceptance cases above are planned behavioral tests, not observed test
evidence. Future implementation must supply requirement-linked tests and
update the validation ledger before promotion.

## Diagrams

```text
frame
  header_version: 1 byte
  header_size: uint
  message_header: header_size bytes of CBOR
  payload_count: uint
  repeated payload_count times:
    payload_header_size: uint
    payload_header: payload_header_size bytes of CBOR
    payload_length: uint
    payload: payload_length bytes
```

For example, a message with `target` equal to `x`, `message_type` equal to
1, and no payloads has this deterministic encoding:

```text
01                         header version
18 00                      header size: 24 bytes
a2                         CBOR map with two entries
66 74 61 72 67 65 74       text key "target"
61 78                      text value "x"
6c 6d 65 73 73 61 67 65
   5f 74 79 70 65          text key "message_type"
01                         CBOR unsigned integer 1
00 00                      payload count: 0
```
