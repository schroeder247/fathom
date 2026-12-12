---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Import-FathomConfiguration.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Import-FathomConfiguration

## SYNOPSIS

Read a configuration from a file in any format .NET's configuration reads, a hashtable or JSON text, to write further or to set as the context.

## SYNTAX

### Path (Default)
```
Import-FathomConfiguration [-Path] <String> [<CommonParameters>]
```

### Properties
```
Import-FathomConfiguration -Properties <IConfiguration> [<CommonParameters>]
```

### Json
```
Import-FathomConfiguration -Json <String> [<CommonParameters>]
```

## DESCRIPTION

Import-FathomConfiguration reads a configuration however it is held and binds it to the SDK's FathomConfiguration: the configuration as an object. Each way in is read by its own provider into the one configuration, then bound and checked as a file is:

- -Path reads the `Fathom:` section of a file where it lies, in any format .NET's configuration reads: YAML (`.yaml`, `.yml`), JSON (`.json`), INI (`.ini`), or a key-per-file directory (one file per key, named `Fathom__…`, as Docker and Kubernetes mount secrets). Over it, as a host lays its own: its environment overlay, `Fathom__…` environment variables and the credentials directory. It is the same file, read the same way, as the SDK, the CLI and Set-FathomContext -Path read it.
- -Properties takes a hashtable in the configuration's own shape, the one Set-FathomContext -Properties takes and Get-FathomConfiguration -AsHashtable returns.
- -Json takes JSON text: the configuration's own shape, as `Get-FathomConfiguration -AsHashtable | ConvertTo-Json` writes it, or a whole file's text with its `Fathom` root. The configuration's verbs (Add-FathomEnvironment, Add-SnmpTarget, Add-FathomWatch, Set-SnmpIdentify and the rest) write it further down the pipeline, Export-FathomConfiguration writes it back to a file, and Set-FathomContext -Properties realises it as the context.

The configuration is read once: it does not follow the file. To have a context follow a file as it is saved, give the file to Set-FathomContext -Path instead.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Import-FathomConfiguration -Path ./samples/Lab/lab.yaml
```

```Output
Environments : lab (2 targets)
Watches      : (none)
Policies     : (none)
Users        : (none)
Channels     : (none)
Receivers    : (none)
Agents       : (none)
Sinks        : (none)
Mibs         : (none)
Identify     : (none)
Logging      : (default)
Api          : (none)
Store        : (none)
AgentX       : (none)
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
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml | Add-FathomWatch -Name system -Objects sysName -Interval 1s
Set-FathomContext -Properties $configuration
Watch-SnmpValue -First 2 | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
core-2             sysName                      core-2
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

### EXAMPLE 6
```powershell
$declared = @{ Environments = @{ lab = @{ Community = 'public'; Targets = @(@{ Name = 'core-1'; Address = '127.0.0.1:1161' }) } } }
(Import-FathomConfiguration -Properties $declared).Environments['lab'].Targets | Format-Table -Property Name, Address
```

```Output
Name   Address
----   -------
core-1 127.0.0.1:1161
```

A configuration declared in the shell: a hashtable in the configuration's own shape, read through the same binder and checks a file is.

### EXAMPLE 7
```powershell
$json = @{ Environments = @{ lab = @{ Targets = @(@{ Name = 'core-2'; Address = '127.0.0.1:1162' }) } } } | ConvertTo-Json -Depth 8
(Import-FathomConfiguration -Json $json).Environments['lab'].Targets.Name
```

```Output
core-2
```

JSON text, as ConvertTo-Json writes it or a service returns it: read by the framework's JSON provider, its `Fathom` root optional.

## PARAMETERS

### -Path
The file to read: YAML for `.yaml` and `.yml`, JSON for `.json`, INI for `.ini`, a PowerShell data file for `.psd1` (the hashtable -Properties takes, parsed and never run), or a key-per-file directory. A relative path is relative to the current location. Over it, as a host lays its own: its environment overlay (`fathom.Production.yaml`), `Fathom__…` environment variables, and the credentials directory CREDENTIALS_DIRECTORY names. From the pipeline it binds a string or a file's FullName or PSPath.

```yaml
Type: String
Parameter Sets: Path
Aliases: PSPath, FullName

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### -Properties
The configuration as a hashtable, in the shape Set-FathomContext -Properties takes: `@{ Environments = @{ lab = @{ … } } }`.

```yaml
Type: IConfiguration
Parameter Sets: Properties
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Json
The configuration as JSON text: its own shape, or a whole file's with its `Fathom` root.

```yaml
Type: String
Parameter Sets: Json
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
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
