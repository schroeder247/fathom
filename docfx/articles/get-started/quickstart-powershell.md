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
Import-Module -Name ./src/Fathom.PowerShell/bin/Debug/net10.0/Fathom.psd1
```

## 3. Point the session at the lab

The session's **context** is the configuration it reads by. `lab.yaml` names the two switches:

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

## 4. Read a device

```powershell
Get-SnmpValue -Target core-1 -Object sysName.0, sysDescr.0, sysUpTime.0
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             sysDescr.0                   Fathom lab switch
core-1             sysUpTimeInstance            3.04:05:06
```

Each row is a **sample** (`SnmpVariableSample`) with a typed `Value` that casts to what you need —
`[timespan]` for TimeTicks, `[long]` for a counter, `[string]` for text — so it composes with the rest of
PowerShell.

## 5. Read a table

A table read yields one object per row with a property per column, so the shell's own verbs choose the columns:

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Format-Table -Property ifDescr, ifOperStatus, ifInOctets
```

```Output
ifDescr ifOperStatus ifInOctets
------- ------------ ----------
Gi1/0/1 up              5242880
Gi1/0/2 down                  0
```

## 6. Ask every device at once

The context's tree pipes into any device cmdlet. `Test-SnmpTarget` pings each device and asks it its name:

```powershell
(Get-FathomContext).Environments | Test-SnmpTarget | Sort-Object -Property SysName | Format-Table -Property Target, Answers, SysName, UpTime
```

```Output
Target Answers SysName UpTime
------ ------- ------- ------
core-1    True core-1  3.04:05:06
core-2    True core-2  3.04:05:06
```

When you are done, press Ctrl+C in the lab's terminal.

## Next steps

- [Fathom for PowerShell](../powershell/index.md) — the numbered path, from this lab to the configuration file.
- [PowerShell cookbook](../powershell/cookbook.md) — one task per recipe, against the same lab.
- [Cmdlet reference](../../powershell/Fathom.md) — every cmdlet and parameter.

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).
It is provided **"as is", without warranty of any kind**, and you use it **at your own risk**.
