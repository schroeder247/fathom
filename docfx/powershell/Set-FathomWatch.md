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
 [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Set-FathomWatch says the words given on a watch the config has; -Where not given is left as it was, and a list given (-Sinks, -Rules) is the watch's whole list. A watch the config does not have is an error.

Each noun cmdlet writes the config in place: the whole pipeline is one change, validated as the config would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$config` stays the same object. A config read from a file holds the change over the file until Save-FathomConfig writes it there. It hands back the item as the config now holds it, credentials withheld, with its Name and its Config, so the next noun cmdlet binds them by name.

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
Rules on the samples: `@{ When = 'Value == 2'; Level = 'Warning'; Message = 'port is down' }`; what it says is logged at that level. It is said once when it becomes true of an object, and once when it is over; `For = '5m'` waits until it has been true that long, and `Repeat = '1h'` says it again while it lasts. Given, it is the whole list.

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

### -Config
The config to work in: one New-FathomConfig made, or any other FathomHost. The session's config when not given. An item a noun cmdlet handed back carries its Config, and binds it by name.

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

### Fathom.FathomWatchOptions
The watch as the config holds it.

## RELATED LINKS

[Get-FathomWatch](Get-FathomWatch.md)

[Add-FathomWatch](Add-FathomWatch.md)

[Remove-FathomWatch](Remove-FathomWatch.md)
