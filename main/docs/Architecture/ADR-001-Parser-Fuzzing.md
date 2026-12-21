# ADR-001: Reproducible parser fuzzing in MSTest

## Status

Accepted.

## Context

Protocol parsers handle untrusted bytes. Fuzzing must run with the normal
portable test suite and must be reproducible without a separate shell harness.

## Decision

[FEAT-0002-001](../Requirements/FEAT-0002-Fuzzing.md#feat-0002-001---automated-parser-fuzzing)
requires seeded random inputs and mutations of valid inputs in MSTest/MTP.
Keep the iteration count and input sizes bounded so CI can execute the test.
Report the seed and case index on invariant failure. Unexpected exceptions fail
the test; format errors are expected rejection.

## Consequences

The normal test gate runs fuzzing without additional tools. A fixed seed makes
regressions reproducible, but this is not coverage-guided fuzzing and cannot
prove safety or exhaust the input space. Additional longer or coverage-guided
campaigns remain useful and are not represented as a required gate.
