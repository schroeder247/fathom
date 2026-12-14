---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Export-FathomConfiguration.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Export-FathomConfiguration

## SYNOPSIS

Write a configuration, the session's own unless one is given, in any format .NET's configuration reads, its credentials redacted unless asked for.

## SYNTAX

```
Export-FathomConfiguration [-Path] <String> [-Configuration <FathomConfiguration>]
 [-Format <FathomConfigurationFormat>] [-IncludeSecret] [-NoClobber] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Export-FathomConfiguration writes a configuration to a file it can be run from again: every format it writes, Set-FathomContext -Path and Import-FathomConfiguration read back into the same configuration. The configuration is the SDK's FathomConfiguration, as New-FathomConfiguration, Import-FathomConfiguration and the configuration's verbs hand it on, or a hashtable in its shape; with none given, it is the session's own. The configuration holds the sections Fathom's packages read (`Store`, `AgentX`), so the file has them too. The file's extension says the format, or -Format does:

- YAML (`.yaml`, `.yml`) and JSON (`.json`), under a `Fathom:` root: the files the SDK, the CLI, a host, Set-FathomContext -Path and Import-FathomConfiguration read.
- INI (`.ini`): a section per parent key, `Key=value` beneath it, as .NET's INI provider reads it.
- A PowerShell data file (`.psd1`): the configuration as the hashtable Set-FathomContext -Properties takes, without the `Fathom:` root. Set-FathomContext -Path and Import-FathomConfiguration read it back as they read YAML, and Import-PowerShellDataFile reads it as a hashtable a script can change first. The shell reads it; the CLI and a host read YAML.
- A key-per-file directory (`-Format KeyPerFile`): one file per key, named `Fathom__…`, as Docker and Kubernetes mount secrets. The directory must be new or empty.

Keys the configuration does not set are left out, and an existing file is overwritten. A value of more than one line cannot be written as INI, and is refused naming its key. An environment file (`.env`) is not written, because nothing reads one back as a configuration: write YAML, or a key-per-file directory for a container's secrets. It writes nothing to the pipeline.

Every credential the SDK marks as a secret (a community, a v3 user's passphrases and keys, an agent's community per network — the network kept, its community withheld) is written as `***` unless -IncludeSecret is given: a file gets committed, pasted into a ticket and attached to an email, so the safe form is the default, and a file written that way describes the configuration rather than working as one. -IncludeSecret writes the credentials as they are, so the file reads back into the same tree.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-FathomEnvironment -Name lab -Community public | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
```

A configuration built at the prompt, written as YAML; the community is a secret, so it is redacted.

### EXAMPLE 2
```powershell
$configuration = Import-FathomConfiguration -Path ./samples/Lab/lab.yaml
$configuration | Export-FathomConfiguration -Path ./lab.json
Get-Content -Path ./lab.json
```

```Output
{
  "Fathom": {
    "Environments": {
      "lab": {
        "Timeout": "00:00:02",
        "Retries": 1,
        "Community": "***",
        "Scopes": {
          "dc-a": {
            "Targets": [
              {
                "Address": "127.0.0.1:1161",
                "Name": "core-1"
              },
              {
                "Address": "127.0.0.1:1162",
                "Name": "core-2"
              }
            ]
          }
        }
      }
    }
  }
}
```

The lab's configuration as JSON: the extension chooses the spelling, and the tree is the same.

### EXAMPLE 3
```powershell
$configuration | Export-FathomConfiguration -Path ./working.yaml -IncludeSecret
Set-FathomContext -Path ./working.yaml
Get-SnmpValue -Target core-1 -Object sysName | ForEach-Object -Process { [string]$_.Value }
(Import-FathomConfiguration -Path ./lab.json).Environments['lab'].Community
```

```Output
core-1
***
```

With -IncludeSecret the file is a working configuration: set as the context, it reads the switch. The redacted file reads back with `***` for its community, which no agent answers.

### EXAMPLE 4
```powershell
Set-FathomContext -Watches @{ system = @{ Objects = @('sysName'); Interval = '30s' } }
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./running.yaml
Get-Content -Path ./running.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:02
      Retries: 1
      Community: '***'
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
  Watches:
    system:
      Objects:
      - sysName
      Interval: 00:00:30
```

The running context's configuration, after a key was written into it in place: its Options are a configuration like any other. A context's Options show its secrets as `***`, as every view of the context does; exported with -IncludeSecret they are written as the context holds them, so the file reads back into the same tree.

### EXAMPLE 5
```powershell
Export-FathomConfiguration -Path ./running.ini
Get-Content -Path ./running.ini
```

```Output
[Fathom:Environments:lab]
Timeout=00:00:02
Retries=1
Community=***

[Fathom:Environments:lab:Scopes:dc-a:Targets:0]
Address=127.0.0.1:1161
Name=core-1

[Fathom:Environments:lab:Scopes:dc-a:Targets:1]
Address=127.0.0.1:1162
Name=core-2

[Fathom:Watches:system:Objects]
0=sysName

[Fathom:Watches:system]
Interval=00:00:30
```

With no -Configuration, the session's own configuration; the extension chooses INI, a section per parent key.

### EXAMPLE 6
```powershell
Export-FathomConfiguration -Path ./running.psd1
Get-Content -Path ./running.psd1
```

```Output
# Fathom configuration, written by Export-FathomConfiguration. Run it again with
#   Set-FathomContext -Path <this file>
# or read it, change it in a script, and hand it over:
#   $config = Import-PowerShellDataFile <this file>; Set-FathomContext -Properties $config
@{
    Environments = @{
        lab = @{
            Timeout = '00:00:02'
            Retries = 1
            Community = '***'
            Scopes = @{
                'dc-a' = @{
                    Targets = @(
                        @{ Address = '127.0.0.1:1161'; Name = 'core-1' }
                        @{ Address = '127.0.0.1:1162'; Name = 'core-2' }
                    )
                }
            }
        }
    }
    Watches = @{
        system = @{
            Objects = @('sysName')
            Interval = '00:00:30'
        }
    }
}
```

The same configuration as a PowerShell data file: the hashtable -Properties takes. `Set-FathomContext -Path ./running.psd1` runs it again, as it runs YAML.

### EXAMPLE 7
```powershell
Export-FathomConfiguration -Path ./credentials -Format KeyPerFile -IncludeSecret
Get-ChildItem -Path ./credentials -Name | Select-Object -First 3
Set-FathomContext -Path ./credentials
Get-SnmpValue -Target core-2 -Object sysName | ForEach-Object -Process { [string]$_.Value }
```

```Output
Fathom__Environments__lab__Community
Fathom__Environments__lab__Retries
Fathom__Environments__lab__Scopes__dc-a__Targets__0__Address
core-2
```

A key-per-file directory, as Docker and Kubernetes mount secrets: one file per key. Set-FathomContext -Path reads the directory back into the same tree.

## PARAMETERS

### -Path
The file to write, or for `-Format KeyPerFile` the directory. A relative path is relative to the current location; an existing file is overwritten.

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

### -Configuration
The configuration to write, usually from the pipeline: a FathomConfiguration or a hashtable in its shape. Without it, the session's own configuration.

```yaml
Type: FathomConfiguration
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### -Format
The format to write: Yaml, Json, Ini, Psd1 or KeyPerFile. Without it the extension of -Path says it (`.yaml`, `.yml`, `.json`, `.ini`, `.psd1`); a directory needs `-Format KeyPerFile`.

```yaml
Type: FathomConfigurationFormat
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -IncludeSecret
Write the credentials as they are, so Import-FathomConfiguration or Set-FathomContext -Path can read the file back into the same tree. Without it every secret is written as `***`. On macOS and Linux a file written with it is its owner's alone (mode 0600, a key-per-file directory 0700), whatever the umask; on Windows it takes its folder's permissions. Keep it where a credential belongs.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -NoClobber
Refuse to replace a file that is already there (as Export-Csv -NoClobber does): the export stops with a ResourceExists error and the file is left as it was. Without it the file is replaced.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -WhatIf
Say what would be written, and whether credentials are included, instead of writing it.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: wi

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Confirm
Ask before writing.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: cf

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### Fathom.FathomConfiguration
The configuration to write.

### System.Collections.Hashtable
A configuration in its shape.

## OUTPUTS

### None
The file is the output.

## RELATED LINKS

[Import-FathomConfiguration](Import-FathomConfiguration.md)

[New-FathomConfiguration](New-FathomConfiguration.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
