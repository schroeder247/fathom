<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 11. Compare and test

Two questions close the path: what changed between two reads, and which devices answer at all. The first
is one **variable set** compared with another; the second is `Test-SnmpTarget`.

## Prerequisites

- The lab is running and the session's context is the lab's configuration, as in
  [step 9](09-config-files.md): `Set-FathomContext -Path ./samples/Lab/lab.yaml`.
- [Step 4](04-write-safely.md): `Set-SnmpValue` and `-Confirm:$false`.

## What changed

A walk is samples. `SnmpVariableSet.From` folds them into one device's variables at one instant, and `Diff`
compares two instants. Here core-1's `system` group is read, one object is written, and the group is read
again:

```powershell
$mib = (Get-FathomContext).Mib
$before = [Fathom.SnmpVariableSet]::From([Fathom.SnmpVariableSample[]]@(Invoke-SnmpWalk -Target core-1 -Subtree system), $mib, $null)
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 9' -Confirm:$false | Out-Null
$after = [Fathom.SnmpVariableSet]::From([Fathom.SnmpVariableSample[]]@(Invoke-SnmpWalk -Target core-1 -Subtree system), $mib, $null)
$diff = $before.Diff($after)
$diff.IsEmpty
$diff.Changed | Format-Table -Property Name, From, To
```

```Output
False

Name          From         To
----          ----         --
sysLocation.0 dc-a, rack 4 dc-a, rack 9
```

The diff is the SDK's `SnmpVariableDiff`: `Changed` holds the objects both instants have with different
values, `Added` and `Removed` the ones only one of them has (an interface that appeared, a row that went).
A counter that moved is a change too; leave the counters out of the subtree, or filter them, when you want
configuration drift rather than traffic.

## Two devices side by side

The same comparison works across devices: two switches that should be built alike, their `ifTable` read
and diffed object by object. The two instants are keyed by OID, so a row of core-1 is compared with the row
of core-2 at the same index:

```powershell
$core1 = [Fathom.SnmpVariableSet]::From([Fathom.SnmpVariableSample[]]@(Invoke-SnmpWalk -Target core-1 -Subtree ifTable), $mib, $null)
$core2 = [Fathom.SnmpVariableSet]::From([Fathom.SnmpVariableSample[]]@(Invoke-SnmpWalk -Target core-2 -Subtree ifTable), $mib, $null)
$core1.Diff($core2).Changed | Format-Table -Property Name, From, To
```

```Output
Name           From    To
----           ----    --
ifDescr.1      Gi1/0/1 Gi1/0/24
ifDescr.2      Gi1/0/2 Gi1/0/23
ifOperStatus.2 2       1
ifInOctets.1   5242880 7340032
ifInOctets.2   0       1048576
ifOutOctets.1  2621440 3670016
ifOutOctets.2  0       524288
```

The port names differ, as they should; so do the counters, and so does `ifOperStatus.2`: core-1's second
port is down and core-2's is up.

The shell's own `Compare-Object` answers the same question over the samples, by name and value as text,
and marks which side each line came from:

```powershell
$one = Invoke-SnmpWalk -Target core-1 -Subtree ifOperStatus
$two = Invoke-SnmpWalk -Target core-2 -Subtree ifOperStatus
$name = @{ Name = 'Object'; Expression = { $_.Object.Name } }
$value = @{ Name = 'Value'; Expression = { [string]$_.Value } }
Compare-Object -ReferenceObject ($one | Select-Object -Property $name, $value) -DifferenceObject ($two | Select-Object -Property $name, $value) -Property Object, Value | Sort-Object -Property SideIndicator
```

```Output
Object         Value SideIndicator
------         ----- -------------
ifOperStatus.2 down  <=
ifOperStatus.2 up    =>
```

## Is it up?

`Test-SnmpTarget` follows PowerShell's `Test-*` rule: a device that does not answer is the *answer*, not a
failure of the command. It pings the host, then reads `sysName.0` from the agent through the context's own
channel factory, so a target that answers here is one the context's polls will reach.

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

## Sweep the tree

Every target of the context, one line each, none of them a failure. The configuration here adds a third target
where nothing listens:

```powershell
$properties = @{
    Environments = @{
        lab = @{
            Community = 'public'
            Timeout   = '1s'
            Retries   = 0
            Scopes    = @{
                'dc-a' = @{
                    Targets = @(
                        @{ Name = 'core-1'; Address = '127.0.0.1:1161' }
                        @{ Name = 'core-2'; Address = '127.0.0.1:1162' }
                        @{ Name = 'edge-9'; Address = '127.0.0.1:1' }
                    )
                }
            }
        }
    }
}
Set-FathomContext -Properties $properties
(Get-FathomContext).Environments | Test-SnmpTarget | Sort-Object -Property Target | Format-Table -Property Target, Reachable, Answers, SysName, Error
```

```Output
Target Reachable Answers SysName Error
------ --------- ------- ------- -----
core-1      True    True core-1
core-2      True    True core-2
edge-9      True   False         '127.0.0.1:1' did not answer within 1s
```

The probes run side by side and arrive in whatever order they finish, so the list is sorted by name.
`Where-Object -Property Answers -Not` is the list to chase. A wrong community is silence by the standard and reads the same as a dead agent (a known v3 user with the
wrong passphrase is not: the agent reports the bad digest); the rest of
`Test-SnmpTarget`'s forms are on [its reference page](../../powershell/Test-SnmpTarget.md).

The configuration that `-Properties` set, as a file says it:

```powershell
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:01
      Retries: 0
      Community: '***'
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
          - Address: 127.0.0.1:1
            Name: edge-9
```

## Next steps

- [12. Build a configuration in the shell](12-build-a-configuration.md): the configuration a verb at a time.
- Reference: [Test-SnmpTarget](../../powershell/Test-SnmpTarget.md) ·
  [Invoke-SnmpWalk](../../powershell/Invoke-SnmpWalk.md)
