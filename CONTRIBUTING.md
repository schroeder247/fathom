<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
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

- The **.NET 11 SDK** that [`global.json`](global.json) pins (it also selects Microsoft.Testing.Platform as the
  test runner), and the **.NET 10 runtime** beside it. The libraries target the latest LTS and the latest STS
  (`FathomLts` and `FathomSts` in `Directory.Build.props`), so every library test runs twice, once on each; the
  command line, the module and the samples are built for the LTS alone. Without the .NET 10 runtime the LTS's runs roll
  forward to .NET 11 and test nothing the STS's do not. Nothing else needs to be checked out beside the repository.
  If `dotnet --version` fails inside the repository ("The application '--version' does not exist"), the
  `dotnet` first on your PATH is older than `global.json` asks for and cannot satisfy it; put the .NET 11 SDK first,
  e.g. `export PATH="$HOME/.dotnet:$PATH"` when it was installed with Microsoft's `dotnet-install` script.
- **PowerShell 7.6+** for the module and its tests (`tests/Fathom.Snmp.PowerShell.Tests`, the documentation examples).
- Optional: Docker or Podman, for the dev container and the lab (below).

### Or: the dev container

The repository is a [dev container](https://containers.dev): open it in VS Code ("Reopen in Container"), JetBrains
Gateway, GitHub Codespaces or the `devcontainer` CLI, and you get the pinned SDK, PowerShell 7.6 and net-snmp's tools
with nothing installed on your machine. It is the `workspace` service of [`compose.yaml`](compose.yaml), the same
container CI runs the lab in. Its builds go to `artifacts/linux`, so they never collide with a build on your host.
With Podman, `podman compose` needs a compose provider (`docker-compose` or `podman-compose`) on the PATH.

## The gate

Every commit keeps this green — the same steps CI runs:

```bash
dotnet build Fathom.slnx -warnaserror && dotnet test --solution Fathom.slnx && dotnet format Fathom.slnx --verify-no-changes
pipx run --spec reuse==6.3.0 reuse lint
```

- `-warnaserror` covers analyzer and MSBuild diagnostics too; a clean build has zero warnings.
- Every test project pins its own case count (`--minimum-expected-tests` in its `.csproj`), equal to the number of
  tests it runs on the platform that runs fewest: a skipped test does not count, and CI runs Linux, macOS and
  Windows. Adding or deleting a test means updating that number in the same commit — a deleted test is a
  deliberate edit, never a silent shrink.
- New behaviour comes with tests. The suite runs against agents Fathom serves on loopback, so no hardware is needed.

## Releasing

A release is a tag. Its workflow (`.github/workflows/release.yml`) tests, runs the lab, builds every package and installs
each on its own platform (`packages.yml`), then publishes. To cut one:

1. Set the version in `Directory.Build.props` (`VersionPrefix`, `VersionSuffix`) and the module's `Prerelease` in
   `src/Fathom.Snmp.PowerShell/Fathom.Snmp.psd1`.
2. Rename `# Unreleased` in `CHANGELOG.md` to `# Fathom <version>`. The release's notes are that section, and a tag
   without one is refused.
3. Tag `v<version>` and push the tag. A version with a pre-release part is published as a pre-release.

What it publishes, and what each channel needs:

| Channel | What | Needs |
| --- | --- | --- |
| GitHub Release | every file, `SHA256SUMS.txt`, and a provenance attestation per file | nothing |
| GitHub Packages | the NuGet packages and the .NET tool; the container image `ghcr.io/schroeder247/fathom-snmp` | nothing |
| nuget.org | the NuGet packages and the .NET tool | secret `NUGET_API_KEY` |
| PowerShell Gallery | the module | secret `PSGALLERY_API_KEY` |
| Homebrew, Scoop | the formula to `schroeder247/homebrew-fathom-snmp`, the manifest to `schroeder247/scoop-fathom-snmp` | both repositories, and secret `PACKAGE_MANAGERS_TOKEN` (contents: write on them) |
| winget | a pull request to `microsoft/winget-pkgs`, stable releases only | secret `WINGET_TOKEN` (`public_repo`) |
| AUR | `fathom-snmp-bin`'s PKGBUILD and .SRCINFO | an AUR account with the package, and secret `AUR_SSH_PRIVATE_KEY` |

A channel without its secret is skipped with a notice, so a release never waits on one.

**A dependency's version is written once, in `Directory.Packages.props`** (NuGet central package management): a project
names the package and that file says which version. Packages come from nuget.org alone (`nuget.config` clears every other
source; list a machine's own sources from outside the repository). `LangVersion` and `AnalysisLevel` are pinned in `Directory.Build.props` and move with the SDK, on purpose.

**The third-party notices are rendered, not written.** `THIRD-PARTY-NOTICES.md` (below its marker) and the deb's copyright
file, `installer/linux/copyright`, are rendered from what the command line and the module ship: each one's `*.deps.json`,
and each package's `.nuspec` and notice files. Adding or updating a dependency fails `ThirdPartyNoticesTests` until they
are rendered again, and it holds every installer's licence field, and every NuGet package's `PackageLicenseExpression`, to
the SPDX expression of what that installer installs or that package holds:

```bash
FATHOM_WRITE_NOTICES=1 dotnet test --project tests/Fathom.Snmp.Core.Tests
```

Review the diff. A licence no component was under before needs its text in `LICENSES/<SPDX id>.txt`, and the test names
it; the file's own SPDX tag then names it too, and the test holds the tag to what ships. The MIB text's section above
the marker is written by hand.

`LICENSES/` is the [REUSE](https://reuse.software/spec-3.3/) folder: the text of every licence a file in the repository
is under, and the texts the notices and the Arch packages are rendered from. The shipped components' copyright notices
are their own (each `.nuspec`'s `copyright`), printed beside them, so those texts carry none:

| File | Source |
| --- | --- |
| `MPL-2.0.txt` | `LICENSE`, unchanged |
| `Apache-2.0.txt` | <https://www.apache.org/licenses/LICENSE-2.0.txt>, unchanged |
| `BSD-3-Clause.txt` | [spdx/license-list-data@cc4fe1ac](https://github.com/spdx/license-list-data/blob/cc4fe1ac462bd3ad3c81a07234baf7d9541ee871/text/BSD-3-Clause.txt), without the copyright placeholder line |
| `MIT.txt` | [spdx/license-list-data@cc4fe1ac](https://github.com/spdx/license-list-data/blob/cc4fe1ac462bd3ad3c81a07234baf7d9541ee871/text/MIT.txt), without the title and the copyright placeholder line |
| `MIT-CMU.txt` | [spdx/license-list-data@cc4fe1ac](https://github.com/spdx/license-list-data/blob/cc4fe1ac462bd3ad3c81a07234baf7d9541ee871/text/MIT-CMU.txt), without the copyright placeholder line and the optional first paragraph |
| `CC0-1.0.txt` | `reuse download CC0-1.0` (the SPDX list): the lab's IANA module, which IANA publishes under CC0 ([licensing terms](https://www.iana.org/help/licensing-terms)) |
| `LicenseRef-ISOC-Full-Copyright-Statement.txt` | RFC 3418 §9, unchanged: the terms of the lab's MIB modules from RFCs published before November 2008, which the IETF Trust's BSD grant does not cover |
| `LicenseRef-RFC-Unlimited-Distribution.txt` | RFC 1213's status: the only terms that RFC, which a test fixture excerpts, states |

Apache-2.0 and MPL-2.0 are in every Debian system's `/usr/share/common-licenses`, so the copyright file refers to those
rather than repeating them.

## Where a test belongs

Three tiers, sorted by what a test may touch, not by what it is about:

| Tier | May touch | Runs | Where |
|---|---|---|---|
| **Fast** | one process: fakes, `FakeTimeProvider`, no sleeps, no real clock | every push, Linux, Windows and macOS | most of every test project |
| **Loopback** | this machine only: in-process agents on 127.0.0.1, recorded data, golden files | every push, every OS (the same gate) | in-process twins; `tests/Fathom.Snmp.Templates.Tests/Golden` |
| **Lab** | the real systems: net-snmp agents, Zabbix, snmp_exporter | nightly, on demand, and before every release (Linux) | `tests/Fathom.Snmp.Integration.Tests`, `[LabFact]` |
| **Packages** | each platform's installers, built, installed, used and removed on that platform's runner | on demand, on a pull request that touches the packaging, and before every release (Windows, Linux, macOS) | `.github/workflows/packages.yml`, `installer/`, `tools/package-*.ps1` |

- **Behaviour goes in the fast tiers.** The lab proves one thing per boundary -- that a real agent, a real Zabbix,
  a real snmp_exporter agree with Fathom -- never a feature the fast tiers can test.
- **A twin is only as good as its contract.** `AgentContract` runs the same facts against the in-process twins in the
  gate and against net-snmp in the lab, so a twin that drifts from the real agent fails nightly. A fact about how
  the SDK treats an agent goes there, and gains both runs.
- **Wait for the event, never for a duration.** Drive time with `FakeTimeProvider`; where something real must
  happen, `Eventually.TrueAsync` (`tests/Shared`) waits for it by elapsed time. A sleep followed by "it happened"
  asserts the machine was fast.
- **Flakes are hunted nightly.** The Repeat workflow runs the fast and loopback tiers five times on every OS and
  never retries a failure; a red night names the runs that failed and keeps their results.
- **Exporter output is pinned.** A change to what an exporter writes shows as a diff of `Golden/`; record a deliberate
  one with `FATHOM_GOLDEN_WRITE=1` and review it. The lab hands those same files to the real tools.

### Running the lab

```bash
docker compose --profile lab up -d --build
docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh
docker compose --profile lab down
```

`podman compose` takes the same arguments. The facts run inside the `workspace` container on the lab's network, so
the agents are reachable at their own addresses whatever the engine or OS. See
[`tests/Fathom.Snmp.Integration.Tests/lab/README.md`](tests/Fathom.Snmp.Integration.Tests/lab/README.md).

## Documentation

[`docs/DOCS-PLAN.md`](docs/DOCS-PLAN.md) is binding for every page under `docfx/` and for the README: the site map,
the vocabulary, and the page rules (every identifier defined on the page, simplest example first, every example
followed by its output). Read it before adding or moving a page.

**PowerShell examples are run, not trusted.** A page that carries
`<!-- examples: run against samples/Lab by DocumentationExampleTests -->` has every `powershell` block run in order
against the lab by `tests/Fathom.Snmp.PowerShell.Tests/DocumentationExampleTests.cs`, and the `Output` block under each
compared with what it printed. Outputs are generated, never typed:

```bash
FATHOM_DOCS_WRITE=1 dotnet test --project tests/Fathom.Snmp.PowerShell.Tests                                   # every page
FATHOM_DOCS_WRITE=1 FATHOM_DOCS_PAGE=Get-SnmpValue.md dotnet test --project tests/Fathom.Snmp.PowerShell.Tests # one page
```

Review the diff it leaves. A block the test cannot run (installing the module) carries `<!-- not run: why -->` on the
line above it.

**C# examples are compiled, not trusted.** A `csharp` fence on a page is headed `<!-- snippet: name -->` and is the
`#region name` of a program under `samples/` (the Cookbook's recipes in `samples/Cookbook`, every other page's in
`samples/Snippets`, one file per page), word for word. Change the region, never the page, and render:

```bash
FATHOM_WRITE_SNIPPETS=1 dotnet test --project tests/Fathom.Snmp.Core.Tests
```

`SnippetTests` fails on a fence that differs from its region, a marker that names no region, and a region no page
shows. The few fences that cannot be regions are listed, with the reason, in
[docs/DOCS-PLAN.md §4](docs/DOCS-PLAN.md).

**The cmdlet pages are the module's `Get-Help`.** After editing anything under `docfx/powershell/`, run
`./tools/build-help.ps1` (PowerShell 7.6+, with platyPS:
`Install-PSResource -Name Microsoft.PowerShell.PlatyPS -Version 1.0.3 -Scope CurrentUser`). It compiles the pages into
`src/Fathom.Snmp.PowerShell/en-US/`, which is committed; `HelpTests` fails while the shipped help disagrees with the pages.

**The site.** The API reference comes from the XML doc comments in `src/` (every public member is documented;
CS1591 is an error). To preview the site, install the DocFX version `.github/workflows/docs.yml` pins and run
`docfx docfx/docfx.json --serve` after a `dotnet restore Fathom.slnx`.

## Pull requests

- Branch from `main`; keep one change per pull request, with a description of what and why.
- Fill in the pull request template's conventions checklist.
- Make sure the gate passes locally; CI runs it again, and the Docs workflow builds the site.
- Match the surrounding code's style. Every new file carries the licence header the others have (MPL-2.0's Exhibit A
  and the SPDX tags); a file that cannot hold a comment is covered in [`REUSE.toml`](REUSE.toml), and `reuse lint`
  passes. A third party's file states that party's copyright and licence, never Fathom's.
- Update [CHANGELOG.md](CHANGELOG.md) for a user-visible change, and the documentation page that teaches it.

## Licensing

Fathom is licensed under the [Mozilla Public License 2.0](LICENSE). By submitting a contribution you agree that it
is licensed under the MPL-2.0, and that you have the right to submit it under that license.
