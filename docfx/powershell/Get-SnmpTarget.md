---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpTarget.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpTarget

## SYNOPSIS

The targets the context holds.

## SYNTAX

```
Get-SnmpTarget [[-Name] <String[]>] [-Environment <String>] [-Scope <String>] [-Context <FathomContext>]
 [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpTarget lists the targets the configuration declares, at every depth, as the context now has them: each with its Name, Environment, Scope and Context, credentials withheld. These are the configuration's words; `(Get-FathomContext).Environments.Targets` is the tree the context composed from them. Pipe one into Set-SnmpTarget, Remove-SnmpTarget or a read.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-SnmpTarget | Format-Table -Property Name, Environment, Scope, Address
```

```Output
Name   Environment Scope Address
----   ----------- ----- -------
core-1 lab         dc-a  127.0.0.1:1161
core-2 lab         dc-a  127.0.0.1:1162
```

Every target the configuration declares, and where.

### EXAMPLE 2
```powershell
Get-SnmpTarget -Name core-* -Scope dc-a | Get-SnmpValue -Object sysName | Format-Table -Property Target, Object, Value
```

```Output
Get-SnmpValue: Cannot validate argument on parameter 'Retries'. The argument is null, empty, or an element of the argument collection contains a null value. Supply a collection that does not contain any null values and then try the command again.
Get-SnmpValue: Cannot validate argument on parameter 'Retries'. The argument is null, empty, or an element of the argument collection contains a null value. Supply a collection that does not contain any null values and then try the command again.
```

A target pipes into a read by its name.

## PARAMETERS

### -Name
The names or patterns (`core-*`). Every target when not given.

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

### -Environment
Only the targets in this environment.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Scope
Only the targets in this scope and beneath it, by its path under the environment.

```yaml
Type: String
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

### System.String
A name, by property name.

## OUTPUTS

### Fathom.SnmpTargetOptions

## RELATED LINKS

[Add-SnmpTarget](Add-SnmpTarget.md)

[Set-SnmpTarget](Set-SnmpTarget.md)

[Remove-SnmpTarget](Remove-SnmpTarget.md)
