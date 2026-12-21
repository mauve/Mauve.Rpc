# Contributor verification and publishing

## Local verification

Install .NET SDK 11.0.100 and a NativeAOT toolchain for your platform. On Linux,
NativeAOT needs a C compiler, linker and development libraries. Then run:

```sh
dotnet tool restore
dotnet restore Mauve.Rpc.slnx --locked-mode
dotnet build Mauve.Rpc.slnx -c Release --no-restore
dotnet test --solution Mauve.Rpc.slnx -c Release --no-build
dotnet tool run governance -- repo validate .
dotnet publish src/Mauve.Rpc.Cli -c Release -r linux-x64 -p:PublishAot=true -p:MauveAotPublish=true -p:RestoreLockedMode=false -o artifacts/aot
dotnet publish tests/Mauve.Rpc.Smoke -c Release -r linux-x64 -p:PublishAot=true -p:MauveAotPublish=true -p:RestoreLockedMode=false -o artifacts/smoke-aot
./artifacts/smoke-aot/Mauve.Rpc.Smoke "$(pwd)/artifacts/aot/Mauve.Rpc.Cli"
bash scripts/verify-examples.sh
bash scripts/verify-docs.sh
```

`scripts/verify-examples.sh` runs every example and checks its output.
`scripts/verify-docs.sh` builds the documentation site (needs `python3`, `jq`
and network access to restore DocFX) and checks versioned publishing in a
scratch Pages tree. See [Documentation publishing](#documentation-publishing).

Use the runtime identifier for your machine instead of `linux-x64` when
publishing locally. The AOT publish uses an unlocked, RID-specific restore in
`obj/`; it does not change the checked-in solution lock files. The normal
test run includes a reproducible bounded mutation and random-input fuzz test.
The smoke host checks automatic trace propagation and sampled client/server
Activity parentage in-process, then checks actual CLI exchanges over both
transports, the generic request injection boundary, and a long-running flow,
and shuts down its server processes. It also exercises negotiated interfaces
across a separate contract assembly, generated DTO codecs, reverse calls,
ordered progress and explicit cancellation. It requires Unix-domain socket
support. A native publish alone is not execution evidence.

## Documentation publishing

The site at <https://mauve.github.io/Mauve.Rpc/> is built by DocFX from
`README.md`, `FEATURES.md`, the guides, internals, requirements, example READMEs
and the XML documentation of the
runtime assemblies, using `scripts/build-docs.sh` and `eng/docs/`. The
`Publish documentation` workflow (`.github/workflows/docs.yml`) pushes to the
`gh-pages` branch when the repository variable `DOCS_HOSTED_ENABLED` is `true`:

- a push to `main` publishes the `/main/` preview;
- a published release `vX.Y.Z` publishes `/X.Y.Z/` and refreshes `/latest/` and the
  root mirror (the newest stable version, else the newest prerelease);
- a manual run with a release `tag` backfills an existing version.

Build one version locally with
`bash scripts/build-docs.sh --version main --out artifacts/docs`; the site is
written to `artifacts/docs/site`. GitHub Pages must serve the `gh-pages` branch
from `/`.


The repository is enrolled in Mauve.Governance's `core-requirements` profile.
The installed managed Governance workflows are opt-in; the separate CI workflow
runs repository validation. MTP TRX imports may retain the class rather than
the method as runner identity, so method-level source completeness can remain
unmatched even when requirement outcomes are imported.
