# Validation methods and gaps

This editable ledger lists how each active requirement is checked. Add at
least one row for **every active requirement** in `docs/Requirements/`,
including requirements with automated tests. This file is yours to edit;
bundle updates do not overwrite it.

The ledger describes validation methods. It does not record that a test ran
or passed. Use test-run reports and the evidence matrix to review actual
outcomes. Follow the [installed Governance policy](../governance.md).

| Requirement | Validation method | Evidence or procedure | Owner | Validation targets | Prerequisites | Gap or waiver details |
| --- | --- | --- | --- | --- | --- | --- |
| FEAT-0001-012 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-013 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-014 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-015 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-016 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-017 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-018 | portable automated | [MessageReaderTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-019 | portable automated | [MessageWriterTests](../tests/Mauve.Rpc.Protocol.Tests/MessageWriterTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0001-020 | portable automated | [MessageWriterTests](../tests/Mauve.Rpc.Protocol.Tests/MessageWriterTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0002-001 | portable automated | [MessageReaderFuzzTests](../tests/Mauve.Rpc.Protocol.Tests/MessageReaderFuzzTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0002-001 | portable automated | [PushParserFuzzTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserFuzzTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-001 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-002 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-003 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |
| FEAT-0003-004 | portable automated | [PushParserTests](../tests/Mauve.Rpc.Protocol.Tests/PushParserTests.cs) | Maintainers | portable | .NET SDK | None |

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
