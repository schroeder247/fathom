---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomPolicy.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomPolicy

## SYNOPSIS

Write a policy into the configuration: a condition that selects targets wherever the tree put them, and the effect that holds for them.

## SYNTAX

```
Add-FathomPolicy [-Name] <string> [-When <string>] [-Observed <string>] [-Holds <timespan>]
 [-Effect <FathomPolicyEffect>] [-Set <hashtable>] [-Add <hashtable>] [-Message <string>] [-Level <LogLevel>]
 [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomPolicy writes the entry `Policies:<Name>` into the configuration it is given and hands the configuration on. A policy is the configuration's second axis: where a scope groups targets by where they sit, a policy selects them by what they are — -When is a condition over the target (its name, address, tags, and what it said about itself when identified) — and states what holds for the ones it selects:

- `Modify` (the default) sets connection and cadence words from -Set, over whatever the tree gave the target.
- `Append` adds tags and variables (what the target pulls) from -Add.
- `Deny` leaves the target out: it is not composed and not polled.
- `Audit` changes nothing and logs -Message at -Level.

A policy is in force wherever it is assigned by name (Add-FathomScope -Policies, Add-SnmpTarget -Policies), and everywhere when it is assigned nowhere. Several in force at one target apply from the root down, so the one assigned nearest the target speaks last. -Observed makes the policy react to what the targets report: it is in force at a target from a sample that matches until a later one does not and -Holds has passed.

Writing a name the configuration already has replaces that policy whole.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-FathomPolicy -Name patient -When 'Tag("role") == "core"' -Set @{ Timeout = '5s' } | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Policies:
    patient:
      When: Tag("role") == "core"
      Effect: Modify
      Set:
        Timeout: 00:00:05
```

A Modify policy: every target tagged `role=core` gets a five-second timeout, whatever its scope says.

### EXAMPLE 2
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration |
    Add-FathomPolicy -Name core -When 'Name.StartsWith("core-")' -Effect Append -Add @{ Tags = @{ role = 'core' } } |
    Add-FathomPolicy -Name slow -When 'Name == "core-2"' -Set @{ Timeout = '1s'; Retries = 3 }
Set-FathomContext -Properties $configuration
(Get-FathomContext).Environments.Targets | Sort-Object -Property Name | ForEach-Object { $_.Target } | Format-Table Name, Timeout, Retries, Tags
```

```Output
Name   Timeout  Retries Tags
----   -------  ------- ----
core-1 00:00:02       1 {}
core-2 00:00:02       1 {}


WARNING: Fathom:Policies:core: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:slow: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:core: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:slow: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

Two policies over the lab, assigned nowhere and so in force everywhere: both switches gain the tag, and core-2 alone has its timeout and retries set over the environment's.

### EXAMPLE 3
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration | Add-FathomPolicy -Name off -When 'Name == "core-2"' -Effect Deny
Set-FathomContext -Properties $configuration
(Get-FathomContext).Environments.Targets | Get-SnmpValue -Object sysName | Format-Table Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
core-2 sysName.0 core-2


WARNING: Fathom:Policies:core: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:off: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:slow: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:core: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:off: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
WARNING: Fathom:Policies:slow: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for
```

A Deny policy leaves core-2 out of the context: reading every target reads core-1 alone.

### EXAMPLE 4
```powershell
$configuration = New-FathomConfiguration |
    Add-FathomPolicy -Name flapping -Observed 'Object.Name == "ifOperStatus" && Value.ToInt64() == 2' -Holds 5m -Effect Audit -Message 'a port is down' -Level Error |
    Add-FathomPolicy -Name lldp -When 'Implements("LLDP-MIB")' -Effect Append -Add @{ Variables = 'lldpRemTable'; Tags = @{ lldp = 'yes' } }
$configuration | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Policies:
    flapping:
      Observed: Object.Name == "ifOperStatus" && Value.ToInt64() == 2
      Holds: 00:05:00
      Effect: Audit
      Log:
        Level: Error
        Message: a port is down
    lldp:
      When: Implements("LLDP-MIB")
      Effect: Append
      Add:
        Tags:
          lldp: yes
        Variables:
        - Objects:
          - lldpRemTable
```

An Audit policy that reacts to samples and stays in force five minutes after the last one that matched, and an Append policy over what a device said it implements, which needs the device identified (Get-SnmpIdentity, Set-SnmpIdentify).

### EXAMPLE 5
```powershell
New-FathomConfiguration | Add-FathomPolicy -Name bad -Set @{ Colour = 'red' }
```

```Output
Add-FathomPolicy: 'Colour' is not a word a policy sets: Community, Version, User, Timeout, Retries, MaxRepetitions, Breaker, Deadline, InFlight, Rate, Interval, Stagger
```

A word a policy cannot set is refused naming the words it can.

## PARAMETERS

### -Name
The policy's name: the key under `Policies:` in the configuration, and the name -Policies assigns by. Writing a name the configuration already has replaces that policy.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 0
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -When
Which targets, as a condition over the target: `Tag("role") == "core"`, `Name.StartsWith("edge-")`, `Name == "core-2"`, `In("10.0.0.0/8")`, `Implements("LLDP-MIB")`. Every target when not given. Compiled when the configuration becomes the context, so a typo is refused there, naming the policy.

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
Which samples put the policy in force, for a policy that reacts to what a target reports: a condition over a sample in the plane's grammar (`Object.Name == "hrStorageUsed.1" && Value.ToInt64() > 90`). -When still says at which targets it may react.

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
How long an -Observed policy stays in force after its last matching sample, so that a target hovering at a threshold does not switch every tick: seconds, a number with a unit (`5m`), or a timespan. Released by the next sample that does not match when not given.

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
What holds for a target the condition selects: `Modify` (set the words in -Set), `Append` (add what -Add holds), `Deny` (leave the target out), or `Audit` (log -Message, change nothing).

```yaml
Type: FathomPolicyEffect
Parameter Sets: (All)
Aliases:
Accepted values: Modify, Append, Deny, Audit

Required: False
Position: Named
Default value: Modify
Accept pipeline input: False
Accept wildcard characters: False
```

### -Set
What a Modify policy sets, as a hashtable of the words the tree cascades: `Community`, `Version`, `User`, `Timeout`, `Retries`, `MaxRepetitions`, `Breaker`, `Deadline`, `InFlight`, `Rate`, `Interval`, `Stagger` — the same words a policy's `Set` takes in a configuration file. `Breaker` is a section, given as a hashtable of its own words (`@{ FailureRatio = 0.25; BreakDuration = '15s' }`). Any other key is refused. Write a duration with its unit (`Interval = '30s'`) or as a timespan (`'00:00:30'`): a bare number here is read as days, not seconds.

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
What an Append policy adds, as a hashtable: `Variables`, one object or several (MIB names, tables or OIDs), each a variable the selected targets pull; `Tags`, a hashtable of labels. Other keys are ignored.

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
What the policy logs when it selects a target. Written with any effect when given; an Audit policy without it logs an empty message.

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
The log level -Message is written at. Used only when -Message is given or -Effect is Audit.

```yaml
Type: LogLevel
Parameter Sets: (All)
Aliases:
Accepted values: Trace, Debug, Information, Warning, Error, Critical, None

Required: False
Position: Named
Default value: Warning
Accept pipeline input: False
Accept wildcard characters: False
```

### -Configuration
The configuration to write, usually from the pipeline (New-FathomConfiguration or another Add- cmdlet). A new, empty configuration when none is given.

```yaml
Type: FathomConfiguration
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: A new, empty configuration
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### Fathom.FathomConfiguration
The configuration to write.

## OUTPUTS

### Fathom.FathomConfiguration
The same configuration, written.

## NOTES

Unlike -Interval on the other Add- cmdlets, a duration inside -Set is not read as seconds when it is a bare number: `@{ Interval = 30 }` is thirty days. Write `'30s'`.

## RELATED LINKS

[New-FathomConfiguration](New-FathomConfiguration.md)

[Add-FathomScope](Add-FathomScope.md)

[Add-SnmpTarget](Add-SnmpTarget.md)

[Add-FathomWatch](Add-FathomWatch.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
