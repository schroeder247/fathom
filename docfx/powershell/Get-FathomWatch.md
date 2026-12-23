---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomWatch.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomWatch

## SYNOPSIS

The watches the config holds.

## SYNTAX

```
Get-FathomWatch [[-Name] <String[]>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomWatch lists the watches the config holds, every one or those whose names match -Name (wildcards allowed), as the config now has them: credentials withheld, each with its Name and its Config. Pipe one into Set-FathomWatch or Remove-FathomWatch to change it.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomWatch -Name names -Where 'Object.Name == "sysName.0"' | Out-Null
Add-FathomWatch -Name uptime -Where 'Object.Name == "sysUpTimeInstance"' | Out-Null
Get-FathomWatch | Format-Table -Property Name, Where
```

```Output
Name   Where
----   -----
names  Object.Name == "sysName.0"
uptime Object.Name == "sysUpTimeInstance"
```

Both watches, by name.

## PARAMETERS

### -Name
The names or patterns (`core-*`). Every one when not given.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: True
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

### System.String
A name, by property name.

## OUTPUTS

### Fathom.FathomWatchOptions

## RELATED LINKS

[Add-FathomWatch](Add-FathomWatch.md)

[Set-FathomWatch](Set-FathomWatch.md)

[Remove-FathomWatch](Remove-FathomWatch.md)
