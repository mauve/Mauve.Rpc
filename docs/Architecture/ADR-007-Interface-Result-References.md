# ADR-007: Session-local interface result references

## Status

Accepted. It extends [ADR-005](ADR-005-Generated-Interface-Bindings.md) for
interface-valued results (FEAT-0008-006 through FEAT-0008-009).

## Context

[FEAT-0008](../Requirements/FEAT-0008-Generated-Interface-Bindings.md)
provides generated proxies and dispatchers for interfaces discovered by ID,
version, and schema. [ADR-005](ADR-005-Generated-Interface-Bindings.md)
uses one globally bound target per interface identity and version in a
session. That target cannot distinguish two instances returned by separate
calls. [FEAT-0008-006 through FEAT-0008-009](../Requirements/FEAT-0008-Generated-Interface-Bindings.md)
need instance-specific results on either side of a bidirectional session.

## Decision

Return a typed CBOR reference containing the declared interface identity,
schema fingerprint, and an instance-specific target. The exporter registers
the implementation under that target before transmitting the reference. The
importer checks all fields against generated metadata before creating a
proxy. It does not negotiate a global binding for the result interface.
Generated dispatch still invokes the declared interface, and subsequent
proxy calls inherit the originating binding options.

Keep export routes local to the session and alive until it ends. Bound the
number of exports created by each peer on each session with a configurable
finite limit. Do not promise object identity across returns. Do not add a
per-reference release protocol in this feature. When a send outcome is
uncertain, retain the export because the peer may have received it.

The target is a routing identifier, not authentication or authorization.
Applications decide whether to return an implementation and must authorize
its method calls. Application instances remain application-owned.

## Consequences

This extends ADR-005's target design for returned instances; it does not
replace its global discovery target, raw protocol neutrality, or generated
serialization boundary. A returned instance does not require an additional
round trip or a globally registered binding. Reference descriptors add
bounded serialization and validation work. The exact allocation and
throughput cost requires measurement before making a performance claim.

Session-lifetime retention avoids use-after-release and release ordering
races, but repeated returns can consume the export limit until disconnect.
The exporter must retain an export after an ambiguous send even if the caller
never observes it. Applications needing earlier reclamation need a separate
future design. Tests must cover concurrency, failed and ambiguous sends,
cleanup, authorization boundaries, existing peers, and execution under
NativeAOT; the validation ledger records which of these checks exist.
