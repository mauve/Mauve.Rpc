# POL-0001 - Runtime compatibility and performance

**Owner:** Mauve.Rpc maintainers

**Scope:** Production projects under `src/`, their public APIs and
dependencies, and changes that affect their build or runtime behavior.
These rules apply on every supported deployment platform. They extend
[MGOV-POL-006](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/governance.md#mgov-pol-006---security-performance-and-design-quality).

Mauve.Rpc is a low-level, high-performance RPC library. Its protocol library
and CLI must work with .NET 11 and NativeAOT. Avoiding payload copies is a
preference, not a reason to compromise correctness, security, or safe memory
ownership.

## Requirements

### .NET 11 and NativeAOT

- Production projects MUST target .NET 11 (`net11.0`).
- The protocol library and CLI MUST remain compatible with NativeAOT, including
  their production dependencies and supported public API paths.
- Contributors MUST use AOT-compatible alternatives to runtime code generation
  and reflection that depends on metadata unavailable after trimming.
- Contributors MUST resolve AOT and trimming warnings in affected code.
  Contributors MUST NOT suppress such a warning without documenting why the
  affected path is safe and how it is verified.
- Contributors MUST verify affected behavior in a NativeAOT-published executable
  when a change introduces or alters an AOT-sensitive path.

### Performance and copies

- Contributors MUST consider latency, throughput, allocations, and payload
  copies when designing or changing performance-sensitive paths.
- Contributors SHOULD avoid unnecessary payload copies and allocations,
  especially in serialization, parsing, and transport hot paths.
- Contributors MUST document buffer ownership and lifetime when an API exposes
  borrowed or pooled memory. Borrowed memory MUST NOT outlive its owner.
- Contributors MUST preserve input validation, data integrity, and memory
  safety when avoiding a copy. Contributors MAY copy when needed for those
  properties or for a clear ownership boundary.
- Contributors MUST document material performance tradeoffs in the owning
  feature or ADR. When a change makes a material performance claim,
  contributors MUST provide a reproducible measurement with its workload,
  environment, and baseline. No numeric performance target is set yet.

## Verification and enforcement

Reviewers MUST check changes against these rules. Relevant feature documents
or ADRs MUST describe material design choices and verification.

The [CI workflow](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/.github/workflows/ci.yml) builds the solution with
warnings treated as errors and publishes and runs the CLI with NativeAOT on
`linux-x64`. The production projects set `IsAotCompatible`; the
[local verification instructions](../internals/contributing.md#local-verification)
give the same commands. These checks cover the built code and the paths
reached by the CLI smoke run; they do not prove that every public protocol
API, dependency, or deployment platform works under NativeAOT.

The workflow does not enforce the copy preference, performance tradeoffs,
or coverage of all AOT-sensitive paths. Those rules require review and
appropriate focused tests or measurements. The policy itself has no
automated validator, and whether CI is a required branch check is configured
outside this repository.
