---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Test-FathomConfig.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Test-FathomConfig

## SYNOPSIS

Whether a config file would load: true or false, with what is wrong and where.

## SYNTAX

```
Test-FathomConfig [-Path] <String> [<CommonParameters>]
```

## DESCRIPTION

Test-FathomConfig reads a config file and binds it exactly as Set-FathomConfig -Path would, and starts nothing: no device is polled, no port is opened, and the session's own config is left as it is. It returns `$true` when the file holds. When it does not, it returns `$false` and writes a non-terminating error that says why, with the id Set-FathomConfig would have given: PathNotFound, ConfigNotReadable (the file does not parse) or ConfigRefused (it parses, and says something the SDK does not take, or names a sink kind this session does not have; the message names the key).

What it does not check is whether a secret the config refers to can be read, or whether a port it names is free: both are known only when it starts. At the command line, `fathom config validate` is the same check for a file any host may run: it accepts a sink kind it does not have and says so, and its `--resolve` reads the secrets too.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Test-FathomConfig -Path ./samples/Lab/lab.yaml
```

```Output
True
```

The lab's file is a config that would load.

### EXAMPLE 2
```powershell
Set-Content -Path ./typo.yaml -Value 'Fathom:', '  Environments:', '    lab:', '      Comunity: public'
Test-FathomConfig -Path ./typo.yaml -ErrorAction SilentlyContinue -ErrorVariable wrong
$wrong[0].FullyQualifiedErrorId
```

```Output
False
ConfigRefused,Fathom.PowerShell.TestFathomConfigCommand
```

A misspelt key is refused, and the id says so to a script; `$wrong[0].Exception.Message` names the key.

## PARAMETERS

### -Path
The config file to check. Its extension says the format: .yaml, .yml, .json or .ini. Files pipe in, as from Get-ChildItem.

```yaml
Type: String
Parameter Sets: (All)
Aliases: PSPath, FullName

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
A path.

## OUTPUTS

### System.Boolean
Whether the config would load.

## RELATED LINKS

[Set-FathomConfig](Set-FathomConfig.md)

[Get-FathomConfig](Get-FathomConfig.md)

[about_Fathom](about_Fathom.md)
