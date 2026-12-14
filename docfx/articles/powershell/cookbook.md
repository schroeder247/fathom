<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# PowerShell cookbook

Short recipes for the things an administrator does with Fathom at a prompt, one task each. Every recipe
runs, in order, against the two-switch lab below, and the output under it is what that run printed: the
build runs this page (`DocumentationExampleTests`), so a recipe that stops working fails the build.

> [!WARNING]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided as is,
> without warranty; use it at your own risk. Try a recipe against the lab before you point it at a
> production device — the write recipes change a device's live configuration.

## Prerequisites

- The repository is built and the module imported, as in [step 0](00-install-and-lab-agent.md):
  `Import-Module ./src/Fathom.Snmp.PowerShell/bin/Debug/net10.0/Fathom.Snmp.psd1`, in PowerShell 7.6 or later.
- The lab is running in a second terminal, from the repository root:

  ```bash
  dotnet run --project samples/Lab
  ```

  It serves two switches on loopback until Ctrl+C: **core-1** on `127.0.0.1:1161` and **core-2** on
  `127.0.0.1:1162`, community `public`. Each answers SNMPv2-MIB, IF-MIB, LLDP-MIB and IP-MIB, says over
  LLDP that its first port is cabled to the other, and holds one ARP entry. They also route: OSPF and IS-IS to
  each other, iBGP between their loopbacks, and two upstream BGP sessions on core-1, one of them down.
- The PowerShell prompt is at the repository root too, so `./samples/Lab/lab.yaml` resolves.

## Recipes

**Start**
- [1. Point the session at the lab](#1-point-the-session-at-the-lab)

**Read**
- [2. Read one value by name](#2-read-one-value-by-name)
- [3. Read several values in one request](#3-read-several-values-in-one-request)
- [4. Use a value as a number, a string or a time](#4-use-a-value-as-a-number-a-string-or-a-time)
- [5. Read the same object from every device](#5-read-the-same-object-from-every-device)
- [6. Read a device the context does not name](#6-read-a-device-the-context-does-not-name)

**Walk and tables**
- [7. Walk a subtree](#7-walk-a-subtree)
- [8. Read a table as rows](#8-read-a-table-as-rows)
- [9. Find the ports that are down](#9-find-the-ports-that-are-down)
- [10. Save a table as CSV](#10-save-a-table-as-csv)

**Check**
- [11. Is it up, and is it an agent](#11-is-it-up-and-is-it-an-agent)
- [12. Check a list of hosts from a spreadsheet](#12-check-a-list-of-hosts-from-a-spreadsheet)

**Write**
- [13. Preview a write, then make it](#13-preview-a-write-then-make-it)

**The MIB**
- [14. What is this object](#14-what-is-this-object)
- [15. Turn a name into an OID and back](#15-turn-a-name-into-an-oid-and-back)

**The configuration**
- [16. Build a configuration a verb at a time](#16-build-a-configuration-a-verb-at-a-time)
- [17. Save the configuration to a file, and open it again](#17-save-the-configuration-to-a-file-and-open-it-again)

**Explore the network**
- [18. What does each device say it is](#18-what-does-each-device-say-it-is)
- [19. Who is on the other end of each cable](#19-who-is-on-the-other-end-of-each-cable)
- [20. Every cable in the lab](#20-every-cable-in-the-lab)
- [21. Which address is at which MAC](#21-which-address-is-at-which-mac)
- [22. Walk the lab as a drive](#22-walk-the-lab-as-a-drive)

**Watch**
- [23. Watch values as they are polled](#23-watch-values-as-they-are-polled)

**Credentials and templates**
- [24. Turn an SNMPv3 passphrase into a key](#24-turn-an-snmpv3-passphrase-into-a-key)
- [25. Export a monitoring template](#25-export-a-monitoring-template)

## 1. Point the session at the lab

The session's **context** is the configuration it reads by: which devices exist, what they are called and how
to reach them. `lab.yaml` declares the lab's two switches under the environment `lab`, scope `dc-a`;
[recipe 16](#16-build-a-configuration-a-verb-at-a-time) builds the same switches without a file, and
[recipe 17](#17-save-the-configuration-to-a-file-and-open-it-again) shows the YAML they are.

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
(Get-FathomContext).Environments.Targets | Select-Object -Property Name
```

```Output
Name
----
core-1
core-2
```

## 2. Read one value by name

```powershell
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
```

## 3. Read several values in one request

Several objects are one GET, so they cost one round trip.

```powershell
Get-SnmpValue -Target core-1 -Object sysName, sysLocation, sysUpTime
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
core-1             sysLocation                  dc-a, rack 4
core-1             sysUpTime                    3.04:05:06.00
```

## 4. Use a value as a number, a string or a time

`Value` is already the .NET value it reads as: a counter a number, TimeTicks a timespan, text a string.

```powershell
$upTime = Get-SnmpValue -Target core-1 -Object sysUpTime
$octets = Get-SnmpValue -Target core-1 -Object ifInOctets.1
"core-1 has been up {0:N0} hours" -f $upTime.Value.TotalHours
"port 1 has received {0:N0} MB" -f ($octets.Value / 1MB)
```

```Output
core-1 has been up 76 hours
port 1 has received 5 MB
```

## 5. Read the same object from every device

The context's tree pipes into a read: every target beneath it answers, side by side.

```powershell
(Get-FathomContext).Environments | Get-SnmpValue -Object sysLocation | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysLocation                  dc-a, rack 4
core-2             sysLocation                  dc-a, rack 5
```

## 6. Read a device the context does not name

An address works anywhere a name does; the community is `public` unless you say otherwise.

```powershell
Get-SnmpValue -Target 127.0.0.1:1162 -Object sysName -Community public
```

```Output
Target             Object                       Value
------             ------                       -----
127.0.0.1:1162    sysName                      core-2
```

## 7. Walk a subtree

```powershell
Invoke-SnmpWalk -Target core-1 -Subtree system | Select-Object -First 6
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysDescr                     Fathom lab switch
core-1             sysObjectID                  linux
core-1             sysUpTime                    3.04:05:06.00
core-1             sysContact                   noc@example.net
core-1             sysName                      core-1
core-1             sysLocation                  dc-a, rack 4
```

## 8. Read a table as rows

Each row is one object with a property per column.

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Format-Table -Property ifIndex, ifDescr, ifSpeed, ifOperStatus
```

```Output
IfIndex IfDescr    IfSpeed IfOperStatus
------- -------    ------- ------------
      1 Gi1/0/1 1000000000           Up
      2 Gi1/0/2 1000000000         Down
```

## 9. Find the ports that are down

```powershell
(Get-FathomContext).Environments | Get-SnmpTable -Table ifTable | Where-Object -Property ifOperStatus -NE -Value up | Format-Table -Property Target, ifDescr, ifOperStatus
```

```Output
Target IfDescr IfOperStatus
------ ------- ------------
core-1 Gi1/0/2         Down
```

## 10. Save a table as CSV

```powershell
Get-SnmpTable -Target core-2 -Table ifTable | Select-Object -Property Target, ifDescr, ifInOctets | Export-Csv -Path ./ports.csv
Get-Content -Path ./ports.csv
```

```Output
"Target","IfDescr","IfInOctets"
"core-2","Gi1/0/24","7340032"
"core-2","Gi1/0/23","1048576"
```

## 11. Is it up, and is it an agent

A probe pings the host, then asks the agent for its name. It never fails: a device that does not answer
is the answer.

```powershell
Test-SnmpTarget -Target core-1 | Format-List -Property Target, Reachable, Answers, SysName
```

```Output
Target    : core-1
Reachable : True
Answers   : True
SysName   : core-1
```

## 12. Check a list of hosts from a spreadsheet

A row's `Address` column (or `Target`, `ComputerName`, `IPAddress`, …) names the device. The hosts are
probed side by side and answer in whatever order they finish, so sort when the order matters.

```powershell
Set-Content -Path ./hosts.csv -Value "Address`n127.0.0.1:1161`n127.0.0.1:1162`n127.0.0.1:1"
Import-Csv -Path ./hosts.csv | Test-SnmpTarget -Timeout 1s | Sort-Object -Property SysName | Format-Table -Property Target, Answers, SysName
```

```Output
Target          Answers SysName
------          ------- -------
127.0.0.1:1       False
127.0.0.1:1161    True core-1
127.0.0.1:1162    True core-2
```

## 13. Preview a write, then make it

`-WhatIf` says what a write would do; `-Confirm:$false` makes it without asking.

```powershell
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 7' -WhatIf
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 7' -Confirm:$false
Get-SnmpValue -Target core-1 -Object sysLocation
```

```Output
What if: Performing the operation "Set SNMP value" on target "core-1 sysLocation.0".

Target             Object                       Value
------             ------                       -----
core-1             sysLocation                  dc-a, rack 7
core-1             sysLocation                  dc-a, rack 7
```

## 14. What is this object

The MIB's definition by name: its module, kind, syntax and access. Its OID is the next recipe's.

```powershell
Get-SnmpMibNode -Name ifInOctets
```

```Output
Name                       Module               Kind       Syntax           Access
----                       ------               ----       ------           ------
ifInOctets                 IF-MIB,RFC1213-MIB   Column     Counter32        ReadOnly
```

## 15. Turn a name into an OID and back

```powershell
Resolve-SnmpName -Name ifDescr.2
Resolve-SnmpName -Name 1.3.6.1.2.1.1.5.0
```

```Output
1.3.6.1.2.1.2.2.1.2.2
sysName.0
```

## 16. Build a configuration a verb at a time

Each verb writes one part of the configuration and hands it down the pipeline; the result sets the context
like a file would, and [recipe 17](#17-save-the-configuration-to-a-file-and-open-it-again) writes it as the YAML a
file says.

```powershell
$configuration = New-FathomConfiguration |
    Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1 |
    Add-FathomScope -Environment lab -Path dc-a
$switches = @(
    [pscustomobject]@{ Name = 'core-1'; Address = '127.0.0.1:1161'; Tags = @{ role = 'core' } }
    [pscustomobject]@{ Name = 'core-2'; Address = '127.0.0.1:1162'; Tags = @{ role = 'core' } }
)
$switches | Add-SnmpTarget -Configuration $configuration -Environment lab -Scope dc-a | Out-Null
Set-FathomContext -Properties $configuration
Get-SnmpValue -Target core-2 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-2             sysName                      core-2
```

## 17. Save the configuration to a file, and open it again

A configuration written to a file carries no community or passphrase unless you ask for them with
`-IncludeSecret`; the file is meant to be committed and shared.

```powershell
$configuration | Export-FathomConfiguration -Path ./lab-copy.yaml
Get-Content -Path ./lab-copy.yaml
$configuration | Export-FathomConfiguration -Path ./lab-copy.yaml -IncludeSecret
Set-FathomContext -Path ./lab-copy.yaml
Get-SnmpValue -Target core-1 -Object sysName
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
            Tags:
              role: core
          - Address: 127.0.0.1:1162
            Name: core-2
            Tags:
              role: core

Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
```

## 18. What does each device say it is

```powershell
Get-SnmpIdentity | Format-Table -Property Target, Vendor, ObjectId, Modules
```

```Output
Target Vendor  ObjectId                Modules
------ ------  --------                -------
core-1 netSnmp 1.3.6.1.4.1.8072.3.2.10 {IF-MIB, IP-MIB, LLDP-MIB}
core-2 netSnmp 1.3.6.1.4.1.8072.3.2.10 {IF-MIB, IP-MIB, LLDP-MIB}
```

## 19. Who is on the other end of each cable

```powershell
Get-SnmpNeighbor -Target core-1 | Format-List -Property Local, SystemName, PortId, ChassisId
```

```Output
Local      : core-1:Gi1/0/1
SystemName : core-2
PortId     : Gi1/0/24
ChassisId  : 00:1A:2B:00:00:02
```

## 20. Every cable in the lab

```powershell
Get-SnmpLink -Scope lab
```

```Output
A                            B                            Source
-                            -                            ------
core-1:Gi1/0/1               core-2:Gi1/0/24              lldp
```

## 21. Which address is at which MAC

```powershell
Get-SnmpArpEntry -Target core-1
```

```Output
Target             Address                                  PhysicalAddress   Interface      State
------             -------                                  ---------------   ---------      -----
core-1             10.40.0.9                                001A2B000009      Gi1/0/1        Reachable
```

## 22. Walk the lab as a drive

The context is also the `Fathom:` drive: environments, scopes and devices are folders, and beneath a device
the MIB modules it implements, its neighbours and its ARP cache.

```powershell
Get-ChildItem -Path Fathom:\lab\dc-a -Name
Get-ChildItem -Path Fathom:\lab\dc-a\core-1 -Name
Get-ChildItem -Path Fathom:\lab\dc-a\core-1\neighbors -Name
```

```Output
core-1
core-2
neighbors
arp
IF-MIB
IP-MIB
LLDP-MIB
core-2
```

## 23. Watch values as they are polled

A `Watches` section in the configuration starts polling; `Watch-SnmpValue` shows the samples as they arrive, and
`-First` stops it.

```powershell
$properties = @{
    Environments = @{ lab = @{ Community = 'public'; Targets = @(@{ Name = 'core-1'; Address = '127.0.0.1:1161' }) } }
    Watches      = @{ system = @{ Objects = @('sysName'); Interval = '1s' } }
}
Set-FathomContext -Properties $properties
Watch-SnmpValue -First 1
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
```

The same configuration as a file says it:

```powershell
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
      Targets:
      - Address: 127.0.0.1:1161
        Name: core-1
  Watches:
    system:
      Objects:
      - sysName
      Interval: 00:00:01
```

## 24. Turn an SNMPv3 passphrase into a key

RFC 3414 expands a passphrase to a key before any engine is involved; that key, not the passphrase, is what a
secret store should hold. Whoever holds it authenticates as the user, so the screen never shows it: the object holds
it, for the secret store.

```powershell
$passphrase = ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force
$key = ConvertTo-SnmpUsmKey -Passphrase $passphrase -Auth HmacSha256
$key
$key.AuthKey
```

```Output
Auth         Priv     Keys
----         ----     ----
HmacSha256            AuthKey (32 bytes, withheld)
C053D90769E3867D14A70DE15F69BC2E500F77F5CEDC2CD8B32A8FB1B60A4DC6
```

## 25. Export a monitoring template

A template for what a device implements, ready to import into Zabbix.

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
(Export-SnmpTemplate -Target core-1 -TemplateName 'Lab switch') -split "`n" | Select-Object -First 12
```

```Output
zabbix_export:
  version: "6.4"
  template_groups:
  - uuid: 4e6527b7d8214d7e92ebc09f6bbc44e9
    name: Templates/Fathom
  templates:
  - uuid: b23ff533e4dc4ae3a35592b29403dba9
    template: Lab switch
    name: Lab switch
    groups:
    - name: Templates/Fathom
    items:
```

## Next steps

- [The cmdlet reference](../../powershell/Fathom.md): every cmdlet, every parameter, with examples run
  against the same lab.
- [about_Fathom](../../powershell/about_Fathom.md): the rules every cmdlet shares, including which target a
  call addresses.
- [Fathom for PowerShell](index.md): the numbered learning path.
