<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 11. Compare and test

Two questions close the path: what changed between two reads, and which devices answer at all. The first
is `Compare-SnmpValue`; the second is `Test-SnmpTarget`.

## Prerequisites

- The lab is running and the session's config is the lab's, as in
  [step 9](09-config-files.md): `Set-FathomConfig -Path ./samples/Lab/lab.yaml`.
- [Step 4](04-write-safely.md): `Set-SnmpValue` and `-Confirm:$false`.

## What changed

`Compare-SnmpValue` takes two reads the way `Compare-Object` takes two sets of objects, with the same
parameter names. Here core-1's `system` group is read, one object is written, and the group is read again:

```powershell
$before = Invoke-SnmpWalk -Target core-1 -Subtree system
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 9' -Confirm:$false | Out-Null
Compare-SnmpValue -ReferenceObject $before -DifferenceObject (Invoke-SnmpWalk -Target core-1 -Subtree system)
```

```Output
Name                         Reference                SideIndicator Difference
----                         ---------                ------------- ----------
sysLocation.0                dc-a, rack 4             <>            dc-a, rack 9
```

Each side is folded into one instant through the config's MIB and the two are compared object by object, one
row per difference. `<>` means both reads hold the object with different values; `<=` is an object only the
reference holds (a row that went), `=>` one only the difference holds (an interface that appeared). Nothing
printed means nothing changed.

## Two devices side by side

The same comparison works across devices: two switches that should be built alike, their `ifTable` read
and compared, object by object (`-AsList`). The reads are keyed by OID, so a row of core-1 is compared with the row of core-2 at the same
index:

```powershell
Compare-SnmpValue (Invoke-SnmpWalk -Target core-1 -Subtree ifTable -AsList) (Invoke-SnmpWalk -Target core-2 -Subtree ifTable -AsList)
```

```Output
Name                         Reference                SideIndicator Difference
----                         ---------                ------------- ----------
ifDescr.1                    Gi1/0/1                  <>            Gi1/0/24
ifDescr.2                    Gi1/0/2                  <>            Gi1/0/23
ifOperStatus.2               down                     <>            up
ifInOctets.1                 5242880                  <>            7340032
ifInOctets.2                 0                        <>            1048576
ifOutOctets.1                2621440                  <>            3670016
ifOutOctets.2                0                        <>            524288
```

The port names differ, as they should; so do the counters, and so does `ifOperStatus.2`: core-1's second
port is down and core-2's is up. A counter that moved is a difference too. `-ExcludeCounter` leaves the
`Counter32` and `Counter64` objects out, so what is left is config drift rather than traffic:

```powershell
Compare-SnmpValue (Invoke-SnmpWalk -Target core-1 -Subtree ifTable -AsList) (Invoke-SnmpWalk -Target core-2 -Subtree ifTable -AsList) -ExcludeCounter
```

```Output
Name                         Reference                SideIndicator Difference
----                         ---------                ------------- ----------
ifDescr.1                    Gi1/0/1                  <>            Gi1/0/24
ifDescr.2                    Gi1/0/2                  <>            Gi1/0/23
ifOperStatus.2               down                     <>            up
```

A recording compares the same way: `Import-SnmpRecording` reads one back as a side, so a device is compared
with the way it was when [Export-SnmpRecording](../../powershell/Export-SnmpRecording.md) recorded it.

## Is it up?

`Test-SnmpTarget` follows PowerShell's `Test-*` rule: a device that does not answer is the *answer*, not a
failure of the command. It pings the host, then reads `sysName.0` from the agent through the config's own
channel factory, so a target that answers here is one the config's polls will reach.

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

Every target of the config, one line each, none of them a failure. The config here adds a third target
where nothing listens:

```powershell
New-FathomConfig | Set-FathomConfig
Add-FathomEnvironment -Name lab -Community public -Timeout 1s -Retries 0 | Out-Null
Add-SnmpTarget -Name core-1 -Address 127.0.0.1:1161 -Environment lab -Scope dc-a | Out-Null
Add-SnmpTarget -Name core-2 -Address 127.0.0.1:1162 -Environment lab -Scope dc-a | Out-Null
Add-SnmpTarget -Name edge-9 -Address 127.0.0.1:1 -Environment lab -Scope dc-a | Out-Null
(Get-FathomConfig).Environments | Test-SnmpTarget | Sort-Object -Property Target | Format-Table -Property Target, Reachable, Answers, SysName, Error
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

The config those cmdlets wrote, as a file says it:

```powershell
(Get-FathomConfig).Options | Export-FathomConfig -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
      Timeout: 00:00:01
      Retries: 0
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
            edge-9:
              Address: 127.0.0.1:1
```

## Next steps

- [12. Build a config in the shell](12-build-a-config.md): the config a verb at a time.
- Reference: [Compare-SnmpValue](../../powershell/Compare-SnmpValue.md) ·
  [Test-SnmpTarget](../../powershell/Test-SnmpTarget.md) ·
  [Invoke-SnmpWalk](../../powershell/Invoke-SnmpWalk.md)
