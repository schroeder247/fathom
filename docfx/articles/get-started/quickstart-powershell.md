<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# Quickstart: PowerShell

Read a device from a prompt in five minutes, with no hardware: the repository's lab serves two switches on
loopback.

> [!WARNING]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided as is,
> without warranty; use it at your own risk. Run these steps against the lab, not a production device.

## Prerequisites

- [Install](install.md): the solution is built and PowerShell 7.6+ is available.
- Two terminals at the repository root: one for the lab, one for PowerShell.

## 1. Start the lab

In the first terminal:

```bash
dotnet run --project samples/Lab
```

It serves **core-1** on `127.0.0.1:1161` and **core-2** on `127.0.0.1:1162`, community `public`, until
Ctrl+C.

## 2. Import the module

In PowerShell:

<!-- not run: the build already imported the module into the runspace the examples run in -->
```powershell
Import-Module -Name ./src/Fathom.Snmp.PowerShell/bin/Debug/net10.0/Fathom.Snmp.psd1
```

## 3. Point the session at the lab

The session's **config** (`FathomHost`) is what it reads by — one active host per PowerShell runspace. `lab.yaml` names
the two switches; [Config files](../powershell/09-config-files.md) shows what it says, and the cmdlets that build the
same config without a file:

```powershell
Set-FathomConfig -Path ./samples/Lab/lab.yaml
```

## 4. Read a device

```powershell
Get-SnmpValue -Target core-1 -Object sysName, sysDescr, sysUpTime
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             sysDescr.0                   Fathom lab switch
core-1             sysUpTimeInstance            3.04:05:06.00
```

A scalar's name reads its one instance, `.0` (`sysUpTime.0` is named `sysUpTimeInstance` in `SNMPv2-MIB`), and the row
says which instance it read. Each row is a **sample** (`SnmpVariableSample`) whose `Value` is already typed —
`[timespan]` for TimeTicks, `[uint64]` for a counter, `[string]` for text (with the wire `SnmpValue` on `Raw`) — so it
composes with the rest of PowerShell.

## 5. Read a table

A table read yields one object per row with a property per column, so the shell's own verbs choose the columns:

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Format-Table -Property ifDescr, ifOperStatus, ifInOctets
```

```Output
IfDescr IfOperStatus IfInOctets
------- ------------ ----------
Gi1/0/1           Up 5242880
Gi1/0/2         Down 0
```

## 6. Ask every device at once

`Get-FathomConfig` returns that live `FathomHost`, whose `.Environments` property pipes every target in the tree into
any device cmdlet. `Test-SnmpTarget` pings each device and asks it its name:

```powershell
(Get-FathomConfig).Environments | Test-SnmpTarget | Sort-Object -Property SysName | Format-Table -Property Target, Answers, SysName, UpTime
```

```Output
Target Answers SysName UpTime
------ ------- ------- ------
core-1    True core-1  3.04:05:06
core-2    True core-2  3.04:05:06
```

When you are done, press Ctrl+C in the lab's terminal.

## Next steps

- [Fathom for PowerShell](../powershell/index.md) — the numbered path, from this lab to the config file.
- [PowerShell cookbook](../powershell/cookbook.md) — one task per recipe, against the same lab.
- [Cmdlet reference](../../powershell/Fathom.md) — every cmdlet and parameter.

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).
It is provided **"as is", without warranty of any kind**, and you use it **at your own risk**.
