---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomWatch.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomWatch

## SYNOPSIS

Change a watch: the words given, over what it said.

## SYNTAX

```
Set-FathomWatch [-Name] <String> [[-Where] <String>] [-Sinks <String[]>] [-Rules <Hashtable[]>]
 [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Set-FathomWatch says the words given on a watch the context has; -Where not given is left as it was, and a list given (-Sinks, -Rules) is the watch's whole list. A watch the context does not have is an error.

Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomWatch -Name ports -Where 'Object.Name == "ifOperStatus"' | Out-Null
Set-FathomWatch -Name ports -Where 'Object.Name == "ifOperStatus" && Scope == "dc-a"' | Format-List -Property Name, Where
```

```Output
Name  : ports
Where : Object.Name == "ifOperStatus" && Scope == "dc-a"
```

The watch narrowed to one scope.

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
Which samples, as a condition over a sample: `Object.Name == "ifOperStatus" && Scope == "dc-a"`, `Tag("role") == "core"`. Every sample when not given. Not given: left as it was.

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
The sinks the watch feeds, by name or as the items Add-FathomSink handed back. Given, it is the whole list.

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
Rules on the samples: `@{ When = 'Value == 2'; Level = 'Warning'; Message = 'port is down' }`; a sample that matches is logged at that level. Given, it is the whole list.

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
The watch as the context holds it.

## RELATED LINKS

[Get-FathomWatch](Get-FathomWatch.md)

[Add-FathomWatch](Add-FathomWatch.md)

[Remove-FathomWatch](Remove-FathomWatch.md)
