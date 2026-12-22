---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomSecretStore.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomSecretStore

## SYNOPSIS

The secret stores the context names.

## SYNTAX

```
Get-FathomSecretStore [[-Name] <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomSecretStore lists the secret stores the context names, every one or those whose names match -Name (wildcards allowed): where each is, never what it holds, each with its Name and its Context. Pipe one into Set-FathomSecretStore or Remove-FathomSecretStore to change it.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomSecretStore -Name ops -Kind environment -Settings @{ Prefix = 'SNMP_' } | Out-Null
Get-FathomSecretStore | Format-Table -Property Name, Kind, Settings
```

```Output
Name Kind        Settings
---- ----        --------
ops  environment {[Prefix, SNMP_]}
```

The one store.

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

### Fathom.FathomSecretStoreOptions

## RELATED LINKS

[Add-FathomSecretStore](Add-FathomSecretStore.md)

[Set-FathomSecretStore](Set-FathomSecretStore.md)

[Remove-FathomSecretStore](Remove-FathomSecretStore.md)
