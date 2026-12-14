---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-SnmpIdentify.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-SnmpIdentify

## SYNOPSIS

Write the configuration's Identify section: when the tree asks its devices what they are.

## SYNTAX

```
Set-SnmpIdentify [-Every <TimeSpan>] [-Hops <Int32>] [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Set-SnmpIdentify is one of the configuration's verbs (New-FathomConfiguration, Add-FathomEnvironment, Add-FathomWatch and the rest): it writes the configuration's `Identify:` section and hands the configuration on down the pipeline. Given no -Configuration it starts a new one.

A configuration with an Identify section asks every device what it is when its context starts: one read of `sysObjectID` and `sysORTable` per target, recorded on the target as its Identity (the product, the vendor and the modules the agent says it implements). A policy's `Implements("LLDP-MIB")` selects on what that pass recorded, and the tree is composed again with it. Where a scope discovers its targets from a seed's neighbours — over LLDP (`Discover: lldp://...`) or a routing protocol (`ospf://...`, `bgp://...`, `isis://...`) — the same pass explores -Hops hops out instead. With -Every the pass runs again on that period, so a device whose firmware changed is seen; without it, once. A read never sends these requests itself: only this section does.

The section is written whole: each call replaces the Identify section the configuration had, so a -Hops given without -Every leaves no period.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$configuration = Set-SnmpIdentify
$configuration.Identify
```

```Output
Every Hops
----- ----
         1
```

A new configuration with an Identify section: identify once, at start, one hop out.

### EXAMPLE 2
```powershell
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml | Set-SnmpIdentify
Set-FathomContext -Properties $configuration
$deadline = (Get-Date).AddSeconds(5)
while ((Get-FathomContext).Environments.Targets.Target | Where-Object -FilterScript { -not $_.Identity }) {
    if ((Get-Date) -gt $deadline) { break }
    Start-Sleep -Milliseconds 100
}
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, Identity
```

```Output
Name   Identity
----   --------
core-1 linux (netSnmp): IF-MIB, IP-MIB, LLDP-MIB
core-2 linux (netSnmp): IF-MIB, IP-MIB, LLDP-MIB
```

The lab's configuration, identified when its context starts: both switches say what they are and which modules they implement.

### EXAMPLE 3
```powershell
(Get-FathomContext).Environments.Targets['core-1'].Target.Identity | Format-List -Property Model, Vendor, Enterprise, Description, Modules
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
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml | Set-SnmpIdentify
$configuration = $configuration | Add-FathomPolicy -Name lldp-capable -When 'Implements("LLDP-MIB")' -Effect Append -Add @{ Tags = @{ lldp = 'yes' } }
Set-FathomContext -Properties $configuration
$deadline = (Get-Date).AddSeconds(5)
while ((Get-FathomContext).Environments.Targets.Target | Where-Object -FilterScript { -not $_.Tags['lldp'] }) {
    if ((Get-Date) -gt $deadline) { break }
    Start-Sleep -Milliseconds 100
}
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, @{ Name = 'lldp'; Expression = { $_.Tags['lldp'] } }
```

```Output
Name   lldp
----   ----
core-1 yes
core-2 yes
```

A policy that selects on what a device said: once identified, every target that implements LLDP-MIB carries the tag.

### EXAMPLE 5
```powershell
New-FathomConfiguration | Set-SnmpIdentify -Every 1h -Hops 2 | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Identify:
    Every: 01:00:00
    Hops: 2
```

Ask again every hour, and follow each neighbour source (`lldp://`, `ospf://`, `bgp://`, `isis://`) two hops out: the section as a file writes it.

## PARAMETERS

### -Every
How often to identify again, so a device whose firmware changed is seen. An interval: seconds (`3600`), a number with a unit (`1h`, `30m`), or a timespan (`01:00:00`). When not given, the pass runs once, when the context starts.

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
How many hops out an exploration follows from each neighbour source's seed (`lldp://`, `ospf://`, `bgp://`, `isis://`) a scope discovers from. 1 to 16, refused at binding otherwise (as the configuration refuses `Identify:Hops` outside that range at start); 1 when not given.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 1
Accept pipeline input: False
Accept wildcard characters: False
```

### -Configuration
The configuration to write, usually from the pipeline (New-FathomConfiguration, Import-FathomConfiguration, another verb). A new configuration when none is given.

```yaml
Type: FathomConfiguration
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### Fathom.FathomConfiguration
The configuration to write.

## OUTPUTS

### Fathom.FathomConfiguration
The same configuration, with its Identify section written.

## NOTES

Identification starts with the context. A configuration carrying the section, set with `Set-FathomContext -Properties` or `-Path`, identifies its targets as its context starts; writing the section into the running context in place (`Set-FathomContext -Identify @{ Hops = 1 }`) records it in the configuration but starts no pass.

The -Hops range (1 to 16) is enforced twice: by the parameter at binding, and by the configuration's validation when a context starts, so `Identify:Hops` written as 0 or 20 in a file or a hashtable is refused naming the key.

## RELATED LINKS

[New-FathomConfiguration](New-FathomConfiguration.md)

[Set-FathomContext](Set-FathomContext.md)

[Export-FathomConfiguration](Export-FathomConfiguration.md)

[about_Fathom](about_Fathom.md)
