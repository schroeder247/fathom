---
external help file: Fathom.PowerShell.dll-Help.xml
Module Name: Fathom
online version:
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Import-FathomConfiguration

## SYNOPSIS

Read a configuration from a YAML or JSON file, to write further or to set as the context.

## SYNTAX

```
Import-FathomConfiguration [-Path] <String> [<CommonParameters>]
```

## DESCRIPTION

Import-FathomConfiguration reads the `Fathom:` section of a file (YAML when it ends in `.yaml` or `.yml`, JSON otherwise; the same file the SDK, the CLI and Set-FathomContext -Path read) and binds it to the SDK's FathomConfiguration: the configuration as an object. The configuration's verbs (Add-SnmpEnvironment, Add-SnmpTarget, Add-SnmpWatch, Set-SnmpIdentify and the rest) write it further down the pipeline, Export-FathomConfiguration writes it back to a file, and Set-FathomContext -Properties realises it as the context.

The configuration is read once: it does not follow the file. To have a context follow a file as it is saved, give the file to Set-FathomContext -Path instead.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Import-FathomConfiguration -Path ./samples/Lab/lab.yaml
```

```Output
Exchange     :
Logging      :
Security     :
Mibs         :
Identify     :
Policies     : {}
Environments : {[lab, Fathom.SnmpEnvironmentOptions]}
Channels     : {}
Receivers    : {}
Agents       : {}
Watches      : {}
Sinks        : {}
Api          :
```

The lab's configuration: one environment, and every other section empty.

### EXAMPLE 2
```powershell
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml
$configuration.Environments['lab'] | Format-List -Property Community, Timeout, Retries
$configuration.Environments['lab'].Scopes['dc-a'].Targets | Format-Table -Property Name, Address
```

```Output
Community : public
Timeout   : 00:00:02
Retries   : 1


Name   Address
----   -------
core-1 127.0.0.1:1161
core-2 127.0.0.1:1162
```

The configuration is an object: the environment's words, and the targets its scope holds.

### EXAMPLE 3
```powershell
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml | Add-SnmpWatch -Name system -Objects sysName.0 -Interval 1s
Set-FathomContext -Properties $configuration
Watch-SnmpValue -First 2 | Sort-Object -Property Target | Format-Table -Property Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
core-2 sysName.0 core-2
```

A file read, written further with a watch, and set as the context: the plane polls both switches.

### EXAMPLE 4
```powershell
Get-ChildItem -Path ./samples/Lab -Filter *.yaml | Import-FathomConfiguration | ForEach-Object -Process { $_.Environments.Keys }
```

```Output
lab
```

Files from the pipeline: a FileInfo binds by its FullName.

### EXAMPLE 5
```powershell
try { Import-FathomConfiguration -Path ./missing.yaml } catch { $_.Exception.GetType().Name }
```

```Output
FileNotFoundException
```

A file that is not there is a terminating error: a FileNotFoundException, whose message names the full path it looked for, and nothing is written to the pipeline.

## PARAMETERS

### -Path
The file to read: YAML for `.yaml` and `.yml`, JSON for any other extension. A relative path is relative to the current location. From the pipeline it binds a string or a file's FullName or PSPath.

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
The path of the file.

### System.IO.FileInfo
A file, by its FullName.

## OUTPUTS

### Fathom.FathomConfiguration
The configuration the file holds.

## NOTES

Only the `Fathom:` section is read. A file whose keys are not under a `Fathom:` root is refused, naming the file and what its root holds, rather than read as an empty configuration.

A file written by Export-FathomConfiguration without -IncludeSecret reads back with `***` for every credential; write it with -IncludeSecret to read it back as a working configuration.

## RELATED LINKS

[Export-FathomConfiguration](Export-FathomConfiguration.md)

[New-FathomConfiguration](New-FathomConfiguration.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
