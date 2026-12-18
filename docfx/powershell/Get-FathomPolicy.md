---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomPolicy.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomPolicy

## SYNOPSIS

The policies the context holds.

## SYNTAX

```
Get-FathomPolicy [[-Name] <String[]>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomPolicy lists the policies the context holds, every one or those whose names match -Name (wildcards allowed), as the context now has them: credentials withheld, each with its Name and its Context. Pipe one into Set-FathomPolicy or Remove-FathomPolicy to change it.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomPolicy -Name off -When 'Name == "core-2"' -Effect Deny | Out-Null
Add-FathomPolicy -Name lldp -When 'Implements("LLDP-MIB")' -Effect Append -Add @{ Variables = 'lldpRemTable' } | Out-Null
Get-FathomPolicy | Format-Table -Property Name, Effect, When
```

```Output
Name Effect When
---- ------ ----
lldp Append Implements("LLDP-MIB")
off    Deny Name == "core-2"


WARNING: Fathom:Policies:off: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:lldp: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

Both policies; neither is in force until a level assigns it.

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

### Fathom.FathomPolicyOptions

## RELATED LINKS

[Add-FathomPolicy](Add-FathomPolicy.md)

[Set-FathomPolicy](Set-FathomPolicy.md)

[Remove-FathomPolicy](Remove-FathomPolicy.md)
