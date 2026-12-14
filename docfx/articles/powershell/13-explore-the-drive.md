<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 13. Explore the drive

**The context is a drive.** Once a context is set, `Fathom:\` is its tree: environments, then scopes, then
devices, and beneath a device the MIB modules it implements, its `neighbors` and its `arp` cache, as
folders. `Get-ChildItem`, `Get-Item`, `Set-Location` and tab completion explore the network as a
filesystem. Nothing is read until it is listed: a folder is a promise, and an item is a GET or a walk.
A path is read with either separator; every path the drive writes — an item's PSPath, a neighbour's or an
ARP entry's Path, the location — uses the platform's, as `Get-Location` does: `Fathom:\lab\dc-a` on Windows,
`Fathom:/lab/dc-a` on macOS and Linux, where the output below was made.

## Prerequisites

- The lab is running and the session's context is the lab's configuration, as in
  [step 9](09-config-files.md): `Set-FathomContext -Path ./samples/Lab/lab.yaml`.

## Environments, scopes, devices

The first three levels are the configuration's tree: the environment `lab`, its scope `dc-a`, and the two
switches in it.

```powershell
Get-ChildItem -Path Fathom:\ -Name
Get-ChildItem -Path Fathom:\lab -Name
Get-ChildItem -Path Fathom:\lab\dc-a -Name
```

```Output
lab
dc-a
core-1
core-2
```

## What is beneath a device

A device's folder holds `neighbors`, `arp`, and one folder per MIB module. Until the device has been asked
what it implements, the modules are a fixed standard set, whether or not the device answers them:

```powershell
Get-ChildItem -Path Fathom:\lab\dc-a\core-1 -Name
```

```Output
neighbors
arp
SNMPv2-MIB
IF-MIB
IP-MIB
LLDP-MIB
BRIDGE-MIB
ENTITY-MIB
HOST-RESOURCES-MIB
```

The lab switches implement none of BRIDGE-MIB, ENTITY-MIB and HOST-RESOURCES-MIB. A module folder lists
what the MIB defines, not what the device answers, so the folder is there all the same, and an item read
from it is the device's answer that it has no such object:

```powershell
Get-ChildItem -Path Fathom:\lab\dc-a\core-1\BRIDGE-MIB -Name | Select-Object -First 3
Get-Item -Path Fathom:\lab\dc-a\core-1\BRIDGE-MIB\dot1dBaseNumPorts
```

```Output
dot1dBasePortTable
dot1dStpPortTable
dot1dTpFdbTable

Target             Object                       Value
------             ------                       -----
core-1             dot1dBaseNumPorts.0          noSuchInstance
```

Beneath a module, a scalar is an item whose value is one GET:

```powershell
Get-Item -Path Fathom:\lab\dc-a\core-1\SNMPv2-MIB\sysLocation
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysLocation.0                dc-a, rack 4
```

and a table is a folder whose items are its rows, one walk. A row from the drive is the row
[Get-SnmpTable](../../powershell/Get-SnmpTable.md) writes: the module's record when the table is compiled (IF-MIB's
`IfEntry`), with a property per column and an enumeration as its value. So the pipeline filters and formats it as
it stands:

```powershell
Get-ChildItem -Path Fathom:\lab\dc-a\core-1\IF-MIB\ifTable | Where-Object -Property ifOperStatus -EQ -Value Down | Format-Table -Property IfIndex, IfDescr, IfOperStatus
```

```Output
IfIndex IfDescr IfOperStatus
------- ------- ------------
      2 Gi1/0/2         Down
```

What the drive reads is kept for two seconds, so one command reads a table once however often PowerShell resolves
the path, and the next command reads it fresh. `Set-SnmpValue` forgets what the drive holds, so a value you set is
the value you see.

## Across the cables

A path is containment, so every device has exactly one. A neighbour is not contained in the device that
hears it, so `neighbors` lists *links*: leaf items carrying the neighbour record (the same one
[Get-SnmpNeighbor](../../powershell/Get-SnmpNeighbor.md) emits) and, when the neighbour is a device in the
tree, its one `Path`. Following the cable is a step to that path:

```powershell
Get-ChildItem -Path Fathom:\lab\dc-a\core-1\neighbors | Format-Table -Property Local, SystemName, PortId, Path
Push-Location -Path (Get-Item -Path Fathom:\lab\dc-a\core-1\neighbors\core-2).Path
Get-Item -Path .\SNMPv2-MIB\sysName | Format-Table -Property Target, Object, Value
Pop-Location
```

```Output
Local          SystemName PortId   Path
-----          ---------- ------   ----
core-1:Gi1/0/1 core-2     Gi1/0/24 Fathom:/lab/dc-a/core-2


Target Object    Value
------ ------    -----
core-2 sysName.0 core-2
```

The pipeline is the other way across a cable, and it needs no path: `Get-SnmpNeighbor -Target core-1 | Get-SnmpNeighbor`
is two hops out.

`arp` lists the device's neighbour cache (IP-MIB `ipNetToPhysicalTable`), one item per address, each with a
`Path` when the address is a device in the tree; the lab's one entry is not:

```powershell
Get-ChildItem -Path Fathom:\lab\dc-a\core-2\arp | Format-Table -Property Address, PhysicalAddress, Interface, State, Path
```

```Output
Address   PhysicalAddress Interface State     Path
-------   --------------- --------- -----     ----
10.40.0.9 001A2B000009            1 Reachable
```

## What a device says it is

[Get-SnmpIdentity](../../powershell/Get-SnmpIdentity.md) with no target asks every device what it is and
composes the tree again with the answers. From then on a device's folder holds the modules its
`sysORTable` lists rather than the standard set:

```powershell
Get-SnmpIdentity | Sort-Object -Property Target | Format-Table -Property Target, Vendor, Modules
Get-ChildItem -Path Fathom:\lab\dc-a\core-1 -Name
```

```Output
Target Vendor  Modules
------ ------  -------
core-1 netSnmp {IF-MIB, IP-MIB, LLDP-MIB}
core-2 netSnmp {IF-MIB, IP-MIB, LLDP-MIB}

neighbors
arp
IF-MIB
IP-MIB
LLDP-MIB
```

The lab's switches list IF-MIB, IP-MIB and LLDP-MIB in their `sysORTable` and not SNMPv2-MIB, so once they
are identified the `SNMPv2-MIB` folder is gone from the drive, although the device still answers
`sysName.0` and the rest of the `system` group. Read those with `Get-SnmpValue`. The same answers are what
a policy's `Implements("LLDP-MIB")` selects on ([step 12](12-build-a-configuration.md)).

## The cmdlets behind the folders

| Folder | Cmdlet |
| --- | --- |
| a device's identity, and its module folders | [Get-SnmpIdentity](../../powershell/Get-SnmpIdentity.md) |
| `neighbors` | [Get-SnmpNeighbor](../../powershell/Get-SnmpNeighbor.md); the cables between a scope's devices are [Get-SnmpLink](../../powershell/Get-SnmpLink.md) |
| `arp` | [Get-SnmpArpEntry](../../powershell/Get-SnmpArpEntry.md) |
| a module's scalars and tables | [Get-SnmpValue](../../powershell/Get-SnmpValue.md), [Get-SnmpTable](../../powershell/Get-SnmpTable.md) |
| new devices, found over the cables | [Find-SnmpDevice](../../powershell/Find-SnmpDevice.md) |

## Next steps

- Back to [Fathom for PowerShell](index.md), or on to the C# side: [Tutorial](../tutorial/index.md).
- [The PowerShell cookbook](cookbook.md): one task at a time.
- [The configuration file](../reference/config-file.md): `Discover: lldp://…`, `Identify`, `Sinks`.
