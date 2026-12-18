---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/New-FathomContext.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# New-FathomContext

## SYNOPSIS

A context beside the session's: read from a file, or empty.

## SYNTAX

```
New-FathomContext [[-Path] <String>] [<CommonParameters>]
```

## DESCRIPTION

New-FathomContext reads a configuration file into a context of its own, follows the file as it is saved, and starts it, so what the file declares runs. With no -Path, the context is empty. It is not the session's context. Give it to any Fathom cmdlet with -Context, or make it the session's with Set-FathomContext. Use it for a second lab, a test, or two configurations side by side. It ends when the session does.

The session's own context starts the same way: from $env:FATHOM_CONFIG when it is set, else from fathom.yaml, fathom.yml or fathom.json in the user's Fathom folder (~/.config/fathom on Linux and macOS, %APPDATA%\Fathom on Windows), else empty.

## EXAMPLES

### EXAMPLE 1
```powershell
$side = New-FathomContext -Path ./samples/Lab/lab.yaml
Get-SnmpValue -Context $side -Target core-2 -Object sysName | Format-Table -Property Target, Object, Value
[object]::ReferenceEquals($side, (Get-FathomContext))
```

```Output
Target Object    Value
------ ------    -----
core-2 sysName.0 core-2

False
```

A second context, read from the lab's file. Get-SnmpValue reads through it with -Context, and the session's context is left as it was.

### EXAMPLE 2
```powershell
$empty = New-FathomContext
$empty.Options.Environments.Count
$empty.Files.Count
```

```Output
0
0
```

With no file, the context is empty: no environments and no file to follow.

## PARAMETERS

### -Path
The configuration file to read, followed as it is saved. Its extension says the format: .yaml, .yml, .json or .ini. The context is empty when not given.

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

### Fathom.FathomContext
The new context, started.

## RELATED LINKS

[Get-FathomContext](Get-FathomContext.md)

[Save-FathomContext](Save-FathomContext.md)

[Set-FathomContext](Set-FathomContext.md)
