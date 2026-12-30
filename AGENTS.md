# Agent guide — PNGCrushCS

Working agreement for **all** coding agents and human contributors working in
this repository. These rules are not optional. The full house spec lives in
[`Hawkynt/RepositoryTemplate`](https://github.com/Hawkynt/RepositoryTemplate/blob/main/AGENTS.md);
this file is the per-repo distillation.

## What this is

A **hybrid** C# image suite: NuGet packages (pure-managed image format
readers/writers, `Hawkynt.FileFormats.Images` meta-package) **and** a CLI
optimizer (`Crush.Image`) plus a viewer. Solution `PngCrush.slnx`; shared
build logic in `Directory.Build.props/.targets` and `build/`. Note the
**working-directory layout** documented in the README — sibling checkouts are
expected by relative csproj paths.

## Commits

- **Group changes semantically/logically** — one format/optimizer/concern per
  commit. Long-form diagnostic commit bodies (root cause → mechanism → fix)
  are the house style here — keep writing them.
- **Every subject line starts with a prefix**: `+` added · `-` removed ·
  `*` changed · `#` bug fixed · `!` critical todo.
- Never start a subject with "fix"/"bugfix"/"changed"/"modified".
- **No AI traces anywhere**: no `Co-Authored-By` AI lines, no "Generated
  with" footers, no agent mentions in messages, comments, or authorship.

## The loop (always, in this order)

1. **Before committing**: `dotnet build` + run the test suites under
   `Tests/` with the same category filters CI uses
   (`TestCategory!=Regression&TestCategory!=Performance` for the required
   tier). Wall-clock-sensitive tests get `[Category("Performance")]` — they
   run advisory, never blocking.
2. **Commit** (rules above), **push** to a working branch and open a pull request to `main`.
3. **Wait for the gate run** on your pull request's head. Once it is green the merge train batches
   the pull request with the others, runs the full battery once on the batch and merges it — the
   owner's pull requests automatically, anybody else's after the owner comments `/merge`. Never push
   to `main`, never merge by hand. A red batch comes back as a failed `train/full` status and a
   comment with the run link; a merge triggers the nightly (dated prerelease + GFS prune).

Stable releases are **manual** (`gh workflow run release.yml`, semver
`v<version>` tags — this repo HAS a coordinated version) — never cut one
unless explicitly asked.

## Sourcing an implementation

Never write a format, codec, cipher or compression scheme out of your own understanding when
somebody has already got it right. Work **down** this ladder, stop at the first rung that applies,
and say in the commit body which rung you used and why the ones above it did not.

**1 — Licence-compatible source you can take.** MIT, BSD, Apache-2.0, LGPL, MPL-2.0, public domain: anything
this repository's LGPL-3.0-or-later can absorb. Search for it before writing anything. There are two
ways to take it and the choice is not cosmetic:

- **Vendor it** — a verbatim subtree under `Vendored/<Library>/` next to its own `LICENSE.txt`, kept
  in the upstream's own formatting. Do *not* restyle it: the whole point is that the next upstream
  version still applies cleanly, and a reformatted copy conflicts on every update. Keep it out of
  the published API surface with the `exclude-namespace` input of the `package-readme` action rather
  than by editing the source.
- **Convert it** — carry the algorithm across into this codebase properly. Converted code is *our*
  code, so every rule under "Code conventions" applies to it, including the current C# language
  version (C# 14) wherever that says the same thing more plainly. Do not restate those rules
  here or anywhere else: one stale copy of them is how this guide spent years asking for a brace
  style the code had never used. A conversion that still reads like C, or like a decompiler's
  output, is not finished.

Either way, record where it came from — a `THIRD_PARTY_NOTICES.md` in the package, or a
`THIRD-PARTY-NOTICE.<Name>.txt` beside the code. Attribution is a licence term, not a courtesy.

**2 — Licence-incompatible source: use it, but not its code.** GPL where we ship LGPL, anything
proprietary, anything with no licence at all. Read it and *build material from it*: a written
specification, a set of test cases, and a third-party oracle you can run to produce expected output.
Then implement from that derived material. Do not paste it, do not transliterate it line by line,
and do not carry its file layout or its identifier names across — that is still the same copy.

**A specification states the format and nothing else.** Layouts, constants, behaviour and what is not
verified yet belong in it. Disassembly, program addresses, names of analysis tools and any account of
how the knowledge was gained do not. Licence notices of converted code stay.

**Constants are not expression.** Tables, S-boxes, magic numbers, CRC polynomials, Huffman code
tables, quantisation matrices, window and filter coefficients: copy them exactly, from whichever
source is authoritative, on every rung of this ladder. A re-derived S-box is simply a wrong S-box,
and a table somebody worked out for themselves is the defect that nothing catches until real files
arrive. Where a value is arbitrary-but-agreed, matching it *is* the specification.

**3 — Original reference material.** The specification, the standard (RFC, ITU-T, ISO, ECMA), the
academic paper, the vendor's own documentation, the format author's write-up. Prefer the normative
text over anybody's description of it; where the two disagree, the normative text wins and the
disagreement is worth a comment.

**4 — Other trusted sources.** Reverse-engineering write-ups, articles and blog posts by named
people with a track record, and long-lived project wikis that cite their evidence.

**5 — Untrusted material, by agreement only.** Forum answers, unattributed gists, wiki edits with no
provenance. Only when nothing above exists, and only where several *independent* sources agree —
majority vote, discounting the ones that plainly copied each other. Treat the result as a hypothesis
and mark it as one in the code.

Whatever rung you land on, the finished implementation is judged the same way: it must agree with an
oracle or with real files, not merely compile and look plausible. When a licence-incompatible
implementation was your oracle, keep the comparison as a test wherever it can run, and where it
cannot, commit the captured expected output with a note saying what produced it.

## Code conventions

- Latest C# features (records, pattern matching, primary ctors, spans);
  pure managed code — no native dependencies in the format libraries.
- Per-package folders with their own project files — untouched packages keep
  their version so `--skip-duplicate` re-uses the published artifact.
- Encoder/optimizer changes must never regress output size or speed without
  a stated reason; golden/regression tests guard the formats.

## README & repo conventions

- Standard frame: title → badges → one-line `>` blockquote; fixed emoji
  mapping for the standard sections (`## 🚀 CLI usage`,
  `## 🛠️ Build / test / run`, `## ❤️ Support`, `## 📜 License`).
- Package READMEs follow the house template,
  [`package-readme/TEMPLATE.md`](https://github.com/Hawkynt/RepositoryTemplate/blob/main/package-readme/TEMPLATE.md)
  in that same repo: common headings stay in one order, use the standard emoji
  vocabulary, and represent format/capability support with tables rather than
  prose. Every link in a package README must be an ABSOLUTE URL — nuget.org
  renders the file outside the repository and cannot follow a relative one.
- Keep documents short enough to read: one subject per file, the answer first. What was measured for one
  video codec or container goes into its own file under `Hawkynt.FileFormats.Video/notes/`, linked from
  the index in `codec-notes.md`; never into the overview itself.
- Show a pipeline, a decision or a file layout as a mermaid diagram, with a sentence or two beside it,
  instead of describing it in paragraphs.
- Format names in support tables should link to a useful overview; put the
  normative specification, original paper, or author's/project website in a
  separate Reference column whenever one exists.
- License is LGPL-3.0-or-later; the `## ❤️ Support` section and
  `.github/FUNDING.yml` stay intact.
