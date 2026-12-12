<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 11. Compare and test

Two questions close the path: what changed between two reads, and which devices answer at all. The first
is the shell's own `Compare-Object`; the second is `Test-SnmpTarget`.

## Prerequisites

- The lab is running and the session's context is the lab's configuration, as in
  [step 9](09-config-files.md): `Set-FathomContext -Path ./samples/Lab/lab.yaml`.
- [Step 4](04-write-safely.md): `Set-SnmpValue` and `-Confirm:$false`.

## What changed

A walk is samples, and `Compare-Object` compares two lists of them. Give it each sample's name and value:
`Value` reads as the MIB says (a label, a number, a time), so as text it compares the way you read it. Here
core-1's `system` group is read, one object is written, and the group is read again:

```powershell
$before = Invoke-SnmpWalk -Target core-1 -Subtree system
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 9' -Confirm:$false | Out-Null
$after = Invoke-SnmpWalk -Target core-1 -Subtree system
$fields = @{ Name = 'Object'; Expression = { $_.Object.Name } }, @{ Name = 'Value'; Expression = { [string]$_.Value } }
Compare-Object -ReferenceObject ($before | Select-Object -Property $fields) -DifferenceObject ($after | Select-Object -Property $fields) -Property Object, Value | Sort-Object -Property Object, SideIndicator
```

```Output
Object        Value        SideIndicator
------        -----        -------------
sysLocation.0 dc-a, rack 4 <=
sysLocation.0 dc-a, rack 9 =>
```

`<=` is the value before and `=>` the value after. An object that changed is two lines; one only the later
read has (an interface that appeared) is a `=>` line alone, and one only the earlier read had (a row that
went) a `<=` line alone. An object that didn't change isn't listed, so no output means no change.

A counter that moved is a change too. A sample's `Raw.Type` is its SNMP type, so leaving out the samples
whose type is `Counter32` or `Counter64` before comparing keeps configuration drift and drops traffic. On a
real device `sysUpTime.0` moves as well; leave it out the same way.

## Two devices side by side

The same comparison works across devices: two switches that should be built alike, their `ifTable` read
and compared object by object, the counters left out. The names carry the row's index, so a row of core-1
is compared with the row of core-2 at the same index:

```powershell
$core1 = Invoke-SnmpWalk -Target core-1 -Subtree ifTable | Where-Object -FilterScript { $_.Raw.Type -notin 'Counter32', 'Counter64' }
$core2 = Invoke-SnmpWalk -Target core-2 -Subtree ifTable | Where-Object -FilterScript { $_.Raw.Type -notin 'Counter32', 'Counter64' }
Compare-Object -ReferenceObject ($core1 | Select-Object -Property $fields) -DifferenceObject ($core2 | Select-Object -Property $fields) -Property Object, Value | Sort-Object -Property Object, SideIndicator
```

```Output
Object         Value    SideIndicator
------         -----    -------------
ifDescr.1      Gi1/0/1  <=
ifDescr.1      Gi1/0/24 =>
ifDescr.2      Gi1/0/2  <=
ifDescr.2      Gi1/0/23 =>
ifOperStatus.2 down     <=
ifOperStatus.2 up       =>
```

The port names differ, as they should, and so does `ifOperStatus.2`: core-1's second port is down and
core-2's is up.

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
