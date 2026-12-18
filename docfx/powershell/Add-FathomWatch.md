---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomWatch.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomWatch

## SYNOPSIS

Write an entry into the configuration's Watches section: a named view of the samples the tree pulls, the sinks it feeds, and the rules on what it sees.

## SYNTAX

```
Add-FathomWatch [-Name] <string> [[-Where] <string>] [-Sinks <string[]>] [-Rules <hashtable[]>]
 [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomWatch writes the entry `Watches:<Name>` into the configuration it is given and hands the configuration on. A watch polls nothing: what is pulled, and how often, is what the levels' variables say (Add-FathomEnvironment, Add-FathomScope or Add-SnmpTarget -Variables). A watch is a subscription to those samples: -Where narrows them, -Sinks names the sinks it feeds, and -Rules log a message when a sample matches.

Once the configuration is the context, `Watch-SnmpValue -Watch <Name>` reads the watch's stream, and each sink named in -Sinks receives what the watch lets through. A sink no watch names receives nothing, and the context warns about it.

The cmdlet writes; it never removes. When the configuration already declares the name, the sinks and rules given are added to the ones it has, and -Where replaces its condition only when given.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-FathomWatch -Name names -Where 'Object.Name == "sysName.0"' | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Watches:
    names:
      Where: Object.Name == "sysName.0"
```

A watch named `names` that sees the sysName samples only, wherever they are pulled.

### EXAMPLE 2
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration |
    Add-FathomScope -Environment lab -Path dc-a -Variables sysName, sysUpTime -Interval 1s |
    Add-FathomWatch -Name names -Where 'Object.Name == "sysName.0"'
Set-FathomContext -Properties $configuration
Watch-SnmpValue -Watch names -First 2 | Sort-Object -Property Target | Format-Table Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
core-2 sysName.0 core-2
```

The scope `dc-a` pulls two objects from both switches every second; the watch `names` sees only the sysName samples among them.

### EXAMPLE 3
```powershell
$portDown = @{
    When    = 'Object.Name == "ifOperStatus" && Value.ToInt64() == 2'
    Level   = 'Warning'
    Message = 'port is down'
}
$configuration = New-FathomConfiguration |
    Add-FathomEnvironment -Name lab -Variables ifTable -Interval 30s |
    Add-FathomWatch -Name ports -Where 'Scope == "dc-a"' -Sinks audit -Rules $portDown |
    Add-FathomSink -Name audit -Kind log
$configuration | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Interval: 00:00:30
      Variables:
      - Name: ifTable
        Objects:
        - ifTable
  Watches:
    ports:
      Where: Scope == "dc-a"
      Sinks:
      - audit
      Rules:
      - When: Object.Name == "ifOperStatus" && Value.ToInt64() == 2
        Level: Warning
        Message: port is down
  Sinks:
    audit:
      Kind: log
```

The environment pulls the whole interface table every 30 seconds; the watch `ports` sees the samples from the scope `dc-a`, feeds them to the sink `audit`, and logs a warning for a port whose operational status is down.

### EXAMPLE 4
```powershell
$configuration = New-FathomConfiguration |
    Add-FathomWatch -Name ports -Where 'Object.Name == "ifOperStatus"' -Sinks audit |
    Add-FathomWatch -Name ports -Where 'Object.Name == "ifOperStatus" && Scope == "dc-a"' -Sinks pager
$configuration.Watches['ports'] | Format-List Where, Sinks
```

```Output
Where : Object.Name == "ifOperStatus" && Scope == "dc-a"
Sinks : {audit, pager}
```

A second call with the same name adds the sinks the entry does not feed yet and replaces its condition.

## PARAMETERS

### -Name
The entry's name: the key under `Watches:` in the configuration, and the name Watch-SnmpValue -Watch reads it by. Writing a name the configuration already has adds to that entry.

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

### -Where
Which samples the watch sees, as a condition over a sample in the plane's grammar: `Object.Name == "ifOperStatus"`, `Scope == "dc-a"`, `Target.StartsWith("edge-")`, `Tag("role") == "core"` (the tags of the target the sample came from), `Environment == "lab"`. Every sample when not given. Replaces the condition the entry has.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Sinks
The sinks the watch feeds, by name (Add-FathomSink). A sink receives only what the watches that name it let through. Added to the sinks the entry already feeds.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Rules
Rules on the samples the watch sees, each a hashtable: `When`, a condition over a sample in the plane's grammar (`Object.Name == "ifOperStatus" && Value.ToInt64() == 2`); `Level`, a log level by name (`Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`); and `Message`. A missing or unrecognised Level is written as `Information`. Appended to the rules the entry already has.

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

[Add-FathomScope](Add-FathomScope.md)

[Add-SnmpTarget](Add-SnmpTarget.md)

[Add-FathomPolicy](Add-FathomPolicy.md)

[Add-FathomSink](Add-FathomSink.md)

[Set-FathomContext](Set-FathomContext.md)

[Get-FathomContext](Get-FathomContext.md)

[about_Fathom](about_Fathom.md)
