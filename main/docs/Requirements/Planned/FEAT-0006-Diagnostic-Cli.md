# FEAT-0006: Native generated CBOR adapter

## Status

**PLANNED**

## Capability

Use an automatic, source-generated Dahomey.Cbor adapter in a NativeAOT CLI
without coupling the RPC runtime to that serializer.

## Context

The [active CLI feature](../FEAT-0006-Diagnostic-Cli.md) supports raw requests.
A JIT-only example verifies Dahomey generated records and collections. Publishing
the same generated-context path with Dahomey.Cbor 1.28.0 produces IL2104/IL3053
and detailed reflection analysis errors, including IL3050 in converter providers.
Its documented generated support does not yet satisfy this repository's
warning-free native build. No suppression or serializer substitution is planned.

## Requirements

### FEAT-0006-004 - Native generated Dahomey adapter

A CLI-side Dahomey adapter MUST serialize declared DTO graphs through generated
metadata in a NativeAOT executable without trimming or AOT warnings. Undeclared
root types MUST fail explicitly. The Client/Server/Session classes and their
project MUST NOT depend on Dahomey.Cbor.

**Security:** The supported path MUST NOT fall back to runtime type discovery.

**Acceptance:** Publish and execute generated record and nested-collection
requests through `Request<T>` under NativeAOT; independently decode their CBOR.
The JIT-only example does not satisfy this acceptance condition.

## Metrics Impact

**Instruments:** none - serialization has no metrics contract.

**Emission points:** none.

**Tags:** none.

**Privacy:** DTO content may be sensitive.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

The [JIT example](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Cli.Tests/DahomeyArgumentSerializer.cs)
and [tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Cli.Tests/CliTests.cs) establish only JIT
behavior. Native acceptance remains blocked on a warning-free dependency path.

## Diagrams

No separate diagram is needed; the active feature shows the boundary.
