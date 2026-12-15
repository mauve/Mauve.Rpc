# Mauve.Rpc

An initial .NET 11 RPC project scaffold. No RPC protocol or CLI commands are
implemented yet.

- `src/Mauve.Rpc.Protocol`: NativeAOT-compatible protocol library scaffold.
- `src/Mauve.Rpc.Cli`: NativeAOT-publishable executable referencing Mauve.Cli.
- `tests/Mauve.Rpc.Protocol.Tests`: MSTest / Microsoft.Testing.Platform
  project referencing the protocol library. It contains no product tests yet.

The [runtime compatibility and performance policy](docs/Policies/POL-0001-Runtime-Compatibility-And-Performance.md)
sets the .NET 11, NativeAOT and copy-avoidance expectations for contributors.

## Local verification

Install .NET SDK 11.0.100 and a NativeAOT toolchain for your platform. On Linux,
NativeAOT needs a C compiler, linker and development libraries. Then run:

```sh
dotnet tool restore
dotnet restore Mauve.Rpc.slnx --locked-mode
dotnet build Mauve.Rpc.slnx -c Release --no-restore
dotnet test Mauve.Rpc.slnx -c Release --no-build -- --ignore-exit-code 8
dotnet tool run governance -- repo validate .
dotnet publish src/Mauve.Rpc.Cli -c Release -r linux-x64 -p:PublishAot=true -p:MauveAotPublish=true -p:RestoreLockedMode=false -o artifacts/aot
./artifacts/aot/Mauve.Rpc.Cli
```

Use the runtime identifier for your machine instead of `linux-x64` when
publishing locally. The AOT publish uses an unlocked, RID-specific restore in
`obj/`; it does not change the checked-in solution lock files. The zero-test
baseline verifies neither RPC behavior nor
coverage. Add requirement-linked behavioral tests as features are implemented.
Remove `--ignore-exit-code 8` once product tests exist so that an empty test run
fails CI.

The repository is enrolled in Mauve.Governance's `core-requirements` profile.
The installed managed Governance workflows are opt-in; the separate CI workflow
runs repository validation. MTP TRX imports may retain the class rather than
the method as runner identity, so method-level source completeness can remain
unmatched even when requirement outcomes are imported.
