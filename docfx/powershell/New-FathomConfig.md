---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/New-FathomConfig.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# New-FathomConfig

## SYNOPSIS

A config beside the session's: read from a file, or empty.

## SYNTAX

```
New-FathomConfig [[-Path] <String>] [<CommonParameters>]
```

## DESCRIPTION

New-FathomConfig reads a config file into a config of its own, follows the file as it is saved, and starts it, so what the file declares runs. With no -Path, the config is empty. It is not the session's config. Give it to any Fathom cmdlet with -Config, or make it the session's with Set-FathomConfig. Use it for a second lab, a test, or two configs side by side. It ends when the session does.

The session's own config starts the same way: from $env:FATHOM_CONFIG when it is set, else from fathom.yaml, fathom.yml or fathom.json in the user's config folder, which the fathom command reads too (~/.config/fathom-snmp on Linux, ~/Library/Application Support/fathom-snmp on macOS, %APPDATA%\fathom-snmp on Windows), else empty.

## EXAMPLES

### EXAMPLE 1
```powershell
$side = New-FathomConfig -Path ./samples/Lab/lab.yaml
Get-SnmpValue -Config $side -Target core-2 -Object sysName | Format-Table -Property Target, Object, Value
[object]::ReferenceEquals($side, (Get-FathomConfig))
```

```Output
Target Object    Value
------ ------    -----
core-2 sysName.0 core-2

False
```

A second config, read from the lab's file. Get-SnmpValue reads through it with -Config, and the session's config is left as it was.

### EXAMPLE 2
```powershell
$empty = New-FathomConfig
$empty.Options.Environments.Count
$empty.Files.Count
```

```Output
0
0
```

With no file, the config is empty: no environments and no file to follow.

## PARAMETERS

### -Path
The config file to read, followed as it is saved. Its extension says the format: .yaml, .yml, .json or .ini. The config is empty when not given.

```yaml
Type: String
Parameter Sets: (All)
Aliases: PSPath, FullName

Required: False
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
A path, or a file from Get-ChildItem, by property name.

## OUTPUTS

### Fathom.FathomHost
The new config, started.

## RELATED LINKS

[Get-FathomConfig](Get-FathomConfig.md)

[Save-FathomConfig](Save-FathomConfig.md)

[Set-FathomConfig](Set-FathomConfig.md)
