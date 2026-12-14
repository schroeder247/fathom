<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Fathom

[![CI](https://github.com/schroeder247/fathom/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/schroeder247/fathom/actions/workflows/ci.yml)
[![Docs](https://github.com/schroeder247/fathom/actions/workflows/docs.yml/badge.svg?branch=main)](https://github.com/schroeder247/fathom/actions/workflows/docs.yml)
[![Release](https://img.shields.io/github/v/release/schroeder247/fathom?include_prereleases&sort=semver)](https://github.com/schroeder247/fathom/releases)
[![License: MPL-2.0](https://img.shields.io/badge/license-MPL--2.0-blue.svg)](LICENSE)

**An enterprise SNMP SDK for .NET: the network as ordinary C#** — with a PowerShell module and a command line
(`fathom`) built on the same engine.

> **Status: alpha — expect breaking changes.** Fathom is open source under the
> [Mozilla Public License 2.0](LICENSE), provided **as is**, without warranty of any kind; **use it at your own
> risk.** Try it against a lab agent before you point it at production devices — a write (`Set-SnmpValue`, a SET
> from the SDK) changes a device's live configuration. Fathom is an independent project, not affiliated with, endorsed
> by or sponsored by Zabbix LLC, the Net-SNMP project or any vendor whose devices or software it works with.

*To fathom* — to measure the depth of, and to understand.

A device is a channel you read by name. An environment is one tree — scopes, targets and variable branches — that
you read at any depth with one verb, watch as one stream, and describe as one configuration. Manager and agent live
in one engine, so every example in this repository runs on loopback with no hardware.

**Documentation:** <https://schroeder247.github.io/fathom/>

## Install

Every [release](https://github.com/schroeder247/fathom/releases) installs the way each platform installs software:

- **Windows:** an MSI (x64, arm64).
- **macOS:** a `.pkg` (Apple silicon, Intel).
- **Linux:** deb, rpm and Arch packages (x64, arm64), and a `PKGBUILD`.
- **Anywhere:** a bundle with an install script, for a system-wide or per-user install; a .NET tool
  (`Fathom.Snmp.Cli`); and Homebrew, Scoop and winget manifests.

Each installs the `fathom` command line, the PowerShell module (PowerShell 7.6+) and, if you ask, the SDK's NuGet
packages as a local package source. The bare files are there too: the module (`Fathom.Snmp-<version>.zip`), the
self-contained CLI per platform (`fathom-snmp-<version>-<rid>.tar.gz`, `.zip` on Windows), the NuGet packages, and
`SHA256SUMS.txt`. The installers are unsigned for now. Fathom is not on nuget.org or the PowerShell Gallery yet.

The current alpha is **0.1.0-alpha.6** (alphas are marked as pre-releases, so name the tag). It predates the
installers and the `Fathom.Snmp` names, so its files are the module (`Fathom-<version>.zip`), the CLI
(`fathom-<version>-<rid>.tar.gz`) and the NuGet packages (`Fathom.Core` and the rest). Download in a browser
from the [release page](https://github.com/schroeder247/fathom/releases/tag/v0.1.0-alpha.6) — for example
[the module](https://github.com/schroeder247/fathom/releases/download/v0.1.0-alpha.6/Fathom-0.1.0-alpha.6.zip) or
[the Linux x64 CLI](https://github.com/schroeder247/fathom/releases/download/v0.1.0-alpha.6/fathom-0.1.0-alpha.6-linux-x64.tar.gz) —
or with the GitHub CLI, which needs no sign-in for a public repository:

```bash
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'Fathom-*.zip'                # the PowerShell module
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'fathom-*-linux-x64.tar.gz'   # or osx-arm64, osx-x64, linux-arm64, win-x64 (.zip)
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'SHA256SUMS.txt'
```

[Install](https://schroeder247.github.io/fathom/articles/get-started/install.html) has the full steps for each
platform: the installers and where they put things, silent installs, the bundle, the .NET tool, checksums, and
building from source.

## Quickstart: one configuration, three faces

<!-- examples: run against samples/Lab by DocumentationExampleTests -->

The C# SDK, the PowerShell module and the `fathom` CLI are three faces of one engine, and they read one configuration:
a `fathom.yaml`, or the same words in code. Every step below runs against the repository's lab, two switches served on
loopback, so start it first, from a clone, with the .NET 11 SDK:

```bash
dotnet run --project samples/Lab
```

The lab's configuration, [`samples/Lab/lab.yaml`](samples/Lab/lab.yaml): one environment, the words its targets share,
one site, two switches.

<!-- configuration: readme-code-first -->
```yaml
Fathom:
  Environments:
    lab:
      Community: public          # said once: every target beneath inherits it
      Timeout: 00:00:02
      Retries: 1
      Scopes:
        dc-a:
          Targets:
            - Name: core-1
              Address: 127.0.0.1:1161
            - Name: core-2
              Address: 127.0.0.1:1162
```

### C#

From the file. `AddYamlFile` is the [`Fathom.Snmp.Configuration`](src/Fathom.Snmp.Configuration) package, read as JSON is read, so a JSON document
is a valid file too (`using Fathom;` and `using Microsoft.Extensions.Configuration;`):

<!-- snippet: readme-from-the-file -->
```csharp
IConfiguration file = new ConfigurationBuilder().AddYamlFile(Path.GetFullPath("samples/Lab/lab.yaml")).Build();
await using FathomContext context = FathomContext.From(file);

SnmpVariableSet system = await context.Environments.Targets["core-1"].ReadAsync(["sysName", "sysUpTime"]);
Console.WriteLine($"{system.Get<string>("sysName")} up {system.Get<TimeSpan>("sysUpTime")}");
```

Output:

```text
core-1 up 3.04:05:06
```

Or code first, with no file. This is the same configuration, word for word, and a test holds the two to one graph:

<!-- snippet: readme-code-first -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab.WithCommunity("public").WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1)
        .Scope("dc-a", site => site
            .Target("core-1", "127.0.0.1:1161")
            .Target("core-2", "127.0.0.1:1162")));
```

`FathomContext.From(configuration)` makes the same context, and the read above is unchanged.

### PowerShell

<!-- not run: the build already imported the module into the runspace the examples run in -->
```powershell
Import-Module -Name Fathom.Snmp
```

From the file:

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
Get-SnmpValue -Target core-1 -Object sysName, sysUpTime
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             sysUpTimeInstance            3.04:05:06.00
```

Or with the cmdlets, and no file:

```powershell
$configuration = New-FathomConfiguration | Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-1 -Address 127.0.0.1:1161 | Out-Null
Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a -Name core-2 -Address 127.0.0.1:1162 | Out-Null
Set-FathomContext -Properties $configuration
Get-SnmpValue -Target core-1 -Object sysName, sysUpTime
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             sysUpTimeInstance            3.04:05:06.00
```

What the cmdlets built is the file's configuration, and `Export-FathomConfiguration` writes it back, with the community
withheld: a secret never leaves in an exported file.

```powershell
Export-FathomConfiguration -Path ./fathom.yaml -Configuration $configuration
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:02
      Retries: 1
      Community: '***'
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
```

### CLI

A target's name or a scope's path from the file, or an address and its words with no file:

```bash
fathom get core-1 sysName sysUpTime --config samples/Lab/lab.yaml
fathom get lab/dc-a sysLocation --config samples/Lab/lab.yaml
fathom get 127.0.0.1:1161 sysName sysUpTime --community public
```

Output (a scope's targets answer together, in whatever order they reply):

```text
core-1	sysName.0 = core-1
core-1	sysUpTimeInstance = 3.04:05:06
core-2	sysLocation.0 = dc-a, rack 5
core-1	sysLocation.0 = dc-a, rack 4
sysName.0 = core-1
sysUpTimeInstance = 3.04:05:06
```

### What one file gives you

- **Every face reads it.** The same `fathom.yaml` drives the SDK, the module, the CLI and a service host.
- **Any source, layered.** In a host the same keys also come from `appsettings.json`, environment variables
  (`Fathom__Environments__lab__Timeout=00:00:05`), a mounted secret or the command line, and the last source to say a
  key wins it: [what is in force, and who said it](docfx/articles/reference/config-file.md#what-is-in-force-and-who-said-it).
- **Said once, inherited.** `Community`, `Timeout` and `Retries` said at the environment reach every target; the nearest
  level that speaks wins, and `context.GetEffectiveSettings("core-1")` says which level that was.
- **A typo names itself.** Binding is strict: `Intervl: 5s` stops the start, naming the key, rather than being ignored.
- **The tree follows the file.** With `reloadOnChange: true`, a save recomposes only what changed, and readers stay
  attached.
- **Names, not instances.** `sysName` reads its one instance; `ifTable` reads every row.

## What it is

- **One tree, one verb.** `FathomEnvironments` (the context's root) → `FathomEnvironment` → a site (`FathomScope`, one
  level, optional) → `FathomTargetNode` → `SnmpVariableScope`, indexed as a path:
  `context.Environments["lab"]["dc-a"]["core-1"]`, with `Targets["core-1"]` reaching a target wherever it sits. Every node reads (`GetAsync`, `WalkAsync`, `ReadAsync`,
  `SnapshotAsync`, `TableAsync`) and watches (`Observe`). Samples come up merged and stamped with the
  environment, scope and target they came from.
- **The configuration is the tree.** `FathomConfiguration` is one options graph: the fluent verbs write it,
  `fathom.yaml` or `appsettings.json` binds it, `FathomContext.From(...)` or `AddFathom()` composes it, and a
  change to the configuration re-composes only what changed while the readers stay attached.
- **Three layers, three questions.** `Environments` is the tree: an address space and how it is reached —
  `Community`, `User`, `Timeout`, `Retries` cascade down, nearest wins. `Watches` is the ask: what to
  collect and how often, in force wherever assigned or wherever its `Where` selects. `Policies` is
  enforcement: *if the device is this, then this must hold*, over whatever the row said, the nearest
  assignment speaking last.
- **Streams, not callbacks.** A monitor is `IAsyncEnumerable<SnmpVariableSample>`; a query over it is LINQ;
  the data plane (`FathomDataPlane`) is the one shared poll every consumer plugs into, with `Where(string)`
  for rules written as text.
- **Discovery.** A scope may `Discover` a service: the `Services:` section of configuration, a host
  name, or a network in CIDR notation, followed as the source changes.
- **Telemetry at every layer.** `context.Status` folds every poll's state; one meter (`Fathom.Snmp.Core`), one
  `ActivitySource`, one health check (`fathom`); `Logging.Buffer` holds the wire trace until a poll fails.
- **The other side.** `SnmpVariableSet.Serve(...)` is an agent; a plane's `Serve()` is a twin per target; the
  receiver acknowledges informs; a community can be the source network's.

## Where to start

| Face | Start |
| --- | --- |
| C# | [Quickstart](docfx/articles/get-started/quickstart.md), then the [tutorial](docfx/articles/tutorial/index.md) |
| PowerShell | [Quickstart](docfx/articles/get-started/quickstart-powershell.md), then the [learning path](docfx/articles/powershell/index.md) — `Set-FathomContext`, `Get-SnmpValue`, `Invoke-SnmpWalk`, `Get-SnmpTable`, `Test-SnmpTarget`, `Export-SnmpTemplate` |
| CLI | [Quickstart](docfx/articles/get-started/quickstart-cli.md), then [every verb](docfx/articles/how-to/cli.md) |
| A service | [`samples/Service`](samples/Service) and [Run as a service](docfx/articles/how-to/run-as-a-service.md) |

## The repository

| Project | What it holds |
| --- | --- |
| `src/Fathom.Snmp.Asn`, `src/Fathom.Snmp.Wire` | the wire: BER over spans; `Oid`, `SnmpValue`, `Varbind`, `Pdu`, the v1/v2c and v3 codecs, USM, `SnmpTarget` |
| `src/Fathom.Snmp.Core` | the tree, the configuration, the exchange, the MIB corpus, discovery, resilience, telemetry, agents (with VACM) and receivers |
| `src/Fathom.Snmp.Configuration` | `AddYamlFile`: YAML as a configuration source for any host, JSON-compliant — the one provider the CLI, the module and the samples read `fathom.yaml` through |
| `src/Fathom.Snmp.Templates` | `ZabbixTemplateExporter`, `PrometheusTemplateExporter` |
| `src/Fathom.Snmp.Store` | `FathomSampleStore`: a sample stream kept in any EF Core database |
| `src/Fathom.Snmp.PowerShell` | the cmdlets |
| `src/Fathom.Snmp.Cli` | the command line |
| `src/Fathom.Snmp.Ldap` | the estate from an LDAP directory (AD LDS, Active Directory, OpenLDAP): the OU tree is the environment tree, attributes are the words, groups are the assignments, and USM identities come from the directory |
| `src/Fathom.Snmp.AgentX` | AgentX (RFC 2741): an agent as the master snmpd's subagents register with, and an agent served into another master as a subagent; the AgentX MIB (RFC 2742) |
| `src/Fathom.Snmp.Analysis` | spikes and change points over the plane with ML.NET, and the `spikes` sink |
| `src/Fathom.Snmp.AspNetCore` | `MapFathom()`: the control plane and the data plane as minimal API endpoints, where the configuration's `Api` says |
| `src/Fathom.Snmp.Configuration.Generator`, `src/Fathom.Snmp.Mib.Generator` | the source generators behind the configuration and MIBs as types (`[MibModule("IF-MIB")]`; the standard modules ship typed in `Fathom.Mibs`) |
| `samples/` | `Tour`, `Cookbook`, `Configured`, `Service` — each runs with `dotnet run`; its README pairs the code with the output of a run. `Snippets` is the documentation site's C#, compiled: every example on a page is a region there |
| `tests/` | one project per module; `Fathom.Snmp.Integration.Tests` holds the agent contract (in-process twins every push, real net-snmp nightly) and the lab facts against Zabbix and snmp_exporter (`compose.yaml`, profile `lab`) |

## Build and test

You need the .NET 11 SDK that [`global.json`](global.json) pins, which builds both release lines the libraries target
(.NET 10, the LTS, and .NET 11, the STS), the .NET 10 runtime for the LTS's test runs, and PowerShell 7.6+ for the
module's tests:

```bash
dotnet build Fathom.slnx -warnaserror
dotnet test --solution Fathom.slnx
dotnet format Fathom.slnx --verify-no-changes
dotnet run --project samples/Cookbook
```

The tests run on Microsoft.Testing.Platform; every test project pins its own minimum case count, so a deleted test is
a deliberate edit. [CONTRIBUTING.md](CONTRIBUTING.md) has the rest.

## Project documents

- [CONTRIBUTING.md](CONTRIBUTING.md) — how to build, test and send a change.
- [SECURITY.md](SECURITY.md) — how to report a vulnerability (privately, never in a public issue).
- [CHANGELOG.md](CHANGELOG.md) — what changed in each release; [TROUBLESHOOTING.md](TROUBLESHOOTING.md) — symptom first.
- [`docs/CONVENTIONS.md`](docs/CONVENTIONS.md) and [`docs/PHILOSOPHY.md`](docs/PHILOSOPHY.md) — the design contract.
- [`docs/PHILOSOPHY-APPLIED.md`](docs/PHILOSOPHY-APPLIED.md) — every design decision, with the principle it applied.
- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) and [`docs/FEATURES.md`](docs/FEATURES.md) — what exists, each entry naming its test.
- [`docs/EVENT-IDS.md`](docs/EVENT-IDS.md) — every log event, generated from the attributes.

## License

[Mozilla Public License 2.0](LICENSE). Every file states its licence and copyright — in its header, or in
[`REUSE.toml`](REUSE.toml) when it cannot carry one — and [`reuse lint`](https://reuse.software/spec-3.3/) checks it;
`LICENSES/` holds every licence text. What Fathom ships of other people's work (MIB text, libraries, the .NET runtime)
is under their own licences, reproduced in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Fathom is provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors are not
liable for any outage, data loss or misconfiguration that results from using it (the
[LICENSE](LICENSE)'s sections 6 and 7 are the binding terms).

Fathom is an independent project, not affiliated with, endorsed by or sponsored by Zabbix LLC, the Net-SNMP project or
any vendor whose devices or software it works with. Zabbix is a registered trademark of Zabbix LLC. Other product names
are the trademarks of their owners and are used only to identify what Fathom works with.
