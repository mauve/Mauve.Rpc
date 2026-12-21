#!/usr/bin/env python3
"""Stages and publishes the versioned Mauve.Rpc documentation site.

stage    Prepares Markdown, tables of contents, llms.txt and llms-full.txt for one version.
publish  Copies a built site into a GitHub Pages tree and refreshes latest, the root mirror
         and the versions.json files.

Only the Python standard library is used so that the documentation build adds no packages.
"""

import argparse
import json
import re
import shutil
import sys
from functools import cmp_to_key
from pathlib import Path

REPOSITORY = "https://github.com/mauve/Mauve.Rpc"
SITE_URL = "https://mauve.github.io/Mauve.Rpc/"
MAIN = "main"
LATEST = "latest"
ROOT_DOCUMENTS = ["README.md", "FEATURES.md", "CHANGELOG.md"]
PRESERVED_ROOT_ENTRIES = {".git", ".nojekyll", "CNAME", LATEST}
NAMESPACE_ORDER = [
    "Mauve.Rpc.Protocol",
    "Mauve.Rpc.Transport",
    "Mauve.Rpc.Bindings",
    "Mauve.Rpc",
]

SEMVER = re.compile(
    r"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)"
    r"(-(0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(\.(0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*)?$"
)


class DocsError(Exception):
    """A documentation input or tree is invalid; the operation must not continue."""


# ---------------------------------------------------------------- versions


def is_valid_version(name):
    return name == MAIN or SEMVER.match(name) is not None


def is_stable(name):
    return name != MAIN and "-" not in name


def _split(version):
    core, _, pre = version.partition("-")
    return core, (pre if pre else None)


def _compare_number(left, right):
    # Numeric identifiers have no leading zeros, so a longer digit string is larger.
    if len(left) != len(right):
        return -1 if len(left) < len(right) else 1
    return (left > right) - (left < right)


def _compare_identifier(left, right):
    left_numeric, right_numeric = left.isdigit(), right.isdigit()
    if left_numeric and right_numeric:
        return _compare_number(left, right)
    if left_numeric != right_numeric:
        return -1 if left_numeric else 1
    return (left > right) - (left < right)


def compare_versions(left, right):
    left_core, left_pre = _split(left)
    right_core, right_pre = _split(right)
    for a, b in zip(left_core.split("."), right_core.split(".")):
        compared = _compare_number(a, b)
        if compared:
            return compared
    if left_pre is None or right_pre is None:
        if left_pre is None and right_pre is None:
            return 0
        return 1 if left_pre is None else -1
    left_ids, right_ids = left_pre.split("."), right_pre.split(".")
    for a, b in zip(left_ids, right_ids):
        compared = _compare_identifier(a, b)
        if compared:
            return compared
    return (len(left_ids) > len(right_ids)) - (len(left_ids) < len(right_ids))


def select_latest(versions):
    """Selects the newest stable version, then the newest prerelease, then main."""
    released = [v for v in versions if v != MAIN]
    candidates = [v for v in released if is_stable(v)] or released
    if candidates:
        return max(candidates, key=cmp_to_key(compare_versions))
    return MAIN if MAIN in versions else None


def order_versions(versions):
    released = sorted((v for v in versions if v != MAIN), key=cmp_to_key(compare_versions), reverse=True)
    return ([MAIN] if MAIN in versions else []) + released


# ---------------------------------------------------------------- link rewriting

INLINE_LINK = re.compile(r'(?P<open>\]\()(?P<target>[^)\s]+)(?P<close>(\s+"[^"]*")?\))')
REFERENCE_LINK = re.compile(r"^(?P<label>\s{0,3}\[[^\]]+\]:\s*)(?P<target>\S+)")


def _has_scheme(target):
    colon, slash = target.find(":"), target.find("/")
    return colon > 0 and (slash < 0 or colon < slash)


def _directory_of(path):
    return path.rpartition("/")[0]


def _normalize(base_directory, relative):
    segments = [s for s in base_directory.split("/") if s]
    for segment in (s for s in relative.split("/") if s):
        if segment == "..":
            if not segments:
                return None
            segments.pop()
        elif segment != ".":
            segments.append(segment)
    return "/".join(segments)


class LinkRewriter:
    """Rewrites relative Markdown links from repository paths to staged site paths.

    Links to staged documents stay relative or become absolute site URLs, directory links resolve
    to the directory's README, and links to anything else point at the repository at the
    documented Git reference.
    """

    def __init__(self, source, staged, git_ref):
        self.source = source
        self.staged = staged
        self.git_ref = git_ref

    def rewrite(self, markdown, document, absolute_base):
        output, in_fence = [], False
        for line in markdown.split("\n"):
            if line.lstrip().startswith("```"):
                in_fence = not in_fence
                output.append(line)
                continue
            if in_fence:
                output.append(line)
                continue
            line = INLINE_LINK.sub(
                lambda m: m["open"] + self._resolve(m["target"], document, absolute_base) + m["close"], line
            )
            line = REFERENCE_LINK.sub(
                lambda m: m["label"] + self._resolve(m["target"], document, absolute_base), line
            )
            output.append(line)
        return "\n".join(output)

    def _resolve(self, target, document, absolute_base):
        if not target or target[0] == "#" or _has_scheme(target):
            return target
        path, hash_, fragment = target.partition("#")
        fragment = hash_ + fragment
        resolved = _normalize(_directory_of(document), path)
        if resolved is None:
            return target
        is_directory = path.endswith("/") or (self.source / resolved).is_dir()
        key = ("README.md" if not resolved else resolved + "/README.md") if is_directory else resolved
        staged_target = self.staged.get(key)
        if staged_target is not None:
            if absolute_base is not None:
                return absolute_base + staged_target + fragment
            start = _directory_of(self.staged[document]) or "."
            relative = Path(staged_target).relative_to(Path(start)) if start == "." else Path(
                _relative_posix(staged_target, start)
            )
            return str(relative).replace("\\", "/") + fragment
        if not is_directory and not (self.source / resolved).is_file():
            print(f"warning: {document}: link target '{target}' does not exist; linking to the repository.",
                  file=sys.stderr)
        kind = "tree" if is_directory else "blob"
        return f"{REPOSITORY}/{kind}/{self.git_ref}/{resolved.rstrip('/')}{fragment}"


def _relative_posix(target, start):
    import posixpath

    return posixpath.relpath(target, start)


# ---------------------------------------------------------------- staging


def _find_example_readmes(source):
    examples = source / "examples"
    if not examples.is_dir():
        return []
    found = []
    for path in examples.rglob("README.md"):
        relative = path.relative_to(source).as_posix()
        if not {"bin", "obj"} & set(relative.split("/")):
            found.append(relative)
    return sorted(found, key=lambda p: p[: -len("README.md")])


def _find_example_sources(source):
    examples = source / "examples"
    if not examples.is_dir():
        return []
    found = []
    for path in examples.rglob("*.cs"):
        relative = path.relative_to(source).as_posix()
        if not {"bin", "obj"} & set(relative.split("/")):
            found.append(relative)
    return sorted(found)


def _find_docs(source):
    docs = source / "docs"
    if not docs.is_dir():
        return []
    return sorted(path.relative_to(source).as_posix() for path in docs.rglob("*.md"))


def _write(out, relative, content):
    path = out / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content.replace("\r\n", "\n"), encoding="utf-8", newline="\n")


def _read(path):
    return path.read_text(encoding="utf-8").replace("\r\n", "\n")


def _toc_item(name, href, extra=""):
    return f'- name: "{name.replace(chr(34), chr(92) + chr(34))}"\n  href: {href}\n{extra}'


def _root_toc(documents):
    toc = _toc_item("Overview", "index.md")
    if "FEATURES.md" in documents:
        toc += _toc_item("Features", "FEATURES.md")
    if "docs/guides/runtime.md" in documents:
        toc += _toc_item("Runtime guide", "docs/guides/runtime.md")
    if "docs/guides/cli.md" in documents:
        toc += _toc_item("Diagnostic CLI", "docs/guides/cli.md")
    if "examples/README.md" in documents:
        toc += _toc_item("Examples", "examples/", "  topicHref: examples/README.md\n")
    toc += _toc_item("API", "api/")
    if "CHANGELOG.md" in documents:
        toc += _toc_item("Changelog", "CHANGELOG.md")
    if "docs/internals/README.md" in documents:
        toc += _toc_item("Internals", "docs/internals/README.md")
    return toc


def _examples_toc(source, documents, staged):
    toc = ""
    examples = (d for d in documents if d.startswith("examples/"))
    for document in sorted(examples, key=lambda d: (
        0 if d == "examples/README.md" else
        1 if d.startswith("examples/06-") else
        3 if d.startswith(("examples/01-", "examples/02-")) else 2, d
    )):
        title = document
        for line in _read(source / document).split("\n"):
            if line.startswith("# "):
                title = line[2:].strip()
                break
        toc += _toc_item(title, staged[document][len("examples/"):])
    return toc


def _insert_source_link(page, directory, git_ref):
    link = f"> Source code: [{directory}]({REPOSITORY}/tree/{git_ref}/{directory})"
    lines = page.replace("\r\n", "\n").split("\n")
    for index, line in enumerate(lines):
        if line.startswith("# "):
            lines[index + 1:index + 1] = ["", link]
            return "\n".join(lines)
    return "\n".join([link, ""] + lines)


def _remove_missing_links(llms, version_base, staged_paths, api_metadata):
    pattern = re.compile(r"\]\(" + re.escape(version_base) + r"(?P<path>[^)#\s]*)")
    kept = []
    for line in llms.replace("\r\n", "\n").split("\n"):
        if line.startswith("- "):
            missing = next(
                (
                    m["path"]
                    for m in pattern.finditer(line)
                    if m["path"] and not _site_file_exists(m["path"], staged_paths, api_metadata)
                ),
                None,
            )
            if missing is not None:
                print(f"warning: llms.txt: this version has no '{missing}'; removing: {line}", file=sys.stderr)
                continue
        kept.append(line)
    return "\n".join(kept)


def _site_file_exists(path, staged_paths, api_metadata):
    if path in {"llms.txt", "llms-full.txt", "README.md"} or path in staged_paths:
        return True
    return path.startswith("api/") and path.endswith(".html") and (
        api_metadata.parent / (path[: -len(".html")] + ".yml")
    ).is_file()


# ---- API summary

_ANCHOR = re.compile(r'<a id="[^"]*"></a>\s*')
_ENUM_FIELD = re.compile(r"^`[^`]+`$")
_LINK_TEXT = re.compile(r"\[([^\]]+)\]\([^)]*\)")
_MD_ESCAPE = re.compile(r"\\([\\`*_{}\[\]()#+\-.!<>|])")


def _unescape(text):
    return _MD_ESCAPE.sub(r"\1", text)


def _clean_heading(line):
    return _unescape(_ANCHOR.sub("", line.lstrip("#").strip())).strip()


def _namespace_rank(file_name):
    for index, namespace in enumerate(NAMESPACE_ORDER):
        if file_name.startswith(namespace + "."):
            return index
    return len(NAMESPACE_ORDER)


def _append_type(output, lines):
    skipping = want_summary = in_code = False
    for raw in lines:
        line = raw.rstrip()
        if in_code:
            output.append(line)
            if line.startswith("```"):
                in_code = False
                output.append("")
            continue
        if line.startswith("#### "):
            skipping, want_summary = True, False
            continue
        if line.startswith("#"):
            skipping, want_summary = False, True
            level = line.index(" ")
            output.append(line[:level] + "# " + _clean_heading(line))
            output.append("")
            continue
        if skipping or not line or line.startswith(("Namespace:", "Assembly:")):
            continue
        if line.startswith("```"):
            in_code, want_summary = True, False
            output.append(line)
            continue
        if _ENUM_FIELD.match(line):
            want_summary = True
            output.append("- " + line)
            continue
        if want_summary:
            want_summary = False
            output.append(_unescape(_LINK_TEXT.sub(r"\1", line)))
            output.append("")


def api_summary(metadata_directory):
    entries = []
    for file in metadata_directory.glob("*.md"):
        lines = file.read_text(encoding="utf-8").splitlines()
        if lines and not _clean_heading(lines[0]).startswith("Namespace "):
            entries.append((_namespace_rank(file.name), file.name, lines))
    output = []
    for _, _, lines in sorted(entries, key=lambda e: (e[0], e[1])):
        _append_type(output, lines)
    return "\n".join(output).rstrip() + "\n"


def stage(args):
    version, source, out = args.version, Path(args.source), Path(args.out)
    if not is_valid_version(version):
        raise DocsError(f"'{version}' is not 'main' or a SemVer version without build metadata.")
    llms_template, api_metadata = Path(args.llms), out / "apimd"
    if not source.is_dir() or not llms_template.is_file() or not api_metadata.is_dir():
        raise DocsError("The source directory, llms.txt template and apimd metadata directory must exist.")

    documents = ([d for d in ROOT_DOCUMENTS if (source / d).is_file()]
                 + _find_example_readmes(source) + _find_docs(source))
    if "README.md" not in documents:
        raise DocsError("The documented source has no README.md.")
    staged = {d: "index.md" if d == "README.md" else d for d in documents}
    rewriter = LinkRewriter(source, staged, args.ref)
    version_base = SITE_URL + version + "/"

    for document in documents:
        page = rewriter.rewrite(_read(source / document), document, None)
        # Links to the latest site in the sources point at this version's own pages.
        page = page.replace(SITE_URL + LATEST + "/", version_base)
        if document.startswith("examples/") and document != "examples/README.md":
            page = _insert_source_link(page, document[: -len("/README.md")], args.ref)
        _write(out, staged[document], page)
    _write(out, "toc.yml", _root_toc(documents))
    _write(out, "examples/toc.yml", _examples_toc(source, documents, staged))

    llms = _read(llms_template).replace(SITE_URL + LATEST + "/", version_base)
    llms = _remove_missing_links(llms, version_base, set(staged.values()), api_metadata)
    _write(out, "llms.txt", llms)

    full = [llms.rstrip(), "", "# Full documentation", "",
            "The sections below contain the guides, internals, example READMEs, complete example sources and a "
            f"public API summary for Mauve.Rpc {version}. Links point to {version_base}."]
    for document in documents:
        text = rewriter.rewrite(_read(source / document), document, version_base)
        full += ["", "---", "", f"Source: {document}", "", text.rstrip()]
    full += ["", "---", "", "# Example sources", "",
             "Each example is a self-contained console application."]
    for example in _find_example_sources(source):
        full += ["", f"## {example}", "", "```csharp", _read(source / example).rstrip(), "```"]
    full += ["", "---", "", "# Public API summary", "",
             f"Generated from the Mauve.Rpc assemblies. Full API pages: {version_base}api/Mauve.Rpc.html", "",
             api_summary(api_metadata).rstrip()]
    _write(out, "llms-full.txt", "\n".join(full) + "\n")
    print(f"Staged {len(documents)} documents for version {version} in {out}.")


# ---------------------------------------------------------------- publishing


def _replace_directory(source, target):
    if target.exists():
        shutil.rmtree(target)
    shutil.copytree(source, target)


def _html_files(root, skip):
    for path in root.glob("*.html"):
        yield path
    for directory in root.iterdir():
        if directory.is_dir() and directory.name != ".git" and directory.name not in skip:
            yield from directory.rglob("*.html")


def _add_canonical_links(root, latest, skip):
    canonical_base = f"{SITE_URL}{latest}/"
    for file in _html_files(root, skip):
        html = file.read_text(encoding="utf-8")
        head = html.lower().find("</head>")
        if head < 0 or 'rel="canonical"' in html.lower():
            continue
        relative = file.relative_to(root).as_posix()
        link = f'<link rel="canonical" href="{canonical_base}{relative}">\n'
        file.write_text(html[:head] + link + html[head:], encoding="utf-8", newline="\n")


def _write_version_file(directory, folder, version, latest, versions):
    document = {"folder": folder, "version": version, "latest": latest, "versions": versions}
    (directory / "versions.json").write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8", newline="\n")


def publish(args):
    version, site, pages = args.version, Path(args.site), Path(args.pages)
    if not is_valid_version(version):
        raise DocsError(f"'{version}' is not 'main' or a SemVer version without build metadata.")
    if not (site / "index.html").is_file():
        raise DocsError(f"'{site}' does not contain a built site.")

    pages.mkdir(parents=True, exist_ok=True)
    _replace_directory(site, pages / version)
    versions = [d.name for d in pages.iterdir() if d.is_dir() and is_valid_version(d.name)]
    latest = select_latest(versions)
    if latest is not None:
        latest_source, latest_target = pages / latest, pages / LATEST
        _replace_directory(latest_source, latest_target)
        _add_canonical_links(latest_target, latest, set())
        for entry in list(pages.iterdir()):
            if entry.name in PRESERVED_ROOT_ENTRIES or entry.name in versions:
                continue
            shutil.rmtree(entry) if entry.is_dir() else entry.unlink()
        shutil.copytree(latest_source, pages, dirs_exist_ok=True)
        _add_canonical_links(pages, latest, set(versions) | {LATEST})

    ordered = order_versions(versions)
    _write_version_file(pages, "", latest, latest, ordered)
    if latest is not None:
        _write_version_file(pages / LATEST, LATEST, latest, latest, ordered)
    for name in versions:
        _write_version_file(pages / name, name, name, latest, ordered)
    (pages / ".nojekyll").write_text("", encoding="utf-8")
    print(f"Published {version}; latest is {latest or '(none)'}; versions: {', '.join(ordered)}.")


# ---------------------------------------------------------------- command line


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    stage_parser = commands.add_parser("stage", help="Stage documentation sources for one version.")
    stage_parser.add_argument("--source", required=True, help="Checkout of the documented Git reference.")
    stage_parser.add_argument("--ref", required=True, help="Git reference used for repository links.")
    stage_parser.add_argument("--version", required=True, help="'main' or a SemVer version.")
    stage_parser.add_argument("--llms", required=True, help="llms.txt template whose latest links are rewritten.")
    stage_parser.add_argument("--out", required=True, help="DocFX staging directory containing apimd/.")
    stage_parser.set_defaults(handler=stage)
    publish_parser = commands.add_parser("publish", help="Publish a built version into a Pages tree.")
    publish_parser.add_argument("--site", required=True, help="The built DocFX site for this version.")
    publish_parser.add_argument("--version", required=True, help="'main' or a SemVer version.")
    publish_parser.add_argument("--pages", required=True, help="The GitHub Pages working tree to update.")
    publish_parser.set_defaults(handler=publish)
    args = parser.parse_args(argv)
    try:
        args.handler(args)
    except DocsError as error:
        print(f"error: {error}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
