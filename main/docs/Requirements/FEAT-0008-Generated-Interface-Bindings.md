# FEAT-0008: Generated interface bindings

## Status

**ACTIVE**

## Capability

Either connected peer can negotiate a C# interface and invoke it through a
generated proxy. Implementations use generated dispatch and CBOR codecs.
Long-running calls expose typed progress, explicit cancellation and a final result.
A typed method can also return an interface implemented by the receiving peer;
the caller receives a generated proxy for that implementation over the same session.

## Context

This feature builds on [FEAT-0005](FEAT-0005-Rpc-Runtime.md).
[ADR-005](../Architecture/ADR-005-Generated-Interface-Bindings.md) records
the optional serialization boundary and compatibility choices.
[ADR-007](../Architecture/ADR-007-Interface-Result-References.md) records the
session-local reference and lifetime boundary for interface-valued results.

An *exporter* is the peer returning an implementation. An *importer* is the
peer receiving its reference. Either session peer can have either role. An
*export* is a session-local route to one implementation through one declared
RPC interface. A *reference* is the typed result that identifies an export.
In binding lifetime rules, a session means one physical connection. A reconnecting
`RpcSession` object can outlive that connection, but its old proxies and exports
MUST NOT become valid again. Applications rebind local interfaces during
connection initialization and query fresh remote interfaces. See
[ADR-008](../Architecture/ADR-008-Session-Establishment-And-Reconnect.md).

## Requirements

### FEAT-0008-001 - Interface negotiation

Each `QueryInterfaceAsync<T>` invocation MUST request
`/builtin/0/queryinterface`. The request MUST identify an explicit interface ID,
positive version and 32-byte structural schema fingerprint. A successful response
MUST echo those values and supply a valid method base target. The caller MUST
validate the whole response before returning a proxy. Unknown interfaces MUST
return 404. Schema mismatches MUST return 409. Malformed queries MUST return 400.
Missing local generated metadata MUST fail before transmission.

**Security:** Negotiation is discovery, not authentication or authorization.
Malformed or incompatible successful responses MUST NOT create a proxy.
Errors MUST NOT expose credentials or implementation details.

**Acceptance:** Tests observe every negotiation target and fields, unsupported
and mismatched contracts, legacy peers, malformed responses and missing metadata.

### FEAT-0008-002 - Compile-time contracts

An interface MUST declare its explicit ID and version with `RpcInterface`.
The generator MUST produce concrete proxies and dispatchers without runtime
reflection or code generation. It MUST reject unsupported signatures and
ambiguous wire definitions at compilation. Fingerprints MUST be deterministic
and describe wire types, method targets, DTO member IDs and nullability.
Changes that do not affect the wire MUST NOT change the fingerprint.
The generator MUST reuse completed models for the same type and nullability.
It MUST reject recursive contracts. Generation MUST reject contracts exceeding
4,096 wire-type models, 128 nested types or 1,048,576 expanded fingerprint
characters with `RPCGEN001`, without emitting code.

**Security:** Generated registration MUST NOT scan assemblies or instantiate
arbitrary types received from a peer. Unsupported types MUST NOT fall back to
reflection serialization.

**Acceptance:** Generator tests compile supported contracts, reject unsupported
ones and compare fingerprints across irrelevant and wire-affecting changes.
Cross-assembly consumers exercise generated factory registration. Compilation
tests cover metadata-only positional records and interface methods whose names
overlap generated implementation members.
Shared-graph tests check bounded codec output, complexity rejection and unchanged
fingerprints for existing contracts.

### FEAT-0008-003 - Generated bounded CBOR codecs

Generated codecs MUST support declared primitive, nullable, enum, array, list
and explicit DTO types. DTO members MUST use unique positive numeric IDs.
Codecs MUST enforce nullability, integer ranges, required members, container
boundaries, byte budgets and full input consumption. Invalid arguments MUST
return 400 without invoking an implementation. Invalid results or progress MUST
fail the typed call explicitly. Serialization failure MUST precede transmission.

**Security:** Input depth and collection counts MUST be bounded before
allocation. Unknown and duplicate DTO members MUST be rejected.

**Acceptance:** Tests round-trip nested DTOs and exercise malformed, oversized,
missing, duplicate, null and out-of-range values. Native execution exercises
actual generated codecs rather than an unused serializer dependency.

### FEAT-0008-004 - Symmetric dispatch and coexistence

Either connected peer MUST be able to bind and query interfaces. Binding MUST
be atomic per session. Duplicate identity/version registrations MUST fail.
Typed dispatch MUST preserve the raw runtime's correlation, initialization,
limits and safe failure behavior. Existing raw handlers MUST remain the fallback
for unrelated traffic. Non-success typed calls MUST expose their status in
`RpcRemoteException`. Raw calls MUST retain raw response semantics.

**Security:** Applications own implementation instances and decide which peers
may access a binding. Dispatch MUST NOT execute inside the receive loop.

**Acceptance:** Tests exercise reverse and concurrent calls, raw coexistence,
implementation failures, duplicate binding, shutdown and disconnect.

### FEAT-0008-005 - Typed long-running calls

A long-running method MUST return `Task<RpcCall<TResult,TProgress>>`.
The outgoing handle MUST expose ordered bounded progress, final completion and
explicit wire cancellation. A cancellation response MUST NOT complete the call.
Local tokens and disposal MUST NOT implicitly send remote cancellation.
Disposal MUST stop local observation without releasing a live wire flow ID.
Accepted cooperative cancellation MUST signal a per-call receiver token.
Concurrent dispatch and cancellation MUST initialize that request's context only
once, without linking abandoned contexts to the session lifetime.
Observed remote cancellation MUST produce final status 499.
Queue overflow MUST fail explicitly without blocking unrelated flows.
Accepted progress MUST use the session lifetime for transmission.
Per-call cancellation MUST NOT interrupt an accepted frame or close the session.

**Security:** Cancellation MUST be scoped to the original inbound request, not
only its reusable flow ID. Progress MUST NOT buffer without a bound.

**Acceptance:** Tests exercise ordered progress, overflow, early/repeated
cancellation, final-response races, local wait cancellation, disposal and
disconnect. Early cancellation tests run before generated dispatch. Final-response
race tests keep cancellation active while a later request reuses the flow ID.
Native execution covers progress and explicit cancellation.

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

**Acceptance:** Generator and behavioral tests cover `Task`,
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

**Acceptance:** Tests return different implementations of the same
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

**Acceptance:** Tests exercise malformed and oversized references,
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

**Acceptance:** Tests cover limit configuration, concurrent
exhaustion, independent sessions and peers, encoding and send failures,
ambiguous sends, cancellation races, disconnect, shutdown, and calls through
old proxies. Tests verify that targets are not reused across sessions during
the exporter process lifetime and that cleanup does not dispose application
instances.

## Design

The optional bindings project owns concrete CBOR serialization. The raw runtime
and protocol remain serializer-neutral. Binding types and extensions use the
`Mauve.Rpc.Bindings` namespace. The raw session stays in `Mauve.Rpc`.
See ADR-005 for payload schemas and lifecycle tradeoffs.

The reference is a typed result value, not a new message type or a global
interface binding. It uses the existing `arguments` CBOR payload and final
response rules. The importer validates it against compile-time metadata and
creates a generated proxy without an additional discovery round trip.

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
explicit reference release, and cross-session reference transfer are not
supported. The export target is session-local and has no stability guarantee
across sessions. Raw requests can address an export, so application
authorization cannot depend on callers having used generated proxies.

`RpcOptions.MaxInterfaceExports` bounds the exports each session creates. The
default is 1024 and a non-positive value fails option validation. Exhaustion
fails the producing call with status 503 and no reference. Targets come from a
process-wide counter and are never reused. An export is removed when its
session completes; the runtime never disposes application instances. If the
exporter cannot prove the response was not written, it keeps the export until
the session ends.

## Metrics Impact

**Instruments:** none - tasks, explicit exceptions and flow counters expose outcomes.

**Emission points:** none.

**Tags:** none.

**Privacy:** No payloads or authorization values are logged.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See the [binding tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Bindings.Tests/BindingTests.cs),
[long-running tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Bindings.Tests/LongBindingTests.cs),
[generator tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Generators.Tests/GeneratorTests.cs)
and [validation ledger](../validation-gaps.md). Follow the
[local verification procedure](../internals/contributing.md#local-verification) to publish
and execute the NativeAOT smoke host. It exercises cross-assembly negotiation,
generated DTO codecs, reverse calls, ordered progress and explicit cancellation,
interface-valued results (including a reverse call and a long-running result),
then verifies real CLI exchanges. A successful publish or source declaration
does not establish that the executable ran or passed. The merged version
requires a fresh test run and native execution.

## Diagrams

```text
contract -> source generator -> proxy + dispatcher + codecs
peer A proxy -- queryinterface / req --> peer B registered implementation
             <-- not / crs / res -----
```

```text
importer                                  exporter
IMoreTools proxy -- CreateTools --------> IMoreTools implementation
                 <-- reference --------- export: target -> ITools instance
ITools proxy     -- target/method -------> generated ITools dispatcher
                 <-- result ------------- same ITools instance
```

Either peer can be the importer or exporter. Both references and routes are
valid only within their session.
