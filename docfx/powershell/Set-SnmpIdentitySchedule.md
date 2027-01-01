---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-SnmpIdentitySchedule.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-SnmpIdentitySchedule

## SYNOPSIS

Write the config's Identify section: when the tree asks its devices what they are.

## SYNTAX

```
Set-SnmpIdentitySchedule [-Every <TimeSpan>] [-Hops <Int32>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Set-SnmpIdentitySchedule writes the config's `Identify:` section in place, as the noun cmdlets write theirs, and hands the section back as the config now holds it.

A config with an Identify section asks every device what it is when its config starts: one read of `sysObjectID` and `sysORTable` per target, recorded on the target as its Identity (the product, the vendor and the modules the agent says it implements). A policy's `Implements("LLDP-MIB")` selects on what that pass recorded, and the tree is composed again with it. Where a scope discovers its targets from a device (`Discover: lldp://...`, `Discover: arp://...`), the same pass explores -Hops hops out instead. With -Every the pass runs again on that period, so a device whose firmware changed is seen; without it, once. A read never sends these requests itself: only this section does. The pass asks every target, so where a scope discovers from a network (`Discover: 10.0.0.0/24`) it scans that network each time, and where one discovers from an ARP table it asks every machine in it.

Only what is given changes: a -Hops given without -Every keeps the period the config had, and `-Every $null` takes the period out.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-SnmpIdentitySchedule | Format-Table -Property Every, Hops
```

```Output
Every Hops
----- ----
         1
```

An Identify section: identify once, at start, one hop out.

### EXAMPLE 2
```powershell
Set-SnmpIdentitySchedule | Out-Null
$deadline = (Get-Date).AddSeconds(5)
while ((Get-FathomConfig).Environments.Targets.Target | Where-Object -FilterScript { -not $_.Identity }) {
    if ((Get-Date) -gt $deadline) { break }
    Start-Sleep -Milliseconds 100
}
(Get-FathomConfig).Environments.Targets.Target | Format-Table -Property Name, Identity
```

```Output
Name   Identity
----   --------
core-1 linux (netSnmp): IF-MIB, IP-MIB, LLDP-MIB
core-2 linux (netSnmp): IF-MIB, IP-MIB, LLDP-MIB
```

The lab, identified as soon as the section is in: both switches say what they are and which modules they implement.

### EXAMPLE 3
```powershell
(Get-FathomConfig).Environments.Targets['core-1'].Target.Identity | Format-List -Property Model, Vendor, Enterprise, Description, Modules
```

```Output
Model       : linux
Vendor      : netSnmp
Enterprise  : 8072
Description : Fathom lab switch
Modules     : {IF-MIB, IP-MIB, LLDP-MIB}
```

What one target said: the product its `sysObjectID` names, the enterprise it sits under, its `sysDescr`, and the modules its `sysORTable` lists.

### EXAMPLE 4
```powershell
Set-SnmpIdentitySchedule | Out-Null
Add-FathomPolicy -Name lldp-capable -When 'Implements("LLDP-MIB")' -Effect Append -Add @{ Tags = @{ lldp = 'yes' } } | Out-Null
Set-FathomEnvironment -Name lab -Policies lldp-capable | Out-Null
$deadline = (Get-Date).AddSeconds(5)
while ((Get-FathomConfig).Environments.Targets.Target | Where-Object -FilterScript { -not $_.Tags['lldp'] }) {
    if ((Get-Date) -gt $deadline) { break }
    Start-Sleep -Milliseconds 100
}
(Get-FathomConfig).Environments.Targets.Target | Format-Table -Property Name, @{ Name = 'lldp'; Expression = { $_.Tags['lldp'] } }
```

```Output
Name   lldp
----   ----
core-1 yes
core-2 yes


WARNING: Fathom:Policies:lldp-capable: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

A policy that selects on what a device said, assigned to the lab (until then it says once that it is in force nowhere): once identified, every target in it that implements LLDP-MIB carries the tag.

### EXAMPLE 5
```powershell
Set-SnmpIdentitySchedule -Every 1h -Hops 2 | Out-Null
Get-FathomConfig -Effective | Where-Object -Property Key -Like 'Identify:*' | ForEach-Object -Process { '{0} = {1}' -f $_.Key, $_.Value }
```

```Output
Identify:Every = 01:00:00
Identify:Hops = 2
```

Ask again every hour, and follow LLDP two cables out from each `lldp://` seed.

## PARAMETERS

### -Every
How often to identify again, so a device whose firmware changed is seen. An interval: seconds (`3600`), a number with a unit (`1h`, `30m`), or a timespan (`01:00:00`). When not given, the period the config has is kept; with none, the pass runs once, when the config starts.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Hops
How many hops out an exploration follows from each `lldp://` or `arp://` seed a scope discovers from. 1 to 16, refused at binding otherwise (as the config refuses `Identify:Hops` outside that range at start). When not given, what the config says is kept; with nothing there, 1.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Config
The config to work in: one New-FathomConfig made, or any other FathomHost. The session's config when not given. An item that carries a Config property binds it by name.

```yaml
Type: FathomHost
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The session's config
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### None

## OUTPUTS

### Fathom.SnmpIdentifyOptions
The Identify section as the config now holds it.

## NOTES

Identification follows the section: written into the running config it starts a pass then, changed it starts again on the new cadence, removed it stops.

The -Hops range (1 to 16) is enforced twice: by the parameter at binding, and by the config's validation, so `Identify:Hops` written as 0 or 20 in a file or a hashtable is refused naming the key.

## RELATED LINKS

[Set-FathomConfig](Set-FathomConfig.md)

[Export-FathomConfig](Export-FathomConfig.md)

[about_Fathom](about_Fathom.md)
