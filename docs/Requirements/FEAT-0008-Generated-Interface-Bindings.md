# FEAT-0008: Generated interface bindings

## Status

**ACTIVE**

## Capability

Either connected peer can negotiate a C# interface and invoke it through a
generated proxy. Implementations use generated dispatch and CBOR codecs.
Long-running calls expose typed progress, explicit cancellation and a final result.

## Context

This feature builds on [FEAT-0005](FEAT-0005-Rpc-Runtime.md).
[ADR-005](../Architecture/ADR-005-Generated-Interface-Bindings.md) records
the optional serialization boundary and compatibility choices.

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

## Design

The optional bindings project owns concrete CBOR serialization. The raw runtime
and protocol remain serializer-neutral. Binding types and extensions use the
`Mauve.Rpc.Bindings` namespace. The raw session stays in `Mauve.Rpc`.
See ADR-005 for payload schemas and lifecycle tradeoffs.

## Metrics Impact

**Instruments:** none - tasks, explicit exceptions and flow counters expose outcomes.

**Emission points:** none.

**Tags:** none.

**Privacy:** No payloads or authorization values are logged.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See the [binding tests](../../tests/Mauve.Rpc.Bindings.Tests/BindingTests.cs),
[long-running tests](../../tests/Mauve.Rpc.Bindings.Tests/LongBindingTests.cs),
[generator tests](../../tests/Mauve.Rpc.Generators.Tests/GeneratorTests.cs)
and [validation ledger](../validation-gaps.md). Follow the
[local verification procedure](../../README.md#local-verification) to publish
and execute the NativeAOT smoke host. It exercises cross-assembly negotiation,
generated DTO codecs, reverse calls, ordered progress and explicit cancellation,
then verifies real CLI exchanges. A successful publish or source declaration
does not establish that the executable ran or passed. The merged version
requires a fresh test run and native execution.

## Diagrams

```text
contract -> source generator -> proxy + dispatcher + codecs
peer A proxy -- queryinterface / req --> peer B registered implementation
             <-- not / crs / res -----
```
