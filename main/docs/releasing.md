# Releasing Mauve.Rpc

## NuGet releases

The [release workflow](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/.github/workflows/release.yml) stages the six library
packages; it does not package the CLI or directly publish packages. It runs
when an annotated SemVer tag matching `v*` is pushed and
`RELEASE_HOSTED_ENABLED` is `true`. The workflow validates release notes against
`CHANGELOG.md`, restores locked dependencies, builds and tests the solution,
runs Governance validation, verifies NativeAOT smoke tests and examples, then
packs and checks the packages.

Before pushing the tag:

- Add the release notes under the matching dated version heading in
  `CHANGELOG.md`.
- Enable the Actions variable `RELEASE_HOSTED_ENABLED`.
- Confirm the NuGet trusted-publishing policy names repository
  `mauve/Mauve.Rpc`, workflow file `release.yml`, NuGet user `mauvezero`, and
  environment `nuget-staging`.
- Ensure the tag points to the reviewed commit. Package versions are immutable;
  the workflow deliberately does not ignore duplicate-version errors.

The workflow creates a dependency inventory, vulnerability report, license
inventory, and SPDX SBOM, then records checksums and build-provenance
attestations in a retained release bundle. It stages the packages and symbols
as one `mauve-rpc-<version>` group using a short-lived NuGet credential; the
`nuget-staging` GitHub environment has no required-reviewer gate. Review the
retained license and dependency evidence as part of release verification.

After staging succeeds, the workflow creates a GitHub Release with the release
bundle and dispatches the documentation workflow for that tag. For a later
release, add its dated changelog section and update the default local package
version and consumer installation examples.

## Release evidence

The workflow retains package and review artifacts for 90 days and verifies
checksums and attestations before staging. This evidence is not a substitute
for review of the code or package contents.
