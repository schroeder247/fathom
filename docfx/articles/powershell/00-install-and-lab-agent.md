<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 0. Install and start the lab

You will build the module, import it, start the lab — two SNMP **agents** on your own machine — point the
session at it, and read your first value. Every later step of the path reads, writes, probes or configures
this lab, so leave it running.

> [!WARNING]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided as is,
> without warranty; use it at your own risk. Run these steps against the lab, not a production device.

## Prerequisites

- PowerShell 7.6 or later (the first release on .NET 10, which the module is built for) and the .NET 11 SDK with the .NET 10 runtime beside it.
- The repository cloned — see [Install](../get-started/install.md).
- Two terminals, both at the repository root: one for the lab, one for PowerShell.

## Build

```bash
dotnet build ./src/Fathom.Snmp.PowerShell/Fathom.Snmp.PowerShell.csproj
```

The build output folder carries every assembly the module needs, so the module imports straight from it.

## Import the module

In PowerShell:

<!-- not run: the build already imported the module into the runspace the examples run in -->
```powershell
Import-Module -Name ./src/Fathom.Snmp.PowerShell/bin/Debug/net10.0/Fathom.Snmp.psd1
```

The module's cmdlets:

```powershell
Get-Command -Module Fathom.Snmp | Sort-Object -Property Name | Select-Object -ExpandProperty Name
```

```Output
Add-FathomEnvironment
Add-FathomPolicy
Add-FathomScope
Add-FathomSecretStore
Add-FathomSink
Add-FathomWatch
Add-SnmpAgent
Add-SnmpTarget
Add-SnmpUser
Compare-SnmpValue
ConvertTo-SnmpUsmKey
Export-FathomConfig
Export-SnmpRecording
Export-SnmpTemplate
Find-SnmpDevice
Get-FathomAssignment
Get-FathomConfig
Get-FathomEnvironment
Get-FathomPolicy
Get-FathomScope
Get-FathomSecret
Get-FathomSecretStore
Get-FathomSink
Get-FathomWatch
Get-SnmpAgent
Get-SnmpIdentity
Get-SnmpMibNode
Get-SnmpModule
Get-SnmpTable
Get-SnmpTarget
Get-SnmpUser
Get-SnmpValue
Import-SnmpMib
Import-SnmpRecording
Invoke-SnmpWalk
New-FathomConfig
Receive-SnmpTrap
Remove-FathomEnvironment
Remove-FathomPolicy
Remove-FathomScope
Remove-FathomSecret
Remove-FathomSecretStore
Remove-FathomSink
Remove-FathomWatch
Remove-SnmpAgent
Remove-SnmpTarget
Remove-SnmpUser
Resolve-SnmpName
Save-FathomConfig
Send-SnmpTrap
Set-FathomConfig
Set-FathomEnvironment
Set-FathomPolicy
Set-FathomScope
Set-FathomSecret
Set-FathomSecretStore
Set-FathomSink
Set-FathomWatch
Set-SnmpAgent
Set-SnmpIdentitySchedule
Set-SnmpTarget
Set-SnmpUser
Set-SnmpValue
Test-FathomConfig
Test-SnmpTarget
Watch-SnmpValue
```

Most carry the `Snmp` noun; the ones that write or read the session's config carry
`Fathom`. [about_Fathom](../../powershell/about_Fathom.md#the-cmdlets) groups them by task.

A session holds one version of each assembly, and the module ships its dependencies (`Microsoft.Extensions.*`
among them). If another module, such as one of the Az modules, already loaded an older copy of one, the import
stops at once. It names the assembly, both versions and where the older one came from. Import `Fathom.Snmp` before
that module, or in a session of its own (`pwsh -NoProfile`).

## Start the lab

In the other terminal:

```bash
dotnet run --project samples/Lab
```

The lab serves two switches on loopback until Ctrl+C: **core-1** on `127.0.0.1:1161` and **core-2** on
`127.0.0.1:1162`, community `public`. Each answers SNMPv2-MIB, IF-MIB, LLDP-MIB and IP-MIB, says over LLDP
that its first port is cabled to the other, and holds one ARP entry. The values are fixed, so a read prints
the same thing every time. Ports 1161 and 1162 rather than 161, because 161 needs privileges.

## Point the session at the lab

The session's **config** is what it reads by: which devices exist, what they are called and how to
reach them. `samples/Lab/lab.yaml` names the two switches in the environment `lab`, scope `dc-a`
([step 9](09-config-files.md) shows what it says, and the cmdlets that build the same config without a file):

```powershell
Set-FathomConfig -Path ./samples/Lab/lab.yaml
(Get-FathomConfig).Environments.Targets | Select-Object -Property Name
```

```Output
Name
----
core-1
core-2
```

## Read it back

```powershell
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
```

Zero hardware, one round trip: a real GET over UDP, answered by the lab. `sysName` is the object's name; a
scalar has one instance, `.0`, so the name reads it and the row names what was read. The row is the SDK's own
**sample** (`SnmpVariableSample`); its `Value` is already typed (a string, number, `TimeSpan` or enum label, with the wire `SnmpValue` on `Raw`), not text to parse.

## Is it there?

```powershell
Test-SnmpTarget -Target core-2 | Format-List -Property Target, EndPoint, Reachable, Answers, SysName, UpTime
```

```Output
Target    : core-2
EndPoint  : 127.0.0.1:1162
Reachable : True
Answers   : True
SysName   : core-2
UpTime    : 3.04:05:06
```

`Reachable` reports whether the host replied to an ICMP ping. `Answers` reports whether the agent
answered SNMP. A container or network can block ping while SNMP still works. `UpTime` comes from
`sysUpTime`, the time since the device's management subsystem was last initialized.

## When you are done with the whole path

Press Ctrl+C in the lab's terminal. Not yet, though — the next steps use it.

## Next steps

- [1. Read a device](01-read-a-device.md)
- Reference: [Get-SnmpValue](../../powershell/Get-SnmpValue.md) · [Test-SnmpTarget](../../powershell/Test-SnmpTarget.md) · [Set-FathomConfig](../../powershell/Set-FathomConfig.md)
- What the lab is made of, in C#: `samples/Lab/LabDevices.cs`, and [Serve an agent](../how-to/serve-an-agent.md)
