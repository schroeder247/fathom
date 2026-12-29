<p align="center"><img src="docfx/images/fathom.svg" alt="Fathom" width="96" height="96"></p>

# Fathom

[![CI](https://github.com/schroeder247/fathom/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/schroeder247/fathom/actions/workflows/ci.yml)
[![Docs](https://github.com/schroeder247/fathom/actions/workflows/docs.yml/badge.svg?branch=main)](https://github.com/schroeder247/fathom/actions/workflows/docs.yml)
[![Release](https://img.shields.io/github/v/release/schroeder247/fathom?include_prereleases&sort=semver)](https://github.com/schroeder247/fathom/releases)
[![License: MPL-2.0](https://img.shields.io/badge/license-MPL--2.0-1f2328.svg)](LICENSE)

**[Docs](https://schroeder247.github.io/fathom/)** · **[Wiki](https://github.com/schroeder247/fathom/wiki)** ·
**[Releases](https://github.com/schroeder247/fathom/releases)** · **[Changelog](CHANGELOG.md)**

**An SNMP SDK for .NET: the network as ordinary C#**, with a PowerShell module and a command line (`fathom`) built
on the same engine.

Your MIBs are your types: the standard ones ship compiled, and a vendor's `.mib` file
[in your project](https://schroeder247.github.io/fathom/articles/get-started/install.html#compile-your-mibs) becomes C# classes. The same `GetAsync`, `SetAsync` and `Watch` take them on one device's channel, a site, or a whole environment
described in one config. Manager and agent live in one
engine, so every example runs on loopback with no hardware.

> **Alpha: expect breaking changes.** Open source under the [Mozilla Public License 2.0](LICENSE), provided **as is**,
> without warranty; **use it at your own risk.** Try it against a lab agent first: a write changes a device's live
> config.

## Requirements

| | Needs |
| --- | --- |
| To run the SDK | .NET 10 (the LTS) or .NET 11; Windows, macOS or Linux, x64 or arm64. No .NET Framework |
| To build from source | the .NET 11 SDK, with the .NET 10 runtime beside it |
| PowerShell module | PowerShell 7.6 or later |
| The `fathom` command line | the self-contained bundle includes its runtime. Building from source requires the SDK. |

Fathom is an alpha and is not on nuget.org or the PowerShell Gallery yet: today you build it from this repository.
New to SNMP? [SNMP in five minutes](https://schroeder247.github.io/fathom/articles/get-started/snmp-primer.html) has the words.

## Quickstart

<!-- examples: run against samples/Lab by DocumentationExampleTests -->

Clone the repository and start its lab, two switches served on loopback. The lab holds its terminal, so run everything
after it in a second one:

```bash
dotnet run --project samples/Lab
```

The lab's config, [`samples/Lab/lab.yaml`](samples/Lab/lab.yaml), is the one file every face reads:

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
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
```

**C#**. In a second terminal at the repository root, create a sibling project. For the commands
below the checkout directory is named `fathom`.

```bash
cd ..
dotnet new console -n FirstRead
cd FirstRead
dotnet add reference ../fathom/src/Fathom.Snmp.Environment/Fathom.Snmp.Environment.csproj
dotnet add reference ../fathom/src/Fathom.Snmp.Configuration/Fathom.Snmp.Configuration.csproj
```

Replace `Program.cs` with both blocks below and run `dotnet run` from `FirstRead`. The
[C# quickstart](https://schroeder247.github.io/fathom/articles/get-started/quickstart.html)
also shows how to serve the device inside your program.

<!-- snippet: readme-usings -->
```csharp
using Fathom;
using Fathom.Mibs;
using Microsoft.Extensions.Configuration;
```

<!-- snippet: readme-from-the-file -->
```csharp
IConfiguration file = new ConfigurationBuilder().AddYamlFile(Path.GetFullPath("../fathom/samples/Lab/lab.yaml")).Build();
await using FathomHost fathom = FathomHost.From(file);

IFathomTargetNode core1 = fathom.Environments.Targets["core-1"];
string name = await core1.GetAsync(SnmpV2Mib.SysName);                                  // SNMPv2-MIB's sysName: a string
TimeSpan up = await core1.GetAsync(SnmpV2Mib.SysUpTime);
Console.WriteLine($"{name} up {up}");

foreach ((string device, var ports) in await fathom.Environments["lab"].GetAsync(IfMib.IfTable))   // the same verb, every device
    Console.WriteLine($"{device}: {ports[1].IfDescr} is {ports[1].IfOperStatus}");
```

```text
core-1 up 3.04:05:06
core-1: Gi1/0/1 is Up
core-2: Gi1/0/24 is Up
```

Or the same config in code, with no file; `FathomHost.From(config)` reads it the same way:

<!-- snippet: readme-code-first -->
```csharp
FathomConfig config = new FathomConfig()
    .Environment("lab", lab => lab.WithCommunity("public").WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1)
        .Scope("dc-a", site => site
            .Target("core-1", "127.0.0.1:1161")
            .Target("core-2", "127.0.0.1:1162")));
```

**PowerShell 7.6 or later**. From the repository root, build the module and import the manifest.
If the module is already installed, use `Import-Module -Name Fathom.Snmp` instead.

<!-- not run: the build already imported the module into the runspace the examples run in -->
```powershell
dotnet build ./src/Fathom.Snmp.PowerShell
Import-Module -Name ./src/Fathom.Snmp.PowerShell/bin/Debug/net10.0/Fathom.Snmp.psd1
```

```powershell
Set-FathomConfig -Path ./samples/Lab/lab.yaml
Get-SnmpValue -Target core-1 -Object sysName, sysUpTime
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             sysUpTimeInstance            3.04:05:06.00
```

**CLI**. From the repository root, read by name from the file or by address without a file. For a source build, replace `fathom` with `dotnet run --project src/Fathom.Snmp.Cli --`.

```bash
fathom get core-1 sysName sysUpTime --config samples/Lab/lab.yaml
fathom get 127.0.0.1:1161 sysName sysUpTime --community public
```

The [docs](https://schroeder247.github.io/fathom/) take it from here: a quickstart for each face, then the tutorial.

## Install

For the current development version, build from source. The [releases page](https://github.com/schroeder247/fathom/releases)
lists the files available for each tagged version. Alpha 6 predates the platform installers.

[Install](https://schroeder247.github.io/fathom/articles/get-started/install.html) has the steps for each platform
and for building from source; the wiki's [Releases](https://github.com/schroeder247/fathom/wiki/Releases) page lists
what each alpha ships.

## What is in the box

| Component | What it does |
| --- | --- |
| **SDK parts** (`Fathom.Snmp.Core`, over `Asn` and `Wire`) | one SNMP engine per process (v1, v2c, v3 with USM, TLS and TCP), channels, the MIB corpus and typed module clients, resilience, telemetry, agents with VACM, and notification senders and receivers; no container needed |
| **Hosting** (`Fathom.Snmp.Hosting`) | `AddSnmp`: the config, discovery, the channel factory, and every declared device as a keyed channel and module client |
| **Environment** (`Fathom.Snmp.Environment`) | `AddFathom` and `FathomHost`: the environment tree, polls, the data plane, watches, sinks and the health check |
| **PowerShell module** (`Fathom.Snmp.PowerShell`) | the cmdlets: one config per runspace, `Get-SnmpValue`, `Invoke-SnmpWalk`, `Get-SnmpTable`, `Test-SnmpTarget` and the rest |
| **CLI** (`Fathom.Snmp.Cli`) | `fathom get`, `walk`, `table`, `set`, `probe`, `describe`, `watch` and more, each mirroring a cmdlet |
| **Config** (`Fathom.Snmp.Configuration`) | `AddYamlFile`: `fathom.yaml` as a .NET configuration source |
| **MIBs as types** (`Fathom.Snmp.Mib.Generator`, generating `Fathom.Mibs` inside `Fathom.Snmp.Core`) | MIB modules compiled into C# types; the standard modules ship typed |
| **Add-ons** | `Templates` (Zabbix, Prometheus), `Store` (EF Core history), `AspNetCore` (HTTP endpoints), `AgentX`, `Dtls`, `Analysis` (ML.NET) |

## Learn more

- **[Docs](https://schroeder247.github.io/fathom/)**: the learning path. Quickstarts, the tutorial, concepts, how-to
  guides, the PowerShell path, the cookbook, the glossary, coming from Net-SNMP, and the API and cmdlet reference.
- **[Wiki](https://github.com/schroeder247/fathom/wiki)**: the project around the code. FAQ, releases, architecture, roadmap and how to contribute.
- **[CONTRIBUTING.md](CONTRIBUTING.md)** to build and send a change, **[SECURITY.md](SECURITY.md)** to report a
  vulnerability privately, **[CHANGELOG.md](CHANGELOG.md)** for what changed.

## License

[Mozilla Public License 2.0](LICENSE). Fathom is provided **"as is", without warranty of any kind**, and you use it
**at your own risk**: the authors are not liable for any outage, data loss or misconfiguration that results from
using it.
