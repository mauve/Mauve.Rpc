#!/usr/bin/env bash
# Builds the documentation site for one version.
# Usage: scripts/build-docs.sh --source DIR --ref GIT_REF --version VERSION --out DIR
#   --source   checkout of the documented ref (defaults to this repository)
#   --ref      Git reference for links to repository files (defaults to HEAD's commit)
#   --version  site version folder: "main" or a SemVer version (defaults to "main")
#   --out      output directory; the built site is written to OUT/site
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
source_dir="$root"
git_ref=""
version="main"
out="$root/artifacts/docs"

while (( $# > 0 )); do
    case "$1" in
        --source) source_dir="$(cd "$2" && pwd)"; shift 2 ;;
        --ref) git_ref="$2"; shift 2 ;;
        --version) version="$2"; shift 2 ;;
        --out) out="$(mkdir -p "$2" && cd "$2" && pwd)"; shift 2 ;;
        *) echo "Unknown argument: $1" >&2; exit 2 ;;
    esac
done
if [[ -z "$git_ref" ]]; then
    git_ref="$(git -C "$source_dir" rev-parse HEAD)"
fi

staging="$out/staging"
rm -rf "$staging" "$out/site"
mkdir -p "$staging/bin"

# Build the documented libraries from the documented ref with that ref's own SDK and lock files.
# XML documentation is generated for the docs only; CS1591 would otherwise fail warnings-as-errors.
projects=(Mauve.Rpc Mauve.Rpc.Protocol Mauve.Rpc.Transport Mauve.Rpc.Transport.Tcp Mauve.Rpc.Transport.Unix Mauve.Rpc.Bindings)
for project in "${projects[@]}"; do
    (cd "$source_dir" && dotnet build "src/$project/$project.csproj" -c Release \
        -p:GenerateDocumentationFile=true "-p:NoWarn=CS1591%3BCS1573%3BCS1587")
    output="$source_dir/src/$project/bin/Release/net11.0"
    [[ -d "$output" ]] || output="$(dirname "$(find "$source_dir/src/$project/bin/Release" -name "$project.dll" | head -n1)")"
    cp "$output/$project.dll" "$staging/bin/"
    [[ -f "$output/$project.xml" ]] && cp "$output/$project.xml" "$staging/bin/"
done

# The site configuration, template, tooling and llms.txt fallback come from this repository.
cp "$root/eng/docs/docfx.json" "$staging/"
cp -R "$root/eng/docs/template" "$staging/template"
llms="$source_dir/llms.txt"
if [[ ! -f "$llms" ]]; then
    llms="$root/llms.txt"
fi

# `dotnet tool run` cannot start the net10.0 docfx tool under the pinned SDK, so the version pinned in
# eng/docs/.config/dotnet-tools.json is installed into a tool path and run through its apphost.
docfx_version="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["tools"]["docfx"]["version"])' \
    "$root/eng/docs/.config/dotnet-tools.json")"
tools="$out/tools"
if [[ ! -x "$tools/docfx" ]]; then
    dotnet tool install docfx --version "$docfx_version" --tool-path "$tools"
fi
export DOTNET_ROOT="${DOTNET_ROOT:-$(dirname "$(readlink -f "$(command -v dotnet)")")}"
export DOTNET_ROLL_FORWARD=Major
docfx() { "$tools/docfx" "$@"; }

docfx metadata "$staging/docfx.json" --warningsAsErrors
# Markdown API output is used for llms-full.txt; the HTML site uses the YAML output.
python3 "$root/eng/docs/docs_tool.py" stage \
    --source "$source_dir" --ref "$git_ref" --version "$version" --llms "$llms" --out "$staging"
docfx build "$staging/docfx.json" --warningsAsErrors

# Serve the staged Markdown next to the HTML so agents can fetch plain-text pages.
(cd "$staging" && find . -name '*.md' -not -path './apimd/*' -not -path './_site/*' -not -path './template/*' \
    -exec cp --parents {} _site/ \;)
cp "$staging/index.md" "$staging/_site/README.md"

mv "$staging/_site" "$out/site"
echo "Built documentation version $version at $out/site"
