---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomWatch.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomWatch

## SYNOPSIS

The watches the context holds.

## SYNTAX

```
Get-FathomWatch [[-Name] <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomWatch lists the watches the context holds, every one or those whose names match -Name (wildcards allowed), as the context now has them: credentials withheld, each with its Name and its Context. Pipe one into Set-FathomWatch or Remove-FathomWatch to change it.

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

### System.String
A name, by property name.

## OUTPUTS

### Fathom.FathomWatchOptions

## RELATED LINKS

[Add-FathomWatch](Add-FathomWatch.md)

[Set-FathomWatch](Set-FathomWatch.md)

[Remove-FathomWatch](Remove-FathomWatch.md)
