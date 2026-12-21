# Validation methods and gaps

This editable ledger lists how each active requirement is checked. Add at
least one row for **every active requirement** in `docs/Requirements/`,
including requirements with automated tests. This file is yours to edit;
bundle updates do not overwrite it.

The ledger describes validation methods. It does not record that a test ran
or passed. Use test-run reports and the evidence matrix to review actual
outcomes. Follow the [installed Governance policy](../governance.md).
The merged flow-ID and string-trace layout, updated test metadata, and bindings
require fresh verification; earlier branch results do not prove the merge.

| Requirement | Validation method | Evidence or procedure | Owner | Validation targets | Prerequisites | Gap or waiver details |
| --- | --- | --- | --- | --- | --- | --- |
| FEAT-0001-012 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-013 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-016 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-017 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-018 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-019 | portable automated | [MessageWriterTests](../tests/Mauve.Rpc.Protocol.Tests/MessageWriterTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-020 | portable automated | [MessageWriterTests](../tests/Mauve.Rpc.Protocol.Tests/MessageWriterTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-021 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | Recheck all five types after merge |
| FEAT-0001-022 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | Recheck merged reader tests |
| FEAT-0001-022 | portable automated | [MessageWriterTests](../tests/Mauve.Rpc.Protocol.Tests/MessageWriterTests.cs) | Maintainers | portable | .NET SDK | Recheck merged writer tests |
| FEAT-0002-001 | portable automated | [MessageReaderFuzzTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderFuzzTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0002-001 | portable automated | [PushParserFuzzTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserFuzzTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-001 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-002 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-003 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-004 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0004-001 | portable automated | [TransportTests](../tests/Mauve.Rpc.Tests/TransportTests.cs), [LifecycleConcurrencyTests](../tests/Mauve.Rpc.Tests/LifecycleConcurrencyTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0004-002 | portable automated | [TransportTests](../tests/Mauve.Rpc.Tests/TransportTests.cs) | Maintainers | portable | Loopback TCP | None |
| FEAT-0004-003 | portable automated | [TransportTests](../tests/Mauve.Rpc.Tests/TransportTests.cs) | Maintainers | portable | Unix-domain socket support | Unsupported platforms are unavailable, not passing |
| FEAT-0004-004 | portable automated | [SessionFactoryTests](../tests/Mauve.Rpc.Tests/SessionFactoryTests.cs), [TransportTests](../tests/Mauve.Rpc.Tests/TransportTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0005-001 | portable automated | [RpcTests](../tests/Mauve.Rpc.Tests/RpcTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0005-002 | portable automated | [RpcTests](../tests/Mauve.Rpc.Tests/RpcTests.cs) | Maintainers | portable | Loopback TCP | None |
| FEAT-0005-003 | portable automated | [RpcTests](../tests/Mauve.Rpc.Tests/RpcTests.cs), [LifecycleConcurrencyTests](../tests/Mauve.Rpc.Tests/LifecycleConcurrencyTests.cs), [LongRunningTests](../tests/Mauve.Rpc.Tests/LongRunningTests.cs) | Maintainers | portable | Loopback TCP | Includes EOF cleanup cancellation and sequential capacity recovery |
| FEAT-0005-004 | portable automated | [BidirectionalTests](../tests/Mauve.Rpc.Tests/BidirectionalTests.cs) | Maintainers | portable | Loopback TCP; native procedure also exercises reverse requests | None |
| FEAT-0005-005 | portable automated | [LongRunningTests](../tests/Mauve.Rpc.Tests/LongRunningTests.cs), [BidirectionalTests](../tests/Mauve.Rpc.Tests/BidirectionalTests.cs) | Maintainers | portable | Loopback TCP | None |
| FEAT-0005-006 | portable automated | [LongRunningTests](../tests/Mauve.Rpc.Tests/LongRunningTests.cs) | Maintainers | portable | Loopback TCP | None |
| FEAT-0005-007 | portable automated | [LongRunningTests](../tests/Mauve.Rpc.Tests/LongRunningTests.cs) | Maintainers | portable | Loopback TCP | Includes failed-flow retirement after delivery stops on disposal and disconnect |
| FEAT-0005-008 | portable automated | [SessionFactoryTests](../tests/Mauve.Rpc.Tests/SessionFactoryTests.cs) | Maintainers | portable | Loopback TCP | None |
| FEAT-0005-009 | portable automated | [SessionFactoryTests](../tests/Mauve.Rpc.Tests/SessionFactoryTests.cs), [ReconnectBindingTests](../tests/Mauve.Rpc.Bindings.Tests/ReconnectBindingTests.cs) | Maintainers | portable | Loopback TCP | None |
| FEAT-0006-001 | portable automated | [CliTests](../tests/Mauve.Rpc.Cli.Tests/CliTests.cs) | Maintainers | portable | Built executable; TCP and Unix sockets | None |
| FEAT-0006-002 | portable automated | [CliTests](../tests/Mauve.Rpc.Cli.Tests/CliTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0006-003 | portable automated | [CliTests](../tests/Mauve.Rpc.Cli.Tests/CliTests.cs) | Maintainers | portable | NativeAOT verification also requires the README procedure and native toolchain | JIT runs alone do not prove native execution |
| FEAT-0007-001 | portable automated | [DistributedTracingTests](../tests/Mauve.Rpc.Tests/DistributedTracingTests.cs) | Maintainers | portable | .NET SDK | The full W3C string-vector and invalid-context matrix remains incomplete |
| FEAT-0007-002 | portable automated | [DistributedTracingTests](../tests/Mauve.Rpc.Tests/DistributedTracingTests.cs); [NativeAOT smoke host](../tests/Mauve.Rpc.Smoke/Program.cs) | Maintainers | portable | .NET SDK; native verification also requires the README procedure and NativeAOT toolchain | Native smoke verifies automatic raw propagation and sampled parentage; typed AOT and full ambient-context matrices remain incomplete |
| FEAT-0007-003 | portable automated | [DistributedTracingTests](../tests/Mauve.Rpc.Tests/DistributedTracingTests.cs); [NativeAOT smoke host](../tests/Mauve.Rpc.Smoke/Program.cs) | Maintainers | portable | Loopback TCP; native verification also requires the README procedure and NativeAOT toolchain | Native smoke verifies sampled remote parentage; the full execution-context restoration matrix remains incomplete |
| FEAT-0007-004 | portable automated | [DistributedTracingTests](../tests/Mauve.Rpc.Tests/DistributedTracingTests.cs) | Maintainers | portable | Loopback TCP | Concurrency, reverse requests, failures, cancellation, late replies, and shutdown remain incomplete |
| FEAT-0007-005 | portable automated | [DistributedTracingTests](../tests/Mauve.Rpc.Tests/DistributedTracingTests.cs) | Maintainers | portable | Loopback TCP | The complete explicit and automatic response-correlation matrix remains incomplete |
| FEAT-0007-006 | portable automated | [DistributedTracingTests](../tests/Mauve.Rpc.Tests/DistributedTracingTests.cs) | Maintainers | portable | .NET SDK | Complete listener/exporter-installation and transmitted-header coverage remains incomplete |
| FEAT-0008-001 | portable automated | [BindingTests](../tests/Mauve.Rpc.Bindings.Tests/BindingTests.cs) | Maintainers | portable | .NET SDK; loopback TCP | Recheck after merge |
| FEAT-0008-002 | portable automated | [GeneratorTests](../tests/Mauve.Rpc.Generators.Tests/GeneratorTests.cs) | Maintainers | portable | .NET SDK | Includes shared DTO graph output bounds, fingerprint compatibility and compiler complexity limits |
| FEAT-0008-003 | portable automated | [BindingTests](../tests/Mauve.Rpc.Bindings.Tests/BindingTests.cs), [GeneratorTests](../tests/Mauve.Rpc.Generators.Tests/GeneratorTests.cs) | Maintainers | portable | .NET SDK; native procedure requires a NativeAOT toolchain | JIT runs alone do not prove native execution |
| FEAT-0008-004 | portable automated | [BindingTests](../tests/Mauve.Rpc.Bindings.Tests/BindingTests.cs) | Maintainers | portable | .NET SDK; loopback TCP | Recheck after merge |
| FEAT-0008-005 | portable automated | [LongBindingTests](../tests/Mauve.Rpc.Bindings.Tests/LongBindingTests.cs) | Maintainers | portable | .NET SDK; loopback TCP | Includes queued progress, cancellation before dispatch, repeated cancellation and flow-ID reuse races |
| FEAT-0008-006 | portable automated | [GeneratorTests](../tests/Mauve.Rpc.Generators.Tests/GeneratorTests.cs), [InterfaceResultTests](../tests/Mauve.Rpc.Bindings.Tests/InterfaceResultTests.cs) | Maintainers | portable | .NET SDK; loopback TCP | Task, ValueTask, RpcCall, nullability, invalid contracts and fingerprint changes |
| FEAT-0008-007 | portable automated | [InterfaceResultTests](../tests/Mauve.Rpc.Bindings.Tests/InterfaceResultTests.cs) | Maintainers | portable | .NET SDK; loopback TCP | Distinct implementations and progress results over loopback; option propagation and concurrent-call matrices remain incomplete |
| FEAT-0008-008 | portable automated | [InterfaceResultTests](../tests/Mauve.Rpc.Bindings.Tests/InterfaceResultTests.cs) | Maintainers | portable | .NET SDK; loopback TCP | Reference field/target validation; the full per-field mismatch and older-peer matrix remains incomplete |
| FEAT-0008-009 | portable automated | [InterfaceResultTests](../tests/Mauve.Rpc.Bindings.Tests/InterfaceResultTests.cs) | Maintainers | portable | .NET SDK; loopback TCP | Limit exhaustion and session-end behavior; concurrent exhaustion and ambiguous-send races remain incomplete |
| FEAT-0008-001 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Execute the published smoke host; publish alone is not evidence |
| FEAT-0008-002 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises generated registration from a separate contract assembly |
| FEAT-0008-003 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises generated DTO codecs in the published executable |
| FEAT-0008-004 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises reverse calls in the published executable |
| FEAT-0008-005 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises ordered progress and cooperative cancellation |
| FEAT-0008-006 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises interface-valued results in the published executable |
| FEAT-0008-007 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises interface-valued results in the published executable |
| FEAT-0008-008 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises interface-valued results in the published executable |
| FEAT-0008-009 | environment-gated automated | [NativeAOT smoke procedure](internals/contributing.md#local-verification) | Maintainers | portable | NativeAOT compiler/linker toolchain; supported RID; TCP and Unix sockets | Exercises interface-valued results in the published executable |

Use one row for each validation method. The method must be one of
**missing**, **manual**, **portable automated**,
**environment-gated automated**, or **waived**. List the applicable target
IDs, or leave the target cell empty when the method applies to every target
for that requirement.

Link to the test or procedure. Name any required environment or other
prerequisite. Keep run results separate from the planned method. A missing
or unavailable check is a gap, not a pass. A non-C# automated check must
link to a procedure file in this repository.

A waiver needs an approver, an owner, a reason, and an expiry. Record
`approver: Name; reason: Explanation; expiry: YYYY-MM-DD` in the final
column. A waiver accepts a gap; it does not turn the requirement into a
passing test.

The source declaration check validates the ledger but does not combine it
with test-run reports. The evidence matrix can combine the ledger with TRX,
manual, and procedure reports. It is report-only unless you run it with
`--verify`. See the
[Mauve.Governance validation-target guide](https://github.com/mauve/Mauve.Governance/blob/main/docs/validation-targets.md).
