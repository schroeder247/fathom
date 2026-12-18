---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomEnvironment.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomEnvironment

## SYNOPSIS

The environments the context holds.

## SYNTAX

```
Get-FathomEnvironment [[-Name] <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomEnvironment lists the environments the context holds, every one or those whose names match -Name (wildcards allowed), as the context now has them: credentials withheld, each with its Name and its Context. Pipe one into Set-FathomEnvironment or Remove-FathomEnvironment to change it.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-FathomEnvironment | Format-Table -Property Name, Community, Timeout, Retries
```

```Output
Name Community Timeout  Retries
---- --------- -------  -------
lab  ***       00:00:02       1
```

The lab's one environment; its community is withheld.

### EXAMPLE 2
```powershell
(Get-FathomEnvironment -Name lab).Scopes.Keys
```

```Output
dc-a
```

What is beneath it, by name.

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

### Fathom.FathomEnvironmentOptions

## RELATED LINKS

[Add-FathomEnvironment](Add-FathomEnvironment.md)

[Set-FathomEnvironment](Set-FathomEnvironment.md)

[Remove-FathomEnvironment](Remove-FathomEnvironment.md)
