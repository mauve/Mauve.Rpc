# Feature specification lifecycle

**Contributor guide:** Use this folder to describe and review repository
features. For setup and day-to-day use of Mauve.Governance, start with the
[user documentation](https://github.com/mauve/Mauve.Governance/tree/main/docs).

This editable guide starts from a Mauve.Governance template. Adapt it to this
repository without weakening the installed
[policy](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/governance.md) or the
[original Mauve.Governance Policy](https://github.com/mauve/Mauve.Governance/blob/main/src/Mauve.Governance.Templates/templates/docs/governance.md).
It is not manifest-owned; updates do not replace it.

## Writing requirements

Follow the canonical policy's
[requirement language](https://github.com/mauve/Mauve.Governance/blob/main/src/Mauve.Governance.Templates/templates/docs/governance.md#requirement-language).
Use short, direct sentences and common words. Use consistent terms; define
necessary technical terms or link to their definitions. State one rule per
sentence with its actor, condition and observable result. Use the specified
uppercase BCP 14 keywords for requirement strength. Do not change the
meaning of an existing rule to simplify it. Reviewers check prose; the Tool
does not validate language quality.

## Active features

Keep implemented and partially implemented features in
`docs/Requirements/FEAT-<id>-<name>.md`. Each document records Status,
Capability, Context, Requirements, Metrics Impact, Verification and Diagrams.
Each active requirement has a unique `### FEAT-<id>-<requirement>` heading
with explicit **Acceptance:** and **Security:** evidence. Link its validation
method in `docs/validation-gaps.md`; a documented test is not proof it ran.
In `Status`, an optional `**Validation targets:**` line lists comma-separated
backticked IDs from `docs/validation-targets.md`. Omission means every
configured target applies. The same optional line under a requirement heading
selects a subset of the feature's targets; omission inherits the feature's
targets. Test `ValidationTarget` metadata restricts the feature targets on
which a test applies; each linked requirement uses the intersection with its
own targets.

Two optional sections, `Design` then `Implementation Plan`, may appear once
each between `Requirements` and `Metrics Impact`; no other extra sections are
accepted. A minimal skeleton: `# FEAT-<id>: <title>`, then `## Status`
(**PLANNED** for drafts), `## Capability`, `## Context`, `## Requirements`
(with `### FEAT-<id>-<n> - <title>` plus **Security:** and **Acceptance:**
lines), `## Metrics Impact` (with `**Instruments:** none - <reason>` or a
top-level list of backticked instrument names, followed by Emission points,
Tags, Privacy, Dashboards and Tests labels; keep tags and descriptions outside
the instrument list. Values may span paragraphs or lists until the next metric
label. Optional `**Diagnostics:**` lines list backticked codes, and names and
codes must be unique across documents), `## Verification`, `## Diagrams`.
Start new documents from the editable
[`FEATURE_TEMPLATE.md`](FEATURE_TEMPLATE.md) scaffold. It is created when
missing and is never replaced by a Governance update.

## Planned work and decisions

Keep proposals and unimplemented requirements in `Planned/` with an explicit
**PLANNED** status. Promote a requirement or whole feature to its active
owner in the same change as implementation, behavioral tests, traceability,
metrics/diagnostics, architecture and the applicable gate. Keep remaining
drafts under `Planned/` without reusing requirement IDs. Record material
decisions in `docs/Architecture/ADR-ZZZ-*.md` and link affected requirements.
Document retirement and supersession rather than presenting planned or
retired work as current evidence.

The Tool validates present lifecycle files and basic active/planned document
structure; it does not validate promotion evidence or test coverage.
