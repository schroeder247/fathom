---
external help file: Fathom.PowerShell.dll-Help.xml
Module Name: Fathom
online version:
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-SnmpWatch

## SYNOPSIS

Write an entry into the configuration's Watches section: which objects to poll, how often, at which targets, and the rules on what comes back.

## SYNTAX

```
Add-SnmpWatch [-Name] <string> [-Objects] <string[]> [-Interval <timespan>] [-Stagger <timespan>]
 [-Where <string>] [-Rules <hashtable[]>] [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Add-SnmpWatch writes the entry `Watches:<Name>` into the configuration it is given and hands the configuration on. The entry is the plan the context's plane polls: the objects (MIB names or OIDs; whole tables such as `ifTable` too), the interval and stagger, an optional -Where condition over the target, and -Rules that log a message when a sample matches.

An entry is polled at the targets it is assigned to: by name on a scope or a target (Add-SnmpScope -Watches, Add-SnmpTarget -Watches), or by a policy that appends it (Add-SnmpPolicy -Effect Append -Add @{ Watches = ... }). Once the configuration is the context, the plane polls it and `(Get-FathomContext).Plane.Current` holds the latest sample of every object.

The cmdlet writes; it never removes. When the configuration already declares the name, the objects given are added to the ones it has, the rules are appended, and -Interval, -Stagger and -Where replace theirs only when given.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-SnmpWatch -Name system -Objects sysName.0, sysUpTime.0 | Export-FathomConfiguration -Path ./lab.yaml
Get-Content -Path ./lab.yaml
```

```Output
Fathom:
  Watches:
    system:
      Objects:
      - sysName.0
      - sysUpTime.0
```

An entry named `system` that polls two objects at the interval of the level it is assigned to.

### EXAMPLE 2
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration |
    Add-SnmpWatch -Name system -Objects sysName.0, sysUpTime.0 -Interval 1s |
    Add-SnmpScope -Environment lab -Path dc-a -Watches system
Set-FathomContext -Properties $configuration
Start-Sleep -Seconds 3
(Get-FathomContext).Plane.Current | Sort-Object -Property Target, Object | Format-Table Target, Object, Value
(Get-FathomContext).Status | Format-List Polls, Answering, Broken
```

```Output
Target Object            Value
------ ------            -----
core-1 sysName.0         core-1
core-1 sysUpTimeInstance 3.04:05:06
core-2 sysName.0         core-2
core-2 sysUpTimeInstance 3.04:05:06


Polls     : 2
Answering : 2
Broken    : 0
```

Assigned to the scope `dc-a`, the entry is polled at both switches: the plane holds the latest sample of each object, and the status counts the two polls, both answering.

### EXAMPLE 3
```powershell
$portDown = @{
    When    = 'Object.Name == "ifOperStatus" && Value.ToInt64() == 2'
    Level   = 'Warning'
    Message = 'port is down'
}
$configuration = New-FathomConfiguration |
    Add-SnmpWatch -Name ports -Objects ifTable -Interval 30s -Stagger 5s -Where 'Tag("role") == "core"' -Rules $portDown
$configuration | Export-FathomConfiguration -Path ./lab.yaml
Get-Content -Path ./lab.yaml
```

```Output
Fathom:
  Watches:
    ports:
      Objects:
      - ifTable
      Interval: 00:00:30
      Stagger: 00:00:05
      Where: Tag("role") == "core"
      Rules:
      - When: Object.Name == "ifOperStatus" && Value.ToInt64() == 2
        Level: Warning
        Message: port is down
```

A whole table every 30 seconds, the first ticks spread over five seconds, at the targets tagged `role=core` only, with a rule that logs a warning for a port whose operational status is down.

### EXAMPLE 4
```powershell
$configuration = New-FathomConfiguration |
    Add-SnmpWatch -Name system -Objects sysName.0 -Interval 1m |
    Add-SnmpWatch -Name system -Objects sysName.0, sysUpTime.0 -Interval 30s
$configuration.Watches['system'] | Format-List Objects, Interval
```

```Output
Objects  : {sysName.0, sysUpTime.0}
Interval : 00:00:30
```

A second call with the same name adds the objects the entry does not have yet and replaces its interval.

## PARAMETERS

### -Name
The entry's name: the key under `Watches:` in the configuration, and the name -Watches assigns by. Writing a name the configuration already has adds to that entry.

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

### -Objects
What to poll: MIB names (`sysUpTime.0`, `IF-MIB::ifInOctets`), whole tables or subtrees (`ifTable`), or dotted OIDs. Names tab-complete from the context's MIB. Added to the objects the entry already has.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: True
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Interval
How often the objects are polled, over the interval the level they are assigned to gives: seconds (`30`), a number with a unit (`30s`, `5m`), or a timespan (`00:00:30`).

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

### -Stagger
How widely the first ticks are spread across the targets, so that a scope of many targets is not polled all at once: seconds, a number with a unit, or a timespan.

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

### -Where
Which of the targets it is assigned to the entry is polled at, as a condition over the target in the policy grammar: `Tag("role") == "core"`, `Name.StartsWith("edge-")`. Every assigned target when not given.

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

### -Rules
Rules on the samples, each a hashtable: `When`, a condition over a sample in the plane's grammar (`Object.Name == "ifOperStatus" && Value.ToInt64() == 2`); `Level`, a log level by name (`Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`); and `Message`. A missing or unrecognised Level is written as `Information`. Appended to the rules the entry already has.

```yaml
Type: Hashtable[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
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

A rule's Level that is not a log level's name (`Warn`, for instance) is not refused: it is written as `Information`. Spell the level in full.

## RELATED LINKS

[New-FathomConfiguration](New-FathomConfiguration.md)

[Add-SnmpScope](Add-SnmpScope.md)

[Add-SnmpTarget](Add-SnmpTarget.md)

[Add-SnmpPolicy](Add-SnmpPolicy.md)

[Add-SnmpSink](Add-SnmpSink.md)

[Set-FathomContext](Set-FathomContext.md)

[Get-FathomContext](Get-FathomContext.md)

[about_Fathom](about_Fathom.md)
