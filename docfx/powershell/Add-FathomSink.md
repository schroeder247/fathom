---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Add-FathomSink.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Add-FathomSink

## SYNOPSIS

Write a sink into the configuration: where the plane's samples go, and which of them.

## SYNTAX

```
Add-FathomSink [-Name] <string> [-Kind] <string> [-Where <string>] [-Settings <hashtable>]
 [-Configuration <FathomConfiguration>] [<CommonParameters>]
```

## DESCRIPTION

Add-FathomSink writes the entry `Sinks:<Name>` into the configuration it is given and hands the configuration on. A sink takes the samples the plane polls — the ones -Where selects, or all of them — and hands them to a kind of destination the host has registered, configured by that kind's own -Settings.

The kind is not checked when the cmdlet writes it; Set-FathomContext refuses a configuration whose sink names a kind the host has not registered, and lists the kinds it has. The PowerShell module's host registers `log`: each sample it takes is a log record at the sink's Level (Information by default), which reaches the shell's streams — a warning at Warning — through Watch-SnmpValue live, or Get-FathomContext afterwards (about_Fathom, WHAT THE CONTEXT LOGS).

Writing a name the configuration already has replaces that sink whole.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-FathomSink -Name audit -Kind log | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Sinks:
    audit:
      Kind: log
```

A sink named `audit` of the kind `log`, taking every sample the plane polls.

### EXAMPLE 2
```powershell
New-FathomConfiguration | Add-FathomSink -Name names -Kind log -Where 'Object.Name == "sysName.0"' -Settings @{ Level = 'Warning' } | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Sinks:
    names:
      Kind: log
      Where: Object.Name == "sysName.0"
      Settings:
        Level: Warning
```

A sink that takes only the samples -Where selects, with the `log` kind's own Level setting: the settings are a section of the sink's own in the file.

### EXAMPLE 3
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration |
    Add-FathomScope -Environment lab -Path dc-a -Variables sysName, sysUpTime -Interval 30s |
    Add-FathomWatch -Name system -Sinks names |
    Add-FathomSink -Name names -Kind log -Where 'Object.Name == "sysName.0"' -Settings @{ Level = 'Warning' }
Set-FathomContext -Properties $configuration
(Get-FathomContext).Options.Sinks['names'] | Format-List Kind, Where, Settings
```

```Output
Kind     : log
Where    : Object.Name == "sysName.0"
Settings : {[Level, Warning]}
```

The same sink over the lab's plane, fed by the watch `system` over what `dc-a` pulls: it takes only the `sysName.0` samples, and the context's bound configuration holds it.

### EXAMPLE 4
```powershell
$configuration = Get-FathomContext | New-FathomConfiguration | Add-FathomSink -Name history -Kind store
Set-FathomContext -Properties $configuration
```

```Output
Set-FathomContext: Fathom:Sinks:history:Kind: 'store' is not a registered sink kind; the host registers log (AddFathomSink)
```

A kind the host has not registered is refused when the configuration becomes the context, naming the kinds it has.

## PARAMETERS

### -Name
The sink's name: the key under `Sinks:` in the configuration. Writing a name the configuration already has replaces that sink.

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

### -Kind
The kind of destination, by the name the host registered it under (`log` in the PowerShell module; a host built on the SDK registers others with AddFathomSink).

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Where
Which samples the sink takes, as a condition over a sample in the plane's grammar: `Object.Name == "sysName.0"`, `Value.ToInt64() > 90`. Every sample when not given.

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

### -Settings
The kind's own words, as a hashtable; every value is written as text.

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

## RELATED LINKS

[New-FathomConfiguration](New-FathomConfiguration.md)

[Add-FathomWatch](Add-FathomWatch.md)

[Add-FathomPolicy](Add-FathomPolicy.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
