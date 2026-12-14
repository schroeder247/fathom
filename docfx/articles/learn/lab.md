# The lab

Every learning path reads, writes and breaks a device. The lab is two switches that Fathom serves on your own machine,
so you never need hardware, and never touch production. The PowerShell steps, the cookbooks, the CLI pages and every
cmdlet's examples run against it; the C# tutorial serves devices of its own from inside its program.

> [!CAUTION]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided "as is",
> without warranty of any kind: use it at your own risk. The lab's community writes as well as reads, which no
> production device should allow.

## What it serves

| Switch | Address | Community | Cabled to |
| --- | --- | --- | --- |
| `core-1` | `127.0.0.1:1161` | `public`, which reads and writes | `core-2`, port to port, as LLDP says |
| `core-2` | `127.0.0.1:1162` | `public`, which reads and writes | `core-1` |

Each has the system group, an interface table with two ports, LLDP's tables of its neighbours, and an ARP cache. What's
in them is for you to find: that's the first exercise of every path.

## Start it

The lab is a program in the repository, so it needs a checkout and the .NET SDK that [Install](../get-started/install.md#build-from-source)
names. In a terminal at the repository's root, and leave it running:

```text
dotnet run --project samples/Lab
```

Output:

```text
core-1 answers on 127.0.0.1:1161, core-2 on 127.0.0.1:1162 (community 'public'). Ctrl+C stops the lab.
```

Ctrl+C stops it. Starting it again starts both switches as they were: whatever you wrote is gone.

## Point each face at it

`samples/Lab/lab.yaml` is the configuration that names the two switches, in the environment `lab` and the scope `dc-a`.
Give it to the face you work in, from the repository's root:

| Face | How |
| --- | --- |
| PowerShell | `Set-FathomContext -Path ./samples/Lab/lab.yaml`, after `Import-Module`: [step 0](../powershell/00-install-and-lab-agent.md) |
| The CLI | `--config samples/Lab/lab.yaml` on a command, or an address (`fathom get 127.0.0.1:1161 sysName`) |
| C# | The [tutorial](../tutorial/index.md#setup) serves three devices of its own; a program of yours reads the lab at its addresses |

`samples/Lab/watch.yaml` is the same configuration with a watch in it, for `fathom watch`.

## Installed from a release, with no checkout

The lab needs the source and the .NET SDK. Without them, the `fathom` you installed can still give you a device that
is safe to try things on: record one you're allowed to read, and serve the recording on your own machine.

```text
fathom snapshot 10.0.0.1 --out switch.snmprec
fathom serve switch.snmprec --listen 127.0.0.1:1161
```

The served recording answers reads, walks and tables as the device did when you recorded it. It's a still picture: its
values don't move, and it refuses a write (`authorizationError`, exit code `4`), so the write exercises need the lab.
[Record a device, and play it back](../how-to/cli.md#record-a-device-and-play-it-back) has the details.

## Next steps

- [SNMP and Fathom, in plain words](snmp-and-fathom.md), if SNMP is new to you.
- Pick your path: [C#](csharp.md), [PowerShell](powershell.md), or [the CLI](cli.md).
