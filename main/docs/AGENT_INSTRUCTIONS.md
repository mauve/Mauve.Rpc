# Repository agent instructions

This editable file starts from a Mauve.Governance template and is linked from
the managed `AGENTS.md`. It is not manifest-owned: updates never replace it.
Record repository-specific rules for contributors and agents here, such as
required ADRs, test conventions, build commands and local policies. The
[Mauve.Governance Policy](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/governance.md) still applies and a rule documented
here is not enforced until its own validator or required gate exists.

Follow the [runtime compatibility and performance policy](Policies/POL-0001-Runtime-Compatibility-And-Performance.md)
for .NET 11, NativeAOT and copy avoidance. Add feature requirements and
MSTest/MTP behavioral tests alongside new functionality. See the
[contributor guide](internals/contributing.md) for local verification commands.
