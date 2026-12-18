---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Find-SnmpDevice.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Find-SnmpDevice

## SYNOPSIS

Follow the cables: identify every device, and make each lldp:// seed's neighbours targets of the context, that many hops out.

## SYNTAX

```
Find-SnmpDevice [[-Hops] <int>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Find-SnmpDevice explores the context's tree. Each pass identifies every device (as Get-SnmpIdentity does), then, for every scope whose configuration says `Discover: lldp://core-1` (or `lldp://*`, every device already in that scope), reads the seed's LLDP neighbours and makes the first management address each one reports a discovered target of that scope, and the tree composes again. -Hops passes reach that many cables out; the exploration stops early when a pass learns nothing new. It emits the SnmpTarget of every device the tree did not hold before, so a second call that finds nothing new emits nothing.

A discovered target is named by its address and reached on the standard port, 161 (or the Discover's channel port), with the scope's community, version and timeout. A neighbour the tree already holds is recognised and not added again: by the system name LLDP reports, when a target has that name, or by the address and port it would be read at. A seed that names no target in its environment explores nothing and says so in a warning naming it. `Networks` keeps an exploration inside the address space it belongs to, and a neighbour source without it is refused when the configuration binds; a policy's `Deny` over `In(...)` decides what a target may be asked, which is a different question. A context whose configuration names no `lldp://` seed is only identified.

The configuration can follow the cables on its own when the host starts (`Set-SnmpIdentify -Hops`, `Identify:` in the configuration); this cmdlet is the same exploration, on demand.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Find-SnmpDevice
(Get-FathomContext).Environments.Targets['core-1'].Target.Identity.ToString()
```

```Output
linux (netSnmp): IF-MIB, IP-MIB, LLDP-MIB
```

The lab's configuration names no lldp:// seed, so nothing new is found, but every device has been identified.

### EXAMPLE 2
```powershell
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml | Add-FathomScope -Environment lab -Path dc-a -Discover 'lldp://core-1' -Networks '127.0.0.0/8'
Set-FathomContext -Properties $configuration
Find-SnmpDevice
Get-ChildItem -Path Fathom:\lab\dc-a -Name
```

```Output
core-1
core-2
```

With core-1 as a seed, the neighbour it hears is core-2 — LLDP reports that system name — which the configuration already declares on its own port, so nothing new is found and the scope holds the two devices it did.

### EXAMPLE 3
```powershell
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml | Add-FathomScope -Environment lab -Path dc-a -Discover 'lldp://nosuch' -Networks '127.0.0.0/8'
Set-FathomContext -Properties $configuration
Find-SnmpDevice
```

```Output
WARNING: 'lldp://nosuch' names no target in lab, so it explores nothing; the environment holds core-1, core-2
```

A seed that names no target explores nothing, and the warning names it and the targets the environment does hold.

### EXAMPLE 4
```powershell
Find-SnmpDevice -Hops 0
```

```Output
Find-SnmpDevice: Cannot validate argument on parameter 'Hops'. The 0 argument is less than the minimum allowed range of 1. Supply an argument that is greater than or equal to 1 and then try the command again.
```

At least one hop is needed, and at most sixteen: the shell refuses anything else before the cmdlet runs.

## PARAMETERS

### -Hops
How many cables out to follow from each lldp:// seed: one pass per hop, each identifying every device and then reading the seeds' neighbours. 1 to 16; 1 when not given.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: 1
Accept pipeline input: False
Accept wildcard characters: False
```

### -Context
The context to work in: one New-FathomContext made, or any other FathomContext. The session's context when not given. An item that carries a Context property binds it by name.

```yaml
Type: FathomContext
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The session's context
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### None
This cmdlet takes no pipeline input.

## OUTPUTS

### Fathom.Snmp.SnmpTarget
Each target the exploration added to the tree.

## NOTES

The SDK's side is `context.Environments.ExploreAsync(hops)`, which returns how many devices the tree holds afterwards. A device that does not answer while being identified or read for neighbours is logged, not written as an error.

## RELATED LINKS

[Get-SnmpIdentity](Get-SnmpIdentity.md)

[Get-SnmpNeighbor](Get-SnmpNeighbor.md)

[Get-SnmpLink](Get-SnmpLink.md)

[about_Fathom](about_Fathom.md)
