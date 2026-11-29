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
> from the SDK) changes a device's live configuration.

*To fathom* — to measure the depth of, and to understand.

A device is a channel you read by name. An environment is one tree — scopes, targets and variable branches — that
you read at any depth with one verb, watch as one stream, and describe as one configuration. Manager and agent live
in one engine, so every example in this repository runs on loopback with no hardware.

**Documentation:** <https://schroeder247.github.io/fathom/>

## Install

Every [release](https://github.com/schroeder247/fathom/releases) carries the PowerShell module
(`Fathom-<version>.zip`, PowerShell 7.6+), the self-contained `fathom` CLI for macOS, Linux and Windows
(`fathom-<version>-<rid>.tar.gz`, `.zip` on Windows), the NuGet packages and `SHA256SUMS.txt`. Fathom is not on
nuget.org or the PowerShell Gallery yet.

The current alpha is **0.1.0-alpha.6** (alphas are marked as pre-releases, so name the tag). Download in a browser
from the [release page](https://github.com/schroeder247/fathom/releases/tag/v0.1.0-alpha.6) — for example
[the module](https://github.com/schroeder247/fathom/releases/download/v0.1.0-alpha.6/Fathom-0.1.0-alpha.6.zip) or
[the Linux x64 CLI](https://github.com/schroeder247/fathom/releases/download/v0.1.0-alpha.6/fathom-0.1.0-alpha.6-linux-x64.tar.gz) —
or with the GitHub CLI, which needs no sign-in for a public repository:

```bash
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'Fathom-*.zip'                # the PowerShell module
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'fathom-*-linux-x64.tar.gz'   # or osx-arm64, osx-x64, linux-arm64, win-x64 (.zip)
gh release download v0.1.0-alpha.6 --repo schroeder247/fathom --pattern 'SHA256SUMS.txt'
```

[Install](https://schroeder247.github.io/fathom/articles/get-started/install.html) has the full steps: unpacking the
module onto `$env:PSModulePath`, the CLI, the packages as a local NuGet source, checksums, and building from source.

## The shortest examples

**C#** — a device on loopback, so this runs anywhere:

```csharp
using System.Net;
using Fathom;
using Fathom.Mibs;

// A device on loopback, so this runs anywhere: its system group, as the record SNMPv2-MIB says it is.
await using ISnmpListener device = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1", SysLocation = "rack 4" })
    .Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");

// The configuration: one environment, one site, one target, one word about cadence. The same words in YAML are the same tree.
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab.WithInterval(TimeSpan.FromSeconds(5))
        .Scope("dc-a", site => site.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public"))));

using FathomContext context = FathomContext.From(configuration);

// Typed: the handle names the object and its instance, and the value arrives as what the MIB says it is.
string name = await context.Environments["lab"]["dc-a"]["core-1"].GetValueAsync(SnmpV2Mib.SysName);
Console.WriteLine(name);                                                // prints: core-1

// Across a site, one typed answer per target, by name.
IReadOnlyDictionary<string, string> locations = await context.Environments["lab"]["dc-a"].GetValueAsync(SnmpV2Mib.SysLocation);
Console.WriteLine(locations["core-1"]);                                 // prints: rack 4
```


**PowerShell** — point the session at a configuration, then read by name:

```powershell
Import-Module -Name Fathom
Set-FathomContext -Path ./samples/Lab/lab.yaml
Get-SnmpValue -Target core-1 -Object sysName.0, sysUpTime.0
```

**CLI** — an address, or with `--config` a name from the configuration:

```bash
fathom get 127.0.0.1:1161 sysName.0 --community public
fathom get core-1 sysName.0 --config samples/Lab/lab.yaml
```

The PowerShell and CLI examples read the repository's lab (`dotnet run --project samples/Lab`), two switches served on
loopback. Strings are for the places a person types — a YAML configuration, the PowerShell prompt, the CLI; they name
the same objects (`sysName.0`, `ifTable`) and resolve through the same MIB, and in C# the generated types say it once.

## What it is

- **One tree, one verb.** `SnmpEnvironments` (the context's root) → `SnmpEnvironment` → a site (`SnmpScope`, one
  level, optional) → `SnmpTargetNode` → `SnmpVariableScope`, indexed as a path:
  `context.Environments["lab"]["dc-a"]["core-1"]`, with `Targets["core-1"]` reaching a target wherever it sits. Every node reads (`GetAsync`, `WalkAsync`, `ReadAsync`,
  `SnapshotAsync`, `TableAsync`) and watches (`Observe`). Samples come up merged and stamped with the
  environment, scope and target they came from.
- **The configuration is the tree.** `FathomConfiguration` is one options graph: the fluent verbs write it,
  `fathom.yaml` or `appsettings.json` binds it, `FathomContext.From(...)` or `AddSnmp()` composes it, and a
  change to the configuration re-composes only what changed while the readers stay attached.
- **Three layers, three questions.** `Environments` is the tree: an address space and how it is reached —
  `Community`, `User`, `Timeout`, `Retries` cascade down, nearest wins. `Watches` is the ask: what to
  collect and how often, in force wherever assigned or wherever its `Where` selects. `Policies` is
  enforcement: *if the device is this, then this must hold*, over whatever the row said, the nearest
  assignment speaking last.
- **Streams, not callbacks.** A monitor is `IAsyncEnumerable<SnmpVariableSample>`; a query over it is LINQ;
  the data plane (`SnmpDataPlane`) is the one shared poll every consumer plugs into, with `Where(string)`
  for rules written as text.
- **Discovery.** A scope may `Discover` a service: the `Services:` section of configuration, DNS SRV, a host
  name, or a network in CIDR notation, followed as the source changes.
- **Telemetry at every layer.** `context.Status` folds every poll's state; one meter (`Fathom.Core`), one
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
| `src/Fathom.Asn`, `src/Fathom.Wire` | the wire: BER over spans; `Oid`, `SnmpValue`, `Varbind`, `Pdu`, the v1/v2c and v3 codecs, USM, `SnmpTarget` |
| `src/Fathom.Core` | the tree, the configuration, the exchange, the MIB corpus, discovery, resilience, telemetry, agents (with VACM) and receivers |
| `src/Fathom.Templates` | `ZabbixTemplateExporter`, `PrometheusTemplateExporter` |
| `src/Fathom.Store` | `SnmpSampleStore`: a sample stream kept in any EF Core database |
| `src/Fathom.PowerShell` | the cmdlets |
| `src/Fathom.Cli` | the command line |
| `src/Fathom.Ldap` | the estate from an LDAP directory (AD LDS, Active Directory, OpenLDAP): the OU tree is the environment tree, attributes are the words, groups are the assignments, and USM identities come from the directory |
| `src/Fathom.Analysis` | spikes and change points over the plane with ML.NET, and the `spikes` sink |
| `src/Fathom.AspNetCore` | `MapFathom()`: the control plane and the data plane as minimal API endpoints, where the configuration's `Api` says |
| `src/Fathom.Configuration.Generator`, `src/Fathom.Mib.Generator` | the source generators behind the configuration and MIBs as types (`[MibModule("IF-MIB")]`; the standard modules ship typed in `Fathom.Mibs`) |
| `samples/` | `Tour`, `Cookbook`, `Configured`, `Service` — each runs with `dotnet run`; its README pairs the code with the output of a run. `Snippets` is the documentation site's C#, compiled: every example on a page is a region there |
| `tests/` | one project per module; `Fathom.Integration.Tests` holds the agent contract (in-process twins every push, real net-snmp nightly) and the lab facts against Zabbix and snmp_exporter (`compose.yaml`, profile `lab`) |

## Build and test

You need the .NET 10 SDK that [`global.json`](global.json) pins (and PowerShell 7.6+ for the module's tests):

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

[Mozilla Public License 2.0](LICENSE) — every source file carries the SPDX header.

Fathom is provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors are not
liable for any outage, data loss or misconfiguration that results from using it.
