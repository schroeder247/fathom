# Install

Install a release, or build Fathom from a checkout and reference the projects. Fathom is not on nuget.org
or the PowerShell Gallery yet. Everything below is the same on Linux, macOS and Windows.

## Install from a release

Every release on [GitHub](https://github.com/schroeder247/fathom/releases) carries the PowerShell module, the
CLI for each platform, the NuGet packages and a `SHA256SUMS.txt`. The current one is the alpha
**0.1.0-alpha.5**, marked as a pre-release, so name its tag. Download from the
[release page](https://github.com/schroeder247/fathom/releases/tag/v0.1.0-alpha.5) in a browser, or with the GitHub
CLI, which needs no sign-in for a public repository:

```powershell
# The PowerShell module (PowerShell 7.6+): unzip it into the first folder on your module path.
gh release download v0.1.0-alpha.5 --repo schroeder247/fathom --pattern 'Fathom-*.zip'
$modules = ($env:PSModulePath -split [System.IO.Path]::PathSeparator)[0]
Expand-Archive -Path ./Fathom-0.1.0-alpha.5.zip -DestinationPath $modules
Import-Module -Name Fathom
```

```bash
# The CLI: self-contained, one file, no .NET needed. Pick osx-arm64, osx-x64, linux-x64, linux-arm64 or win-x64.
gh release download v0.1.0-alpha.5 --repo schroeder247/fathom --pattern 'fathom-*-osx-arm64.tar.gz'
mkdir -p ~/fathom-cli && tar -xzf fathom-0.1.0-alpha.5-osx-arm64.tar.gz -C ~/fathom-cli
~/fathom-cli/fathom get 127.0.0.1:1161 sysName.0
```

On macOS, a file downloaded through a browser is quarantined; `xattr -d com.apple.quarantine ~/fathom-cli/fathom`
lets it run. The NuGet packages go in a folder you add as a package source
(`dotnet nuget add source ./fathom-packages --name fathom`). Check any download with
`shasum -a 256 -c SHA256SUMS.txt --ignore-missing`.

## Build from source

### Prerequisites

- The **.NET 10 SDK**. `global.json` pins it, and the solution file `Fathom.slnx` needs an SDK that reads
  `.slnx`. Nothing else is checked out beside the repository.
  If `dotnet --version` fails inside the repository, another major version of `dotnet` is first on your PATH
  (Homebrew's PowerShell formula installs .NET 11); put the .NET 10 SDK first.
- **PowerShell 7.6+** for the cmdlets (the first release on .NET 10, which the module is built for).
- Podman only if you want to run the lab facts (`tests/Fathom.Integration.Tests`) against real net-snmp
  agents and a real Zabbix; nothing on this site needs them, and they skip anywhere else.

### Get the source and build

```bash
git clone https://github.com/schroeder247/fathom
dotnet build fathom/Fathom.slnx -warnaserror
```

### Reference the projects

In your own project, add a `ProjectReference` to the layer you need. Each pulls in the ones below it:

```xml
<ItemGroup>
  <ProjectReference Include="../fathom/src/Fathom.Core/Fathom.Core.csproj" />
</ItemGroup>
```

| Project | Take it when you want |
| --- | --- |
| `Fathom.Wire` | the wire alone: `Oid`, `SnmpValue`, `Varbind`, `Pdu`, the codec, USM, `SnmpTarget` |
| `Fathom.Core` | the SDK: the MIB, channels, the environment and its tree, the configuration and `AddSnmp()`, the data plane, agents, receivers, discovery, resilience, metrics and health — **most applications want this one** |
| `Fathom.Templates` | a Zabbix or Prometheus template exported from a variable set or a poll plan |
| `Fathom.Store` | a durable store of samples on EF Core (bring your own provider): `SnmpSampleStore`, the `store` sink |
| `Fathom.Analysis` | spikes and change points over a measurement stream (`Spikes`, `ChangePoints`), the `spikes` sink |
| `Fathom.AspNetCore` | `MapFathom()`: the configuration, the tree and the plane as HTTP endpoints |
| `Fathom.PowerShell` | the cmdlets |
| `Fathom.Cli` | the `fathom` command line |

`Fathom.Core` is where `sysName` and `ifTable` start working. Then follow the [C# quickstart](quickstart.md).

The SDK reads any configuration the host reads (`appsettings.json`, environment variables, the command
line, a `KeyPerFile` secrets directory). Microsoft ships no YAML provider; the samples carry a small
`FileConfigurationProvider` adapter over YamlDotNet (`src/Fathom.Cli/YamlConfiguration.cs`, linked into each sample project) that you can copy.

### The PowerShell module

The build produces a binary module next to the assembly. Import it by path until it is on the PowerShell
Gallery:

```powershell
Import-Module ./fathom/src/Fathom.PowerShell/bin/Debug/net10.0/Fathom.psd1
Get-Command -Module Fathom
```

Then follow the [PowerShell quickstart](quickstart-powershell.md).

### The CLI

`fathom` is the `Fathom.Cli` project. Until it is published as a .NET tool, run it through `dotnet run`
from the checkout; everything after `--` is the tool's own command line:

```bash
dotnet run --project fathom/src/Fathom.Cli -- --help
```

Then follow the [CLI quickstart](quickstart-cli.md).

### Check it works

```bash
dotnet test --solution fathom/Fathom.slnx
```

The suite runs against agents Fathom serves on loopback, so a green run proves the whole stack — codec,
exchange, MIB, tree, agent — without a device. Every test project pins its own case count, so an empty run
is a failure rather than a green tick. The samples are runnable too:

```bash
dotnet run --project fathom/samples/Tour
dotnet run --project fathom/samples/Cookbook
dotnet run --project fathom/samples/Configured
FATHOM_SERVICE_RUN_FOR=00:00:03 dotnet run --project fathom/samples/Service
```

When something is off, [Troubleshoot](../how-to/troubleshoot.md).

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).
It is provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors
are not liable for any outage, data loss or misconfiguration that results from using it. Try it against a
lab agent before you point it at production devices — a write (`Set-SnmpValue`, a SET from the SDK) changes a device's live configuration.
