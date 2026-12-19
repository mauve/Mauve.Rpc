#!/usr/bin/env bash
# Packs all public libraries, verifies their release metadata, and runs a package consumer.
# Usage: scripts/verify-packages.sh [VERSION] [OUTPUT_DIR]
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${1:-0.1.0}"
if [[ ! "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.-]+)?$ ]]; then
    echo "Expected a package version such as 0.1.0 or 1.0.0-preview.1." >&2
    exit 1
fi
command -v jq >/dev/null
mkdir -p "$root/artifacts/obj"
work="$(mktemp -d "$root/artifacts/obj/package-check.XXXXXXXX")"
trap 'rm -rf -- "$work"' EXIT

output="${2:-$work/feed}"
mkdir -p "$output"
output="$(realpath "$output")"
if [[ -n "$(find "$output" -mindepth 1 -maxdepth 1 -print -quit)" ]]; then
    echo "Package output directory must be empty: $output" >&2
    exit 1
fi

cd "$root"
commit="$(git rev-parse HEAD)"
if ! grep -qE "^## \[$version\] - [0-9]{4}-[0-9]{2}-[0-9]{2}[[:space:]]*$" CHANGELOG.md; then
    echo "Changelog section missing for $version" >&2
    exit 1
fi

for project in \
    Mauve.Rpc \
    Mauve.Rpc.Protocol \
    Mauve.Rpc.Transport \
    Mauve.Rpc.Transport.Tcp \
    Mauve.Rpc.Transport.Unix \
    Mauve.Rpc.Bindings; do
    dotnet pack "src/$project/$project.csproj" -c Release --no-restore -o "$output" \
        "-p:Version=$version" "-p:PackageVersion=$version" "-p:SourceRevisionId=$commit" \
        -p:ContinuousIntegrationBuild=true
done

python3 - "$output" "$version" CHANGELOG.md <<'PY'
import pathlib
import re
import sys
import xml.etree.ElementTree as ET
import zipfile

output, version, changelog = sys.argv[1:]
text = pathlib.Path(changelog).read_text(encoding="utf-8")
heading = re.search(
    r"(?m)^## \[" + re.escape(version) + r"\] - \d{4}-\d{2}-\d{2}\s*$", text
)
if heading is None:
    raise SystemExit(f"Changelog section missing for {version}")
end = re.search(r"(?m)^## ", text[heading.end():])
body = text[heading.end():heading.end() + end.start() if end else None].strip()
release_notes = []
packages = (
    "Mauve.Rpc",
    "Mauve.Rpc.Protocol",
    "Mauve.Rpc.Transport",
    "Mauve.Rpc.Transport.Tcp",
    "Mauve.Rpc.Transport.Unix",
    "Mauve.Rpc.Bindings",
)
for package in packages:
    path = pathlib.Path(output) / f"{package}.{version}.nupkg"
    with zipfile.ZipFile(path) as archive:
        nuspec = next(name for name in archive.namelist() if name.endswith(".nuspec"))
        metadata = ET.fromstring(archive.read(nuspec))
        value = next(
            (element.text for element in metadata.iter() if element.tag.endswith("}releaseNotes")),
            None,
        )
    if not body or not value or body not in value:
        raise SystemExit(f"{package} is missing the current changelog section")
    release_notes.append(value)
if len(set(release_notes)) != 1:
    raise SystemExit("Package release notes differ")
PY

jq --arg version "$version" \
    '(.packages[].dependencies[]? | select(.version == "$VERSION") | .version) = $version' \
    eng/package-manifest.json > "$work/package-manifest.json"
dotnet tool run governance -- maintainer packages verify \
    "$output" "$version" "$work/package-manifest.json"

cat >"$work/NuGet.Config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration><packageSources><clear /><add key="local" value="$output" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>
EOF
printf '<Project />\n' >"$work/Directory.Build.props"
printf '<Project />\n' >"$work/Directory.Packages.props"
mkdir "$work/consumer"
cp examples/06-GeneratedBindings/Program.cs "$work/consumer/Program.cs"
cat >"$work/consumer/Consumer.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Mauve.Rpc.Bindings" Version="[$version]" />
    <PackageReference Include="Mauve.Rpc.Transport.Tcp" Version="[$version]" />
  </ItemGroup>
</Project>
EOF
dotnet restore "$work/consumer/Consumer.csproj" --configfile "$work/NuGet.Config" \
    --packages "$work/packages"
dotnet build "$work/consumer/Consumer.csproj" -c Release --no-restore
result="$(dotnet run --project "$work/consumer/Consumer.csproj" -c Release --no-build --no-restore)"
if [[ "$result" != *"Sum: 42"* || "$result" != *"Artifact: release.zip"* ]]; then
    echo "The package consumer returned unexpected output: $result" >&2
    exit 1
fi
echo "Package layout and generated-binding consumer verified for $version."
