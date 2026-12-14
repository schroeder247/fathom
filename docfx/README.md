<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# The documentation site

DocFX. The articles are hand-written; the API reference is generated from the built assemblies and their XML
doc comments; the C# examples are copied from programs in `samples/` that build with the solution. The binding
contract for all of it — site map, vocabulary, page rules, the example rule — is `docs/DOCS-PLAN.md` in the
repository. Read that before adding or moving a page; this file is about building the site.

## Build it

From the repository root:

```bash
dotnet tool install --global docfx --version 2.78.5    # the version .github/workflows/docs.yml pins
export PATH="$PATH:$HOME/.dotnet/tools"

dotnet restore Fathom.slnx
dotnet build Fathom.slnx --configuration Release      # the API reference reads these assemblies
docfx docfx/docfx.json                                # metadata + build → docfx/_site
docfx docfx/docfx.json --serve                        # the same, then http://localhost:8080
```

The Release build comes first because `docfx.json` reads the API reference from
`src/*/bin/Release/net10.0`: the built assemblies hold the types the MIB source generator writes, which docfx's
own compilation never runs. `.github/workflows/docs.yml` does exactly this on every push and pull request
(restore, Release build, `docfx docfx/docfx.json`) and publishes the site to GitHub Pages from `main`. It passes
DocFX no `--warningsAsErrors`, so it proves the docset renders, not that every link resolves.

Both `docfx/api/*.yml` and `docfx/_site/` are generated and git-ignored.

## Layout

```text
docfx/
  index.md                  the landing page: what Fathom is, one short example, where to go
  toc.yml                   top-level navigation (Articles · PowerShell · API reference)
  api/                      GENERATED — do not edit
  articles/
    toc.yml                 THE MAP — every article is listed here, and only written ones
    overview.md             the three surfaces (SDK / PowerShell / CLI), the packages, the vocabulary table
    get-started/            install · quickstart: C# · quickstart: PowerShell · quickstart: the CLI
    tutorial/               "Build a monitored environment": index + steps 01–09 over ONE running example
    concepts/               the model · the MIB and names · channels and decorators · watching ·
                            composition · components · streams and queries · where a fact is said · security
    how-to/                 one task per page, no theory, links to the concept; cli.md is the CLI reference
    powershell/             the numbered learning path, 00 (a lab agent) to 13 (the drive), and its cookbook
    reference/              the fluent surface · the feature catalog · the configuration file · errors ·
                            diagnostics · roadmap · architecture and conventions (the site's own
                            pages), coverage and RFC conformance (rendered from docs/)
    cookbook.md             recipes, first rungs first, every one a region of samples/Cookbook/Program.cs
  powershell/               platyPS cmdlet pages: one per cmdlet, Fathom.md (the module), about_Fathom.md
```

`articles/reference/coverage.md` and `rfc-conformance.md` are rendered from `docs/COVERAGE.md` and
`docs/RFC-CONFORMANCE.md` by `MirroredPageTests`, each headed "Generated from docs/…": edit the file in `docs/` and
re-render with `FATHOM_WRITE_PAGES=1`; the test fails while a copy is behind. `architecture.md` and
`conventions.md` are the site's own pages — the map of the design and the conventions as a reader meets them — and
not copies of their namesakes in `docs/`, which are the source map and the binding contract.

## The rule this site is built on

**An example is the usage, not the scaffolding.** A C# example is a `#region` of a program in `samples/` that
builds with the solution, shown on the page under `<!-- snippet: name -->`; `SnippetTests` fails while a page's
fence differs from its region, and `FATHOM_WRITE_SNIPPETS=1` writes the fences from the regions, so a renamed member
breaks the program and the program's fix reaches the page. Every cookbook recipe is a region of
`samples/Cookbook/Program.cs`, named for the recipe, holding only what a caller would write — the program's own
helpers (`Recipe`, `Print`) stay outside it. An example's output is copied from a run of that program, never
typed. `docs/DOCS-PLAN.md` §4 has the rules.

**A PowerShell page is run.** The PowerShell learning path and the cmdlet pages carry their output in
```` ```Output ```` blocks that `DocumentationExampleTests` checks against a run, so never edit one by hand. After editing anything under
`docfx/powershell/`, run `pwsh -NoProfile -File tools/build-help.ps1`: the cmdlet pages are the module's
`Get-Help`, compiled into `src/Fathom.Snmp.PowerShell/en-US`.

## What the tests check

- `DocumentationExampleTests` (`tests/Fathom.Snmp.PowerShell.Tests`) runs every opted-in PowerShell page against the
  lab and fails on output that drifted, on a page-rule violation (`docs/DOCS-PLAN.md` §5), and on a PowerShell
  page or cmdlet page that does not opt in.
- `HelpTests` (`tests/Fathom.Snmp.PowerShell.Tests`) fails while the help `tools/build-help.ps1` committed differs
  from `docfx/powershell`.
- `DocumentationClaimsTests` (`tests/Fathom.Snmp.Core.Tests`) fails on a test a page claims as evidence ("verified
  by", "pinned by", …) that no test file names, and on a `src/…` or `tests/…` `file.cs:line` citation that does
  not resolve.

Nothing checks the C# examples against their programs, dead links, TOC coverage or YAML style; those are
review's. `articles/reference/feature-catalog.md` is the completeness ledger — every public entry verb and
every cmdlet appears in it with the page that teaches it — and it is kept by hand.
