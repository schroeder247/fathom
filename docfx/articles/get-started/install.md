# Install

Install a release in the way your platform installs software, or build Fathom from a checkout and reference the
projects. Fathom is not on nuget.org or the PowerShell Gallery yet.

## Requirements

| | Needs |
| --- | --- |
| To run the SDK | .NET 10 (the LTS) or .NET 11; Windows, macOS or Linux, x64 or arm64. No .NET Framework |
| To build from source | the .NET 11 SDK, with the .NET 10 runtime beside it |
| PowerShell module | PowerShell 7.6 or later |
| The `fathom` command line | the self-contained bundle includes its runtime. The .NET tool uses the installed runtime. |

## Pick your path

> [!NOTE]
> The examples use the current checkout. For these APIs, start with [Build from source](#build-from-source).
> The 0.1.0-alpha.6 release predates the platform installers.

| You want to | Do this |
| --- | --- |
| try it now, with no hardware | [build from source](#build-from-source), then a quickstart: the lab serves two switches on your own machine |
| use the command line and the cmdlets | [install from a release](#install-from-a-release), from the next alpha on |
| reference the SDK from your own project | [reference the projects](#reference-the-projects) from a checkout today; the installers' package source from the next alpha on |

New to SNMP? Read [SNMP in five minutes](snmp-primer.md) first.

## Install from a release

Check the [release assets](https://github.com/schroeder247/fathom/releases) for the version you plan to use.
The platform installer instructions below apply to versions that include those packages. To use the
latest source, skip to [Build from source](#build-from-source). The full installers include these components.

- the `fathom` command line, which is self-contained, so no .NET is needed to run it: a folder holding `fathom` and the
  .NET it runs on, which each installer puts on your PATH;
- the PowerShell module, for PowerShell 7.6 and later;
- if you ask for them, the SDK's NuGet packages, registered as a machine-wide package source named `Fathom SNMP
  (installed)`, so a project restores them without a download.

The installers are not signed yet, so Windows SmartScreen and macOS Gatekeeper warn the first time; each section below
says how to go on. `<version>` below is the release's, such as `0.1.0-alpha.7`.

| Part | Windows | macOS | Linux |
| --- | --- | --- | --- |
| Command line | `Program Files\Fathom SNMP\bin`, on the PATH | `/usr/local/lib/fathom-snmp`, linked as `/usr/local/bin/fathom` | `/usr/lib/fathom-snmp`, linked as `/usr/bin/fathom` |
| PowerShell module | `Program Files\PowerShell\Modules\Fathom.Snmp` | `/usr/local/share/powershell/Modules/Fathom.Snmp` | `/usr/local/share/powershell/Modules/Fathom.Snmp` |
| SDK packages | `Program Files (x86)\Fathom SNMP\packages` | `/usr/local/share/fathom-snmp/packages` | `/usr/share/fathom-snmp/packages` |
| Their source | `Program Files (x86)\NuGet\Config\Fathom.Snmp.Offline.config` | `/Library/Application Support/NuGet/Config/Fathom.Snmp.Offline.config` | `/etc/opt/NuGet/Config/Fathom.Snmp.Offline.config` |

The module's folder is PowerShell's own all-users module path, so `Import-Module -Name Fathom.Snmp` finds it. The
source's file sits in NuGet's machine-wide config folder, which every `dotnet restore` reads.

If you installed the module of `0.1.0-alpha.6` or earlier, remove it: it is named `Fathom`, no installer replaces it, and
`Fathom.Snmp` fails to load in a session that has loaded it. Close PowerShell, then in a new one:

<!-- not run: removes an installed module -->
```powershell
Remove-Item -Recurse (Get-Module -ListAvailable -Name Fathom).ModuleBase
```

### What an uninstall removes

Every installer removes everything it installed, and nothing it did not: a folder it shares with other software, such
as PowerShell's module path, stays. An upgrade replaces the old version's files in place and keeps what Fathom made as
it ran.

Fathom makes one thing as it runs: a cache of compiled MIBs ([typed MIBs](../how-to/typed-mibs.md)). The machine's cache
goes when Fathom is removed from the machine, and stays through an upgrade:

| | Windows | macOS | Linux |
| --- | --- | --- | --- |
| The machine's cache | `%ProgramData%\Fathom SNMP` | `/Library/Application Support/Fathom SNMP` | `/var/lib/fathom-snmp` |
| Removed by | the MSI's uninstall | `uninstall.sh` | `apt purge`, `dnf remove`, `pacman -R` |
| Your own cache | `%LOCALAPPDATA%\fathom-snmp\mibs` | `~/Library/Application Support/fathom-snmp/mibs` | `~/.local/share/fathom-snmp/mibs` |

`apt remove` keeps the machine's cache, as Debian keeps a package's data until it is purged. No installer reaches into
a user's home folder, so your own cache stays until you delete it, or until `--uninstall --purge` (`-Uninstall -Purge`)
removes it with a bundle.

### Windows

`fathom-snmp-<version>-win-x64.msi` (or `-win-arm64.msi`) installs for every user. Its feature tree always installs the
command line, installs the PowerShell module by default, and leaves out the SDK packages unless you tick them. A newer
MSI upgrades an older one, and Settings > Apps removes it. Silently, with every feature:

<!-- not run: installs software -->
```powershell
msiexec /i fathom-snmp-<version>-win-x64.msi /qn ADDLOCAL=ALL
```

`ADDLOCAL=Cli,PowerShellModule` installs without the SDK packages; `msiexec /x fathom-snmp-<version>-win-x64.msi /qn`
uninstalls, and an install of the other architecture's MSI is refused until this one is removed. Until the MSI is
signed, SmartScreen says *Windows protected your PC*: choose *More info*, then *Run anyway*.

Without administrator rights, install the bundle for yourself. It goes to `%LOCALAPPDATA%\Programs\Fathom SNMP` and your
own module folder, and puts `fathom` on your PATH. `-AllUsers`, run elevated, installs where the MSI does, and
`-Prefix` under a folder of your own. Each install records what it placed, so `-Uninstall` removes exactly that,
whatever switches it was installed with:

<!-- not run: installs software -->
```powershell
Expand-Archive -Path fathom-snmp-<version>-win-x64-bundle.zip -DestinationPath .
./fathom-snmp-<version>-win-x64/install.ps1 -WithSdk
```

Each release also carries a Scoop manifest (`fathom-snmp.json`) and winget manifests (`FathomSnmp.Fathom*.yaml`),
rendered with the release's own checksums. A Scoop manifest installs from its URL with `scoop install <url>`.

### macOS

`fathom-snmp-<version>-osx-arm64.pkg` (Apple silicon) or `-osx-x64.pkg` (Intel) offers the same three choices as the
MSI. Silently, with its default choices:

```bash
sudo installer -pkg fathom-snmp-<version>-osx-arm64.pkg -target /
```

`sudo /usr/local/share/fathom-snmp/uninstall.sh` removes it, and forgets the package's receipts. Until the package is
signed and notarised, Gatekeeper refuses to open it from Finder: choose *Done*, then *Open Anyway* under System
Settings > Privacy & Security (Control-click and *Open* works only before macOS 15). The `installer` command above is
not stopped. Each release also carries a Homebrew formula for a tap (`fathom-snmp.rb`), which installs the command
line alone. Use one or the other: on an Intel Mac both put `fathom` in `/usr/local/bin`. An upgrade installs what its
own choices say, not what was installed before: with the defaults, installed SDK packages keep their old version until
you choose them again.

### Linux

Three packages per format: `fathom-snmp` is the command line, `fathom-snmp-powershell` the module, `fathom-snmp-sdk` the
SDK packages. Install any of them; the command line is the only one the others do not need. The command line is built
for x64 and arm64, and the other two for any architecture:

```bash
# Debian, Ubuntu
sudo apt install ./fathom-snmp_<version>-1_amd64.deb ./fathom-snmp-powershell_<version>-1_all.deb ./fathom-snmp-sdk_<version>-1_all.deb
# Fedora, RHEL
sudo dnf install ./fathom-snmp-<version>-1.x86_64.rpm ./fathom-snmp-powershell-<version>-1.noarch.rpm ./fathom-snmp-sdk-<version>-1.noarch.rpm
```

On Arch, `sudo pacman -U` the `.pkg.tar.zst` files (their version is written without the hyphen, `0.1.0alpha.7`), or
build the release's `PKGBUILD` with `makepkg` for an AUR-style `fathom-snmp-bin`. `sudo apt purge`, `dnf remove` or
`pacman -R` with the package names removes them.

### Anywhere: the bundle

A bundle (`fathom-snmp-<version>-<rid>-bundle.tar.gz`, for `linux-x64`, `linux-arm64`, `osx-arm64` and `osx-x64`) holds
all three parts and an install script. It installs under `/usr/local` as root or `~/.local` otherwise; `--prefix` names
another place, and `--with-sdk` adds the SDK packages. Like a package manager, it records every file it places and every
folder it creates, so `--uninstall` (with `--prefix` if you gave one) removes exactly those and leaves any folder it
shares with other software:

```bash
tar -xzf fathom-snmp-<version>-linux-x64-bundle.tar.gz
./fathom-snmp-<version>-linux-x64/install.sh --with-sdk
```

### As a container image

The command line is also an image on GitHub's registry, for linux/amd64 and linux/arm64: the release's own binary on
Microsoft's chiseled .NET image, with no shell and a non-root user. `latest` is the newest stable release.

```bash
docker run --rm ghcr.io/schroeder247/fathom-snmp:<version> get 10.0.0.1 sysName --community public
```

### As a .NET tool

If the release includes `Fathom.Snmp.Cli.<version>.nupkg`, put it in a local `tool` folder.
Use the .NET SDK to install the command line and the .NET 10 runtime to run it. The tool package
installs only the CLI.

```bash
dotnet tool install --global Fathom.Snmp.Cli --version <version> --add-source ./tool
```

### Just the files

The parts the installers are made from are in the release too, for an install by hand:

- the module, `Fathom.Snmp-<version>.zip`;
- the command line alone, `fathom-snmp-<version>-<rid>.tar.gz`, or `.zip` on Windows: its folder, to unpack anywhere and
  run `fathom` from;
- the SDK packages, in the `nuget` folder.

<!-- not run: installs software -->
```powershell
# The PowerShell module (PowerShell 7.6+): unzip it into the first folder on your module path.
$modules = ($env:PSModulePath -split [System.IO.Path]::PathSeparator)[0]
Expand-Archive -Path ./Fathom.Snmp-<version>.zip -DestinationPath $modules
Import-Module -Name Fathom.Snmp
```

On macOS, a file downloaded through a browser is quarantined, and `xattr -dr com.apple.quarantine <folder>` lets the
unpacked folder run.
The NuGet packages go in a folder you add as a package source
(`dotnet nuget add source ./fathom-packages --name fathom`). They are also on GitHub Packages, which asks for a GitHub
token with `read:packages` even for a public package:

```bash
dotnet nuget add source https://nuget.pkg.github.com/schroeder247/index.json --name fathom-github --username <you> --password <token>
```

### Verify a download

Every file is in `SHA256SUMS.txt` under the name it downloads as, and carries a build provenance attestation: a signed
statement that this repository's release workflow built it from the tagged commit.

```bash
shasum -a 256 -c SHA256SUMS.txt --ignore-missing
gh attestation verify fathom-snmp-<version>-win-x64.msi --repo schroeder247/fathom
```

## Build from source

### Prerequisites

- The **.NET 11 SDK**, which `global.json` pins, and the **.NET 10 runtime**. The SDK packages target both .NET 10 (the
  LTS) and .NET 11 (the STS), so the SDK builds both and their tests run on each; the command line and the module are
  built for .NET 10. Nothing else is checked out beside the repository. If `dotnet --version` fails inside the
  repository, an older `dotnet` is first on your PATH; put the .NET 11 SDK first.
- **PowerShell 7.6+** for the cmdlets (the first release on .NET 10, which the module is built for).
- Podman only if you want to run the lab facts (`tests/Fathom.Snmp.Integration.Tests`) against real net-snmp agents and
  a real Zabbix; nothing on this site needs them, and they skip anywhere else.

### Get the source and build

```bash
git clone https://github.com/schroeder247/fathom
dotnet build fathom/Fathom.slnx -warnaserror
```

### Reference the projects

In your own project, add a `ProjectReference` to the layer you need. Each pulls in the ones below it:

```xml
<ItemGroup>
  <ProjectReference Include="../fathom/src/Fathom.Snmp.Environment/Fathom.Snmp.Environment.csproj" />
</ItemGroup>
```

#### Compile your MIBs

To make a vendor's `.mib` files C# types, give the compiler the generator and the files. The packages do this for you; a
project reference does not carry it, so from a checkout your project says it:

```xml
<ItemGroup>
  <ProjectReference Include="../fathom/src/Fathom.Snmp.Mib.Generator/Fathom.Snmp.Mib.Generator.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
  <AdditionalFiles Include="Mibs/*.mib" />
</ItemGroup>
```

A file `Mibs/ACME-FAN-MIB.mib` is then the class `Fathom.Mibs.AcmeFanMib`
([MIBs as types](../reference/mibs-as-types.md)). The standard modules need none of this: they ship compiled.

#### The projects

| Project | Take it when you want |
| --- | --- |
| `Fathom.Snmp.Asn` | zero-copy BER reader, writer, and length arithmetic over spans (ITU-T X.690) |
| `Fathom.Snmp.Wire` | the wire alone: `Oid`, `SnmpValue`, `Varbind`, `Pdu`, the codec, USM, `SnmpTarget` |
| `Fathom.Snmp.Core` | the SNMP parts, no container needed: one `SnmpEngine` per process, channels and their decorators, the MIB and typed module clients, resilience, agents, notification senders and receivers |
| `Fathom.Snmp.Dtls` | optional SNMPv3 over DTLS 1.2 (RFC 6353 §5, RFC 6347) on BouncyCastle |
| `Fathom.Snmp.Mib.Runtime` | runtime `.mib` compiler and collectible assembly loader (`AddSnmpMibCompiler`) |
| `Fathom.Snmp.Compute` | aggregates over sample streams |
| `Fathom.Snmp.Hosting` | devices in an application: `AddSnmp()`, the config, discovery, and every declared device as a keyed channel and module client |
| `Fathom.Snmp.Environment` | the environment and its tree: `AddFathom()` and `FathomHost`, polls, the data plane, watches, sinks, metrics and health — **most applications want this one** |
| `Fathom.Snmp.Configuration` | `fathom.yaml` in your own host: `AddYamlFile` and `AddYamlStream`, as `AddJsonFile` and `AddJsonStream` are — any JSON document reads the same as YAML |
| `Fathom.Snmp.Templates` | a Zabbix or Prometheus template exported from a variable set or a poll plan |
| `Fathom.Snmp.Store` | a durable store of samples on EF Core (bring your own provider): `FathomSampleStore`, the `store` sink |
| `Fathom.Snmp.Analysis` | spikes and change points over a measurement stream (`Spikes`, `ChangePoints`), the `spikes` sink |
| `Fathom.Snmp.Secrets.AzureKeyVault` | the config's secrets in Azure Key Vault: the `azure-key-vault` secret store kind |
| `Fathom.Snmp.Secrets.HashiCorpVault` | the config's secrets in HashiCorp Vault: the `hashicorp-vault` secret store kind |
| `Fathom.Snmp.Secrets.Aws` | the config's secrets in AWS Secrets Manager: the `aws-secrets-manager` secret store kind |
| `Fathom.Snmp.Secrets.System` | the config's secrets in the operating system's own store: the `dpapi`, `keychain` and `secret-service` kinds, and saving them there |
| `Fathom.Snmp.AspNetCore` | `MapFathom()`: the config, the tree and the plane as HTTP endpoints |
| `Fathom.Snmp.AgentX` | AgentX (RFC 2741): an agent as the master snmpd's subagents register with, or served into another master as a subagent |
| `Fathom.Snmp.PowerShell` | the cmdlets |
| `Fathom.Snmp.Cli` | the `fathom` command line |
| `Fathom.Snmp.Mib.Generator` | build-time analyzer reference (shown above) that compiles `.mib` files into C# types |

`Fathom.Snmp.Environment` is the one the quickstart and the tutorial use; [the layers](../concepts/layers.md) says when
a lower one is enough. The [C# quickstart](quickstart.md#0-a-project) creates the project and adds the reference in two
commands.

The SDK reads any config the host reads (`appsettings.json`, environment variables, the command
line, a `KeyPerFile` secrets directory). Microsoft ships no YAML provider, so `Fathom.Snmp.Configuration` is one:
`AddYamlFile` reads `fathom.yaml` as `AddJsonFile` reads JSON.

### The PowerShell module

The build produces a binary module next to the assembly. Import it by path until it is on the PowerShell
Gallery:

<!-- not run: needs a build of the repository -->
```powershell
Import-Module ./fathom/src/Fathom.Snmp.PowerShell/bin/Debug/net10.0/Fathom.Snmp.psd1
Get-Command -Module Fathom.Snmp
```

Then follow the [PowerShell quickstart](quickstart-powershell.md).

### The CLI

`fathom` is the `Fathom.Snmp.Cli` project. From the **parent** of the checkout, run it through `dotnet run`; everything after `--` is the
tool's own command line:

```bash
dotnet run --project fathom/src/Fathom.Snmp.Cli -- --help
```

Then follow the [CLI quickstart](quickstart-cli.md).

### Check it works

For the full test suite on Linux, install the [CI fixture dependencies](https://github.com/schroeder247/fathom/blob/main/.github/workflows/ci.yml)
and check that the current user can ping loopback. The system store tests run a private D-Bus session
and a disposable keyring. The PowerShell probe examples need ICMP. These tools are optional for
building the SDK and running the first C# read.

On Ubuntu or Debian, run the following in your development environment.

```bash
sudo apt-get update
sudo apt-get install -y dbus gnome-keyring libsecret-1-0 iputils-ping
ping -c 1 127.0.0.1
```

From the parent directory used for the build, **enter the checkout** before running the tests.
The CLI reads `global.json` from the working directory or an ancestor to select
[Microsoft.Testing.Platform](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-test-mtp).
If `--solution` produces `MSB1001`, check that you are in the folder with `global.json`.

```bash
cd fathom
dotnet test --solution Fathom.slnx
```

Each project enforces a minimum test count. Missing Linux fixture dependencies can leave a module
below its minimum even when every executed case passed. The separate integration lab, MIB corpus
and benchmarks are opt-in. The samples run on loopback from the same checkout directory.

```bash
dotnet run --project samples/Tour
dotnet run --project samples/Cookbook
dotnet run --project samples/Configured
FATHOM_SERVICE_RUN_FOR=00:00:03 dotnet run --project samples/Service
```

When something is off, see [Troubleshoot](../how-to/troubleshoot.md).

## Next steps

- [Quickstart: C#](quickstart.md), [PowerShell](quickstart-powershell.md), or [the CLI](quickstart-cli.md).
- [Tutorial: build a monitored environment](../tutorial/index.md) (top down) or [build with the parts](../parts/index.md) (bottom up).

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/). It is
provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors are not liable for
any outage, data loss or misconfiguration that results from using it. Try it against a lab agent before you point it at
production devices — a write (`Set-SnmpValue`, a SET from the SDK) changes a device's live config.
