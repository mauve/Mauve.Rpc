# ADR-005: Generated interface bindings

## Status

Accepted.

## Context

[FEAT-0008](../Requirements/FEAT-0008-Generated-Interface-Bindings.md)
adds typed bindings to the symmetric runtime. Runtime proxy generation and
reflection-based serializers conflict with NativeAOT. The raw runtime must
remain independent of a concrete CBOR serializer.

The bindings proposal originally used FEAT-0007 and ADR-004. It was reassigned
before merge to preserve those upstream identities for distributed tracing,
which remains proposed.

## Decision

Put interface attributes, generated-code support and System.Formats.Cbor in the
optional `Mauve.Rpc.Bindings` runtime assembly. Keep a small internal routing seam
in `Mauve.Rpc`; do not replace application callbacks or add a public middleware
framework. Neither protocol nor transports depend on CBOR serialization.

Build the Roslyn incremental generator as compiler tooling under `tools/`,
targeting `netstandard2.0` for compiler-host compatibility. It is not a production
runtime dependency. Production projects under `src/` remain .NET 11 and
NativeAOT-compatible. Ship the generator as an analyzer in the bindings package.
Clear both `RuntimeIdentifier` and `RuntimeIdentifiers` on the compiler project
and its references: restore and publish use different forms of this property,
but compiler tooling must not acquire either runtime target.
Generated module initialization registers strongly typed descriptors in the
contract assembly; no assembly scanning or runtime reflection is required.

Use explicit bounded ASCII interface IDs and positive versions. Every query
negotiates through `/builtin/0/queryinterface` using a CBOR map containing `id`,
`version` and a 32-byte SHA-256 `schema`. Status 200 returns the same fields and
`target`; statuses 400, 404 and 409 distinguish invalid, absent and incompatible
contracts. This is discovery, not an authorization grant. Binding exposes methods
directly; callers need not query before issuing raw requests to their targets.

Use exact fingerprints rather than silently accepting additive changes. Include
the canonical wire structure, not CLR names, source order or assembly versions.
Different wire contracts require a different version. Generated method targets
append their case-sensitive names to `/interfaces/{id}/{version}`.

Encode method arguments as a CBOR array in declaration order, excluding the
trailing CancellationToken. Results and progress are single CBOR values.
No-result success is CBOR null. Explicit DTOs use required numeric-key members;
nullability does not make a field optional. Reject unsupported construction,
polymorphism and recursive DTO graphs at compilation. Reject malformed, missing,
duplicate, unknown and trailing input before invoking user code.

Layer typed long-running handles over existing request flows. A first await
returns a handle after sending, not remote acknowledgement. The handle exposes
Completion, single-consumer ordered Progress and explicit CancelAsync.
Receiver implementations return a deferred, single-use operation definition;
the generated dispatcher attaches progress and cancellation and awaits all work.
An accepted empty cancel requests cooperative cancellation and returns 201;
observed cancellation ends with 499. Cancel acceptance does not guarantee a
particular final outcome. Local tokens and disposal never implicitly send cancel.

Disposal ends local observation and discards subsequent progress but retains
underlying correlation until final response/disconnect. Keep initialization
gating: mutually waiting queries from two unfinished initialization callbacks
are not a supported startup handshake.

## Consequences

Concrete codecs and method calls eliminate runtime reflection, not the necessary
serialization work. Outbound CBOR and existing message framing each require
bounded buffers. Single-segment incoming arguments are read directly; chunked
arguments may require one bounded flattening copy for the CBOR API.

Depth is limited to 64 and each collection to 65,536 entries, also bounded by
the payload budget. Writer budget checks precede growth; reader count checks
precede generated collection allocation. A typed progress queue and the raw
notification queue are each bounded by NotificationQueueCapacity, so at most
twice that many queued notifications can be retained across the adapter,
plus an active callback/consumer. Overflow fails explicitly. Callers must
consume progress concurrently or dispose observation; completion never waits
for the application to empty its progress queue.

No numeric performance improvement is claimed. Native verification must execute
generated codecs, cross-assembly registration, reverse calls and cancellation.
Publishing alone does not establish that these paths work.
