---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomPolicy.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomPolicy

## SYNOPSIS

Change a policy: the words given, over what it said.

## SYNTAX

```
Set-FathomPolicy [-Name] <String> [-When <String>] [-Observed <String>] [-Holds <TimeSpan>]
 [-Effect <FathomPolicyEffect>] [-Set <Hashtable>] [-Add <Hashtable>] [-Message <String>] [-Level <LogLevel>]
 [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Set-FathomPolicy says the words given on a policy the context has; a word not given is left as it was, and -Set or -Add given is that section whole. A policy the context does not have is an error.

Each noun cmdlet writes the context in place: the whole pipeline is one change, validated as the configuration would then stand and announced once, so the tree, the plane, the agents and the receivers follow it, and `$ctx` stays the same object. A context read from a file holds the change over the file until Save-FathomContext writes it there. It hands back the item as the context now holds it, credentials withheld, with its Name and its Context, so the next noun cmdlet binds them by name.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Add-FathomPolicy -Name slow -When 'Name == "core-2"' -Set @{ Timeout = '1s' } | Out-Null
Set-FathomEnvironment -Name lab -Policies slow | Out-Null
Set-FathomPolicy -Name slow -When 'Name.StartsWith("core-")' | Out-Null
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, Timeout
```

```Output
Name   Timeout
----   -------
core-1 00:00:01
core-2 00:00:01


WARNING: Fathom:Policies:slow: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

The policy now selects both switches.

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
Which devices, as a condition over a target: `Implements("LLDP-MIB")`, `Tag("role") == "core"`, `In("10.0.0.0/8")`, `Name.StartsWith("core-")`. Not given: left as it was.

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
Which samples put it in force, for a policy that reacts to what a device reports. Not given: left as it was.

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
How long an observed policy stays in force after its last matching sample. Not given: left as it was.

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
What happens to a device the condition selects: Modify its words (-Set), Append variables or tags (-Add), Deny it, or Audit it. Not given: left as it was.

```yaml
Type: FathomPolicyEffect
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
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
The policy as the context holds it.

## RELATED LINKS

[Get-FathomPolicy](Get-FathomPolicy.md)

[Add-FathomPolicy](Add-FathomPolicy.md)

[Remove-FathomPolicy](Remove-FathomPolicy.md)
