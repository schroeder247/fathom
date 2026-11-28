<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Contributing to Fathom

Thank you for helping. Fathom is an alpha: the public surface still changes between releases, so for anything
larger than a bug fix, **open an issue first** and describe what you want to change and why — it saves a rewrite.
Security problems never go in an issue; see [SECURITY.md](SECURITY.md).

## Read the conventions first

[`docs/CONVENTIONS.md`](docs/CONVENTIONS.md) is the design contract every change follows, and
[`docs/PHILOSOPHY.md`](docs/PHILOSOPHY.md) holds the five audits a design is reviewed against (Collection, Native,
Census, Vocabulary, Flow). [`docs/PHILOSOPHY-APPLIED.md`](docs/PHILOSOPHY-APPLIED.md) records every decision already
taken, with its reason — check it before re-opening one. In short:

- **Investigate what .NET already provides before writing a mechanism**; hand-rolling is the last resort, and then
  only a minimal adapter over a built-in interface.
- **Design around the SNMP protocol and express it in the most native C#** — batch into one PDU, GETBULK for
  tables, one shared UDP substrate.
- **Compose with decorators over interfaces and DI** (`Add{Feature}` extensions in the library's own root
  namespace), not bespoke frameworks.
- **SNMP vocabulary and the type's own noun** (`Varbind`, `SnmpVariableSet`, *target*, never *device*).

If something cannot be expressed within the conventions, say so in the issue before diverging.

## Prerequisites

- The **.NET 10 SDK** that [`global.json`](global.json) pins (it also selects Microsoft.Testing.Platform as the
  test runner). Nothing else needs to be checked out beside the repository.
  If `dotnet --version` fails inside the repository ("The application '--version' does not exist"), the
  `dotnet` first on your PATH is another major version (Homebrew's PowerShell formula, for one, installs .NET 11)
  and cannot satisfy `global.json`; put the .NET 10 SDK first, e.g. `export PATH="$HOME/.dotnet:$PATH"` when it
  was installed with Microsoft's `dotnet-install` script.
- **PowerShell 7.6+** for the module and its tests (`tests/Fathom.PowerShell.Tests`, the documentation examples).
- Optional: Podman or Docker for the lab suite (`tests/Fathom.Integration.Tests/lab/run-lab.sh` — real net-snmp
  agents and a real Zabbix). Those facts skip anywhere else.

## The gate

Every commit keeps this green — the same three steps CI runs:

```bash
dotnet build Fathom.slnx -warnaserror && dotnet test --solution Fathom.slnx && dotnet format Fathom.slnx --verify-no-changes
```

- `-warnaserror` covers analyzer and MSBuild diagnostics too; a clean build has zero warnings.
- Every test project pins its own case count (`--minimum-expected-tests` in its `.csproj`), equal to the number of
  tests it runs. Adding or deleting a test means updating that number in the same commit — a deleted test is a
  deliberate edit, never a silent shrink.
- New behaviour comes with tests. The suite runs against agents Fathom serves on loopback, so no hardware is needed.

## Documentation

[`docs/DOCS-PLAN.md`](docs/DOCS-PLAN.md) is binding for every page under `docfx/` and for the README: the site map,
the vocabulary, and the page rules (every identifier defined on the page, simplest example first, every example
followed by its output). Read it before adding or moving a page.

**PowerShell examples are run, not trusted.** A page that carries
`<!-- examples: run against samples/Lab by DocumentationExampleTests -->` has every `powershell` block run in order
against the lab by `tests/Fathom.PowerShell.Tests/DocumentationExampleTests.cs`, and the `Output` block under each
compared with what it printed. Outputs are generated, never typed:

```bash
FATHOM_DOCS_WRITE=1 dotnet test --project tests/Fathom.PowerShell.Tests                                   # every page
FATHOM_DOCS_WRITE=1 FATHOM_DOCS_PAGE=Get-SnmpValue.md dotnet test --project tests/Fathom.PowerShell.Tests # one page
```

Review the diff it leaves. A block the test cannot run (installing the module) carries `<!-- not run: why -->` on the
line above it.

**The cmdlet pages are the module's `Get-Help`.** After editing anything under `docfx/powershell/`, run
`./tools/build-help.ps1` (PowerShell 7.6+, with platyPS:
`Install-PSResource -Name Microsoft.PowerShell.PlatyPS -Version 1.0.3 -Scope CurrentUser`). It compiles the pages into
`src/Fathom.PowerShell/en-US/`, which is committed; `HelpTests` fails while the shipped help disagrees with the pages.

**The site.** The API reference comes from the XML doc comments in `src/` (every public member is documented;
CS1591 is an error). To preview the site, install the DocFX version `.github/workflows/docs.yml` pins and run
`docfx docfx/docfx.json --serve` after a `dotnet restore Fathom.slnx`.

## Pull requests

- Branch from `main`; keep one change per pull request, with a description of what and why.
- Fill in the pull request template's conventions checklist.
- Make sure the gate passes locally; CI runs it again, and the Docs workflow builds the site.
- Match the surrounding code's style. Every new source file carries the MPL-2.0 SPDX header the others have.
- Update [CHANGELOG.md](CHANGELOG.md) for a user-visible change, and the documentation page that teaches it.

## Licensing

Fathom is licensed under the [Mozilla Public License 2.0](LICENSE). By submitting a contribution you agree that it
is licensed under the MPL-2.0, and that you have the right to submit it under that license.
