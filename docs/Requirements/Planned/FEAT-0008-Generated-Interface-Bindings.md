# FEAT-0008: Interface-valued RPC results

## Status

**PLANNED**

## Capability

A typed RPC method can return an interface implemented by the receiving peer.
The caller receives a generated proxy for that particular implementation and
can invoke it over the same session. This applies to ordinary calls and the
final result of long-running calls.

## Context

[FEAT-0008](../FEAT-0008-Generated-Interface-Bindings.md) owns generated
bindings, typed calls, and their existing data codecs.
[FEAT-0005](../FEAT-0005-Rpc-Runtime.md) owns the bidirectional session and
flow lifecycle. [ADR-005](../../Architecture/ADR-005-Generated-Interface-Bindings.md)
records the existing bindings design.
[ADR-007](../../Architecture/ADR-007-Interface-Result-References.md) proposes
the additional reference and lifetime boundary.

An *exporter* is the peer returning an implementation. An *importer* is the
peer receiving its reference. Either session peer can have either role. An
*export* is a session-local route to one implementation through one declared
RPC interface. A *reference* is the typed result that identifies an export.

## Requirements

### FEAT-0008-006 - Interface result contracts

The generator MUST support a direct `Task<T>` or `ValueTask<T>` result when
`T` is an interface with `RpcInterface` and generated binding metadata. It
MUST also support such a `T` as the final result of
`Task<RpcCall<T, TProgress>>`. The existing rules for progress types MUST
remain in effect. The declared result interface MUST determine the methods
exposed by the reference.

A nullable interface result MUST encode a null implementation as CBOR null
and return null to the importer. A non-nullable interface result MUST reject
a null implementation without sending a successful result. The importer
MUST reject CBOR null for a non-nullable interface result. The generator MUST
reject an interface result without a valid generated RPC contract.

The generated structural fingerprint MUST distinguish an interface result
from data results and include its declared interface ID, version, and
nullability. The exporter and importer MUST independently use the declared
result interface's generated schema fingerprint when producing and validating
the reference. The fingerprints of contracts that do not use interface
results MUST remain unchanged.

**Security:** A peer-supplied interface identity MUST NOT select arbitrary
local types or cause runtime assembly scanning. Unsupported result types
MUST NOT fall back to reflection serialization.

**Acceptance:** Planned generator and behavioral tests cover `Task`,
`ValueTask`, and long-running results, nullable and non-nullable values,
missing or invalid contract metadata, fingerprint changes, and unchanged
fingerprints for existing contracts.

### FEAT-0008-007 - Export and proxy routing

For a non-null interface result, the exporter MUST create an export for the
returned implementation before sending a successful final response. Each
export MUST have a base target unique among live exports on that session.
During an exporter process lifetime, an export target MUST NOT identify an
export on any other session, including a later session.
The exporter MUST route calls on that target to the associated implementation
using the declared interface's generated dispatcher. It MUST NOT replace a
separately bound interface or route calls to another export.

The importer MUST create the generated proxy only after validating the
complete successful result. Its method calls MUST use the reference's base
target and the originating proxy's snapshot of `RpcBindingOptions`, including
authorization, traceparent, and headers. A returned proxy MUST use the same
session as the originating call. Either peer MUST be able to export and
import interfaces, including during reverse calls.

Each successful return MAY create a distinct export even when the same
implementation was returned before. The API MUST NOT promise reference
identity or equality across returns. Calls through a returned proxy MUST
retain the existing typed dispatch, error, correlation, cancellation, and
raw-handler coexistence rules.

**Security:** A target identifies a route, not a peer identity or an
authorization grant. Applications remain responsible for authorization on
each call and for deciding which implementations to return. Inherited
authorization and headers MUST NOT be included in the reference payload or
automatically logged.

**Acceptance:** Planned tests return different implementations of the same
interface and verify isolated dispatch, multiple exports, reverse calls,
nested calls, concurrent calls, option propagation, and coexistence with
ordinary bindings and raw requests. Tests verify that returning the same
implementation twice does not require proxy identity equality.

### FEAT-0008-008 - Reference validation and compatibility

A non-null reference MUST be one CBOR map with exactly four text keys: `id`,
`version`, `schema`, and `target`. The `id` MUST be a text string equal to
the declared result interface's ID. The `version` MUST be an integer equal
to its positive version. The `schema` MUST be a byte string equal to its
32-byte structural fingerprint. The `target` MUST be a text string containing
an export base target in the `/objects/` namespace with one nonempty ASCII
token segment, using only letters, digits, `-`, or `_`. The whole target MUST
be at most 256 characters. Proxy calls MUST append the generated method name
to that base target using a single `/` separator.

The importer MUST reject missing, duplicate, or unknown fields, wrong CBOR
types, invalid targets, mismatched identities, versions or fingerprints,
and trailing data. It MUST fail the typed call explicitly without creating a
proxy. Existing payload and decoding limits MUST apply. The exporter MUST NOT
use a target in the `/builtin/` or `/interfaces/` namespaces for an export.

An interface-result call MUST NOT require the importer to query a global
binding for the returned interface. Ordinary negotiation and existing
data-valued calls MUST remain unchanged. A peer that cannot negotiate or
dispatch the new contract MUST fail through existing typed-call error paths;
it MUST NOT yield a success-shaped placeholder.

**Security:** The importer MUST treat every reference field as untrusted.
Validation MUST NOT make a target an authorization credential. A malformed
or incompatible reference MUST NOT cause a request to its target.

**Acceptance:** Planned tests exercise malformed and oversized references,
every descriptor mismatch, invalid or reserved targets, duplicate and
unknown fields, and trailing data. Compatibility tests cover existing
contracts and an older or unsupported peer. Tests verify that no global
binding for the result interface is required.

### FEAT-0008-009 - Export lifetime and resource limits

An export MUST remain callable until its session ends. Session shutdown or
disconnect MUST remove that session's exports and release the runtime's
references to their implementations. Calls on an imported proxy after its
session ends MUST fail through the existing session failure path. The
runtime MUST NOT dispose an application-owned implementation merely because
its export or session ends.

Each session MUST have a configurable positive limit on its locally created
exports. The default MUST be finite and documented. The limit MUST apply
independently to exports created by each peer. Invalid configured limits MUST
fail explicitly. Reserving an export MUST be
atomic with respect to the limit and concurrent registrations. Exhaustion
MUST fail the producing call explicitly without a successful reference.

An export whose reference cannot have been sent MUST be removed if result
encoding or response transmission fails. If the exporter cannot determine
whether the reference was sent, it MUST retain the export until the session
ends. Local cancellation or disposal of the originating call MUST NOT
invalidate a reference that may have been sent. The implementation MUST NOT
reuse a live export's target for a different implementation.

**Security:** A finite per-session limit bounds runtime-held implementation
references even when a peer repeatedly requests new exports. Export lookup
MUST be scoped to the current session. Applications remain responsible for
any resources held outside the binding runtime.

**Acceptance:** Planned tests cover limit configuration, concurrent
exhaustion, independent sessions and peers, encoding and send failures,
ambiguous sends, cancellation races, disconnect, shutdown, and calls through
old proxies. Tests verify that targets are not reused across sessions during
the exporter process lifetime and that cleanup does not dispose application
instances.

## Design

### Scope and dependencies

The reference is a typed result value, not a new message type or a global
interface binding. It uses the existing `arguments` CBOR payload and final
response rules. The importer validates it against compile-time metadata and
creates a generated proxy without an additional discovery round trip.

For example:

```csharp
[RpcInterface("example.tools", version: 1)]
public interface ITools
{
    Task<string> GetName();
}

[RpcInterface("example.moretools", version: 2)]
public interface IMoreTools
{
    Task<ITools> CreateTools();
}
```

The returned proxy calls the specific `ITools` instance returned by that
invocation. A long-running method exposes the same result through its call
handle's completion.

Interface arguments, interfaces nested in data, interface-valued progress,
explicit reference release, and cross-session reference transfer are outside
this proposal. Existing restrictions on recursive contracts remain in effect.
The export target is session-local and has no stability guarantee across
sessions. Raw requests can address an export, so application authorization
cannot depend on callers having used generated proxies.

### Configuration and diagnostics

The implementation MUST document the limit's public configuration, finite
default, and invalid-value behavior. Limit exhaustion and invalid references
MUST be observable through existing failure surfaces; this proposal does not
allocate diagnostic event codes. An uncertain send retains its export, which
can consume capacity until the session ends.

## Implementation Plan

1. Implement generated result handling and a bounded session-local export
   registry without changing existing data fingerprints or raw dispatch.
2. Add behavioral, generator, compatibility, and NativeAOT execution tests.
   Record active requirement traceability and validation methods as work is
   promoted.
3. Accept or revise ADR-007 and reconcile its limited extension of ADR-005
   when the corresponding behavior is implemented.

## Metrics Impact

**Instruments:** none - existing call failures expose errors; applications
own additional monitoring.

**Emission points:** none.

**Tags:** none.

**Privacy:** References do not contain binding authorization or headers.
Targets and interface identities can still reveal application structure.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

The acceptance cases are planned checks, not observed test evidence.
Promotion requires behavioral tests, source traceability, validation-ledger
entries, and the applicable [validation targets](../../validation-targets.md).
NativeAOT verification must execute generated interface-result calls in a
published native executable, including cross-assembly metadata and a reverse
call.

## Diagrams

```text
importer                                  exporter
IMoreTools proxy -- CreateTools --------> IMoreTools implementation
                 <-- reference --------- export: target -> ITools instance
ITools proxy     -- target/method -------> generated ITools dispatcher
                 <-- result ------------- same ITools instance
```

Either peer can be the importer or exporter. Both references and routes are
valid only within their session.
