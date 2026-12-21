# FEAT-0002: Parser fuzzing

## Status

**ACTIVE**

## Capability

The test suite exercises parsers of untrusted protocol bytes against generated
inputs.

## Context

Mutation and random-input tests complement focused examples; they do not prove
the absence of defects. [ADR-001](../Architecture/ADR-001-Parser-Fuzzing.md)
records the choice of runner and scope.

## Requirements

### FEAT-0002-001 - Automated parser fuzzing

The portable test suite MUST exercise each parser of untrusted protocol bytes
with reproducible random and mutated inputs. Each fuzz test MUST fail on
unexpected exceptions or invalid successful results. The CI test step MUST
run these tests. Parser changes MUST retain the applicable fuzz tests.

**Security:** Untrusted frames can trigger unexpected failure paths; bounded,
repeatable inputs support investigation without claiming exhaustive coverage.

**Acceptance:** The MSTest fuzz test uses a fixed seed, checks successful
results, and runs in the ordinary MTP test suite.

## Metrics Impact

**Instruments:** none - fuzzing produces test results, not runtime metrics.

**Emission points:** none.

**Tags:** none.

**Privacy:** Generated input contains no production data.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See [MessageReaderFuzzTests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Protocol.Tests/MessageReaderFuzzTests.cs)
and the [validation ledger](../validation-gaps.md). Source declarations do not
establish that a run passed.

## Diagrams

No diagram is needed for the single-runner test flow.
