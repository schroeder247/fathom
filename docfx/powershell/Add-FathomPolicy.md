---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomPolicy.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomPolicy

## SYNOPSIS

Put a policy in the context: a condition over the device and an effect.

## SYNTAX

```
Add-FathomPolicy [-Name] <String> [-When <String>] [-Observed <String>] [-Holds <TimeSpan>]
 [-Effect <FathomPolicyEffect>] [-Set <Hashtable>] [-Add <Hashtable>] [-Message <String>] [-Level <LogLevel>]
 [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomPolicy puts a policy in the context: which devices it selects (-When, or -Observed for one that reacts to samples) and what it does to them (-Effect: Modify their words, Append variables or tags, Deny them, Audit them). A policy is in force only where a level assigns it with -Policies, for everything beneath that level.

A policy the context already has is an error: Set-FathomPolicy changes it. A word -Set does not know is refused, naming the words it does. Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomPolicy -Name core -When { $_.Name -like 'core-*' } -Effect Append -Add @{ Tags = @{ role = 'core' } } | Out-Null
Add-FathomPolicy -Name slow -When { $_.Name -eq 'core-2' } -Set @{ Timeout = '1s'; Retries = 3 } | Out-Null
Set-FathomEnvironment -Name lab -Policies core, slow | Out-Null
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, Timeout, Retries, Tags
```

```Output
Name   Timeout  Retries Tags
----   -------  ------- ----
core-1 00:00:02       1 {[role, core]}
core-2 00:00:01       3 {[role, core]}


WARNING: Fathom:Policies:core: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:slow: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

Two policies, in force for everything in the lab once the environment assigns them; until then, each says once that it is assigned nowhere.

### EXAMPLE 2
```powershell
Add-FathomPolicy -Name off -When 'Name == "core-2"' -Effect Deny | Out-Null
Set-FathomEnvironment -Name lab -Policies core, slow, off | Out-Null
(Get-FathomContext).Environments.Targets.Name
```

```Output
core-1

WARNING: Fathom:Policies:off: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

A Deny policy takes core-2 out of the tree.

### EXAMPLE 3
```powershell
Add-FathomPolicy -Name bad -Set @{ Colour = 'red' } -ErrorAction SilentlyContinue -ErrorVariable refused
$refused[0].Exception.Message
```

```Output
Add-FathomPolicy: 'Colour' is not a word a policy sets: Community, Version, User, Timeout, Retries, MaxRepetitions, Breaker, Deadline, InFlight, Rate, Interval, Stagger
```

A word a policy does not set is refused, naming the ones it does.

## PARAMETERS

### -Name
The policy's name: its key under `Policies:`, and what a level's -Policies names.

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

### -When
Which devices, as a condition over a target: a scriptblock over `$_` (`{ $_.Implements('LLDP-MIB') }`, `{ $_.Tags.role -eq 'core' }`, `{ $_.Name -like 'core-*' }`), stored as the configuration's text, or that text itself (`Implements("LLDP-MIB")`, `In("10.0.0.0/8")`).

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

### -Observed
Which samples put it in force, for a policy that reacts to what a device reports: a scriptblock over the sample, or the configuration's text.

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

### -Holds
How long an observed policy stays in force after its last matching sample.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Effect
What happens to a device the condition selects: Modify its words (-Set), Append variables or tags (-Add), Deny it, or Audit it. Modify when not given.

```yaml
Type: FathomPolicyEffect
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: Modify
Accept pipeline input: False
Accept wildcard characters: False
```

### -Set
What Modify says: `@{ Community = 'ops'; Timeout = '5s'; Retries = 3 }`, any reach word, a cadence, MaxRepetitions or a Breaker section.

```yaml
Type: Hashtable
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Add
What Append adds: `@{ Variables = 'lldpRemTable'; Tags = @{ lldp = 'yes' } }`, one variable per object.

```yaml
Type: Hashtable
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Message
What an audit says.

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

### -Level
At what level an audit says it. Warning when not given.

```yaml
Type: LogLevel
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

### Fathom.FathomPolicyOptions
The policy as the context holds it, with its Name and Context.

## RELATED LINKS

[Get-FathomPolicy](Get-FathomPolicy.md)

[Set-FathomPolicy](Set-FathomPolicy.md)

[Remove-FathomPolicy](Remove-FathomPolicy.md)

[Add-FathomEnvironment](Add-FathomEnvironment.md)
