# The documentation site

DocFX. The articles are hand-written; the API reference is generated from the built assemblies and their XML
doc comments; the C# examples are copied from programs in `samples/` that build with the solution. The binding
contract for all of it — site map, vocabulary, page rules, the example rule — is `design/DOCS-PLAN.md` in the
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
own compilation never runs. The PowerShell module expects the host to supply `System.Management.Automation`.
DocFX resolves that reference from the PowerShell test project's Release output, which already includes the
matching assembly for Linux. Keep the full solution build before the site build.
`.github/workflows/docs.yml` follows these steps on pull requests and pushes to `main`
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
    tutorial/               "Build a monitored environment": index + steps 01–10 over ONE running example
    concepts/               the model · the MIB and names · channels and decorators · watching ·
                            composition · components · streams and queries · where a fact is said · security
    how-to/                 one task per page, no theory, links to the concept; cli.md is the CLI reference
    powershell/             the numbered learning path, 00 (a lab agent) to 12 (build a configuration), and its cookbook
    reference/              the fluent surface · the feature catalog · the configuration file · MIBs as types ·
                            analysis · errors · diagnostics · RFC conformance (rendered from docs/)
    cookbook.md             recipes, first rungs first, every one a region of samples/Cookbook/Program.cs
  powershell/               platyPS cmdlet pages: one per cmdlet, Fathom.md (the module), about_Fathom.md
```

`articles/reference/rfc-conformance.md` is rendered from `docs/RFC-CONFORMANCE.md` by `MirroredPageTests`, headed
"Generated from docs/…": edit the file in `docs/` and re-render with `FATHOM_WRITE_PAGES=1`; the test fails while the
copy is behind. The architecture, the roadmap and the design conventions are not on this site: they are about the
project rather than how to use it, so they are wiki pages (`wiki/`). `images/fathom.svg` is the mark the site, the
README and the wiki share.

## The rule this site is built on

**An example is the usage, not the scaffolding.** A C# example is a `#region` of a program in `samples/` that
builds with the solution, shown on the page under `<!-- snippet: name -->`; `SnippetTests` fails while a page's
fence differs from its region, and `FATHOM_WRITE_SNIPPETS=1` writes the fences from the regions, so a renamed member
breaks the program and the program's fix reaches the page. Every cookbook recipe is a region of
`samples/Cookbook/Program.cs`, named for the recipe, holding only what a caller would write — the program's own
helpers (`Recipe`, `Print`) stay outside it. An example's output is copied from a run of that program, never
typed. `design/DOCS-PLAN.md` §4 has the rules.

**A PowerShell page is run.** The PowerShell learning path and the cmdlet pages carry their output in
```` ```Output ```` blocks that `DocumentationExampleTests` checks against a run, so never edit one by hand. After editing anything under
`docfx/powershell/`, run `pwsh -NoProfile -File tools/build-help.ps1`: the cmdlet pages are the module's
`Get-Help`, compiled into `src/Fathom.Snmp.PowerShell/en-US`.

## What the tests check

- `DocumentationExampleTests` (`tests/Fathom.Snmp.PowerShell.Tests`) runs every opted-in PowerShell page against the
  lab and fails on output that drifted, on a page-rule violation (`design/DOCS-PLAN.md` §5), and on a PowerShell
  page or cmdlet page that does not opt in.
- `HelpTests` (`tests/Fathom.Snmp.PowerShell.Tests`) fails while the help `tools/build-help.ps1` committed differs
  from `docfx/powershell`.
- `DocumentationClaimsTests` (`tests/Fathom.Snmp.Core.Tests`) fails on a test a page claims as evidence ("verified
  by", "pinned by", …) that no test file names, and on a `src/…` or `tests/…` `file.cs:line` citation that does
  not resolve.
- `SnippetTests` and `ConfigurationPairTests` (`tests/Fathom.Snmp.Core.Tests`) fail on a C# fence that differs from
  its region, and on a YAML fence that is not the config its paired C# builds.
- `MirroredPageTests` (`tests/Fathom.Snmp.Core.Tests`) fails while `rfc-conformance.md` is behind its source.

Nothing checks dead links, TOC coverage or YAML style; those are review's. `articles/reference/feature-catalog.md` is the completeness ledger — every public entry verb and
every cmdlet appears in it with the page that teaches it — and it is kept by hand.
