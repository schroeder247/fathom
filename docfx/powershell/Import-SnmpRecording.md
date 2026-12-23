---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Import-SnmpRecording.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Import-SnmpRecording

## SYNOPSIS

Read a `.snmprec` recording — Export-SnmpRecording's, snmpsim's or LibreNMS's — as the variables it holds.

## SYNTAX

```
Import-SnmpRecording [-Path] <String> [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Import-SnmpRecording reads a recording in snmpsim's `.snmprec` format and returns what it holds as one SnmpVariableSet:
the variables by OID, named through the config's MIB, read by name with `Get[T]` as any read's set is. A recording made
by Export-SnmpRecording, by `fathom record`, by snmpsim's `snmprec` or kept in LibreNMS's test data reads the same
way. A path that does not exist is a non-terminating error (`PathNotFound`) naming it; a line that is not
`OID|TAG|VALUE`, or names one of snmpsim's variation modules (whose values move, where a recording here is a still
picture), or records an object an earlier line already did, is a non-terminating error (`RecordingNotReadable`) naming the line. To answer as the recorded device,
serve the file with `fathom serve`.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-SnmpRecording -Target core-1 -Path ./core-1.snmprec -Subtree system
$recorded = Import-SnmpRecording -Path ./core-1.snmprec
$recorded.Get[string]('sysName')
$recorded.Get[string]('sysLocation')
```

```Output
core-1
dc-a, rack 4
```

What core-1 said its name and location were when it was recorded, read from the file rather than the device.

### EXAMPLE 2
```powershell
Import-SnmpRecording -Path ./missing.snmprec
```

```Output
Import-SnmpRecording: Cannot find path './missing.snmprec' because it does not exist.
```

A path that is not there is the shell's own error, naming it.

## PARAMETERS

### -Path
The recording; a relative path is taken from the current location. Pipes in from Get-ChildItem, which binds by FullName.

```yaml
Type: String
Parameter Sets: (All)
Aliases: FullName

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Config
The config to work in: one New-FathomConfig made, or any other FathomHost. The session's config when not given. An item that carries a Config property binds it by name.

```yaml
Type: FathomHost
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The session's config
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
The recording's path.

## OUTPUTS

### Fathom.SnmpVariableSet
The variables the recording holds.

## NOTES

The SDK's side is `SnmpRecording.LoadSnmprec(path, mib)`; served, `set.Serve(endpoint, community)` answers as the recorded device.

## RELATED LINKS

[Export-SnmpRecording](Export-SnmpRecording.md)

[about_Fathom](about_Fathom.md)
