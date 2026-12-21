---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomWatch.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomWatch

## SYNOPSIS

Put a watch in the context: a named subscription to what the context pulls.

## SYNTAX

```
Add-FathomWatch [-Name] <String> [[-Where] <String>] [-Sinks <String[]>] [-Rules <Hashtable[]>]
 [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomWatch puts a watch in the context: which of the samples the context pulls it takes (-Where), the sinks it feeds (-Sinks), and the rules it logs by (-Rules). A watch never polls; what is pulled is the levels' -Variables. Watch-SnmpValue -Watch reads one in the shell.

A watch the context already has is an error: Set-FathomWatch changes it. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomScope -Environment lab -Path dc-a -Variables sysName, sysUpTime -Interval 1s | Out-Null
Add-FathomWatch -Name names -Where { $_.Object.Name -eq 'sysName.0' } | Out-Null
Watch-SnmpValue -Watch names -First 2 | Sort-Object -Property Target | Format-Table -Property Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
core-2 sysName.0 core-2
```

The scope pulls two objects every second; the watch takes only the names. The scriptblock is stored as the configuration's own text, `string.Equals(Object.Name, "sysName.0", StringComparison.OrdinalIgnoreCase)`: -eq ignores case, as it does in the shell.

### EXAMPLE 2
```powershell
$portDown = @{ When = { $_.Object.Name -like 'ifOperStatus*' -and $_.Value -eq 'down' }; Level = 'Warning'; Message = 'port is down' }
Add-FathomSink -Name audit -Kind log | Out-Null
Add-FathomWatch -Name ports -Where { $_.Scope -eq 'dc-a' } -Sinks audit -Rules $portDown | Format-List -Property Name, Where, Sinks
```

```Output
Name  : ports
Where : string.Equals(Scope, "dc-a", StringComparison.OrdinalIgnoreCase)
Sinks : {audit}


WARNING: Fathom:Sinks:audit: no watch feeds it, so it receives nothing; name it under Sinks: on the watch whose samples it is for
```

A watch that feeds a sink and logs a warning when a port goes down. The sink says once that no watch feeds it, until the watch is in.

## PARAMETERS

### -Name
The watch's name: its key under `Watches:`, and what Watch-SnmpValue -Watch names.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Where
Which samples, as a condition over a sample: a scriptblock over `$_` (`{ $_.Scope -eq 'dc-a' -and $_.Target.Tags.role -eq 'core' }`), stored as the configuration's text, or that text itself (`Scope == "dc-a" && Tag("role") == "core"`). Watch-SnmpValue lists what a scriptblock can say. Every sample when not given.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Sinks
The sinks the watch feeds, by name or as the items Add-FathomSink handed back.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Rules
Rules on the samples: `@{ When = { $_.Value -eq 'down' }; Level = 'Warning'; Message = 'port is down' }`, When a scriptblock or the configuration's text; a sample that matches is logged at that level.

```yaml
Type: Hashtable[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Context
The context to work in: one New-FathomContext made, or any other FathomContext. The session's context when not given. An item a noun cmdlet handed back carries its Context, and binds it by name.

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

## OUTPUTS

### Fathom.FathomWatchOptions
The watch as the context holds it, with its Name and Context.

## RELATED LINKS

[Get-FathomWatch](Get-FathomWatch.md)

[Set-FathomWatch](Set-FathomWatch.md)

[Remove-FathomWatch](Remove-FathomWatch.md)

[Add-FathomSink](Add-FathomSink.md)

[Watch-SnmpValue](Watch-SnmpValue.md)
