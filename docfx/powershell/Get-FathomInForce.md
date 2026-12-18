---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomInForce.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomInForce

## SYNOPSIS

List what is in force at a device, and the level that put it there.

## SYNTAX

```
Get-FathomInForce [[-Target] <String[]>] [-Kind <FathomInForceKind>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-FathomInForce answers "why is this polled" and "why does this device read with these words". For each device it lists every variable the device pulls and every policy in force there, each with where it was assigned: `environment lab`, `scope lab/dc-a`, `target row`, or `policy deep` for a variable a policy appended. A policy whose `Observed` condition decides when it applies is listed as Armed.

Nothing is in force everywhere by default: a variable or a policy is in force at a device only because a level on its path names it, so what this lists is exactly what the levels above the device said. The answer is the one composition already settled, so it costs no read of the device.

Each entry is the SDK's FathomInForce (Kind, Name, AssignedAt, Objects, Interval, Armed), with the device's name added as Target.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomEnvironment -Name lab -Variables sysUpTime -Interval 30s | Out-Null
Set-FathomScope -Environment lab -Path dc-a -Variables @{ Name = 'ports'; Objects = 'ifOperStatus'; Interval = '10s' } | Out-Null
Get-FathomInForce -Target core-1 | Format-Table -Property Kind, Name, AssignedAt, Objects, Interval
```

```Output
    Kind Name      AssignedAt      Objects        Interval
    ---- ----      ----------      -------        --------
Variable sysUpTime environment lab {sysUpTime}
Variable ports     scope lab/dc-a  {ifOperStatus} 00:00:10
```

The environment pulls sysUpTime and the scope adds the ports; each row says which level said it. sysUpTime says no interval of its own, so it polls at the environment's 30 seconds.

### EXAMPLE 2
```powershell
Add-FathomPolicy -Name slow -When 'Name == "core-2"' -Set @{ Timeout = '1s'; Retries = 3 } | Out-Null
Set-FathomEnvironment -Name lab -Policies slow | Out-Null
Get-FathomInForce -Kind Policy | Format-Table -Property Target, Name, AssignedAt
```

```Output
Target Name AssignedAt
------ ---- ----------
core-2 slow environment lab


WARNING: Fathom:Policies:slow: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

The policy is assigned on the environment and its condition picks core-2, so it is in force there alone. Between the two commands it was assigned nowhere, and said so once.

### EXAMPLE 3
```powershell
Get-SnmpTarget -Environment lab | Get-FathomInForce -Kind Variable | Group-Object -Property Target | Format-Table -Property Name, Count
```

```Output
Name   Count
----   -----
core-1     2
core-2     2
```

Targets pipe in by name, and Group-Object counts what each one pulls.

## PARAMETERS

### -Target
The devices, by their names in the context (`core-1`); wildcards match (`core-*`); every device when not given. Names tab-complete. A string piped in, or the Target or Name property of a piped object, binds here. A name without wildcards that matches no device is an error.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases: Name

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: True
```

### -Kind
Only variables (`Variable`) or only policies (`Policy`).

```yaml
Type: FathomInForceKind
Parameter Sets: (All)
Aliases:
Accepted values: Variable, Policy

Required: False
Position: Named
Default value: None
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

### System.String
A device's name, or an object with a Target or Name property.

## OUTPUTS

### Fathom.FathomInForce
One entry per variable pulled and policy in force, with the device's name as Target.

## NOTES

The CLI says the same with `fathom config show --target <name>`, and Get-FathomConfiguration -Target shows a device's settled words with the level each came from.

## RELATED LINKS

[Get-FathomConfiguration](Get-FathomConfiguration.md)

[Get-SnmpTarget](Get-SnmpTarget.md)

[Set-FathomEnvironment](Set-FathomEnvironment.md)

[about_Fathom](about_Fathom.md)
