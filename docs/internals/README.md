# Internals and contributor documentation

These documents describe how Mauve.Rpc works and how it is maintained. For
using the library, start with the [features guide](../../FEATURES.md) and
[runtime guide](../guides/runtime.md).

- [Protocol and parsing](protocol.md): message reader, writer and incremental
  parsers, including ownership and frame boundaries.
- [Contributor verification and publishing](contributing.md): build, tests,
  NativeAOT verification and documentation publishing.
- [Requirements](../Requirements/README.md): implemented behavior and planned
  work, including [message format](../Requirements/FEAT-0001-Message-Format.md)
  and [push parsing](../Requirements/FEAT-0003-Push-Parsing.md).
- [Architecture decisions](../Architecture/ADR-003-Rpc-Runtime-And-Transports.md):
  runtime and transport design; other decisions are in the same directory.
- [Runtime policy](../Policies/POL-0001-Runtime-Compatibility-And-Performance.md)
  and [release instructions](../releasing.md).
