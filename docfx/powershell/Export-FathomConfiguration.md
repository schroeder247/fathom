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
 [-Format <FathomConfigurationFormat>] [-IncludeSecret] [-NoClobber] [-WhatIf] [-Confirm] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Export-FathomConfiguration writes a configuration under a `Fathom:` root. The configuration is the SDK's FathomConfiguration, as a context's Options are, or a hashtable in its shape; with none given, it is the context's own (-Context, or the session's). The file's extension says the format, or -Format does:

- YAML (`.yaml`, `.yml`) and JSON (`.json`): the files the SDK, the CLI, Set-FathomContext -Path and New-FathomContext read.
- INI (`.ini`): a section per parent key, `Key=value` beneath it, as .NET's INI provider reads it.
- An environment file (`.env`): one `Fathom__…=value` line per key, as `docker run --env-file` and systemd's EnvironmentFile take them and a host's environment-variable provider reads them. A shell reads the variables, not the file.
- A key-per-file directory (`-Format KeyPerFile`): one file per key, named `Fathom__…`, as Docker and Kubernetes mount secrets. The directory must be new or empty.

Keys the configuration does not set are left out, and an existing file is overwritten. A value of more than one line cannot be written as INI or an environment file, and is refused naming its key; so is a name INI does not give back (one that begins or ends with a space, holds `=`, or begins with `;`, `#`, `/` or `[`). It writes nothing to the pipeline.

Every credential the SDK marks as a secret (a community, a v3 user's passphrases and keys, an agent's community per network — the network kept, its community withheld) is written as `***` unless -IncludeSecret is given: a file gets committed, pasted into a ticket and attached to an email, so the safe form is the default, and a file written that way describes the configuration rather than working as one. -IncludeSecret writes the credentials as they are, so the file reads back into the same tree.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
      Timeout: 00:00:02
      Retries: 1
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
```

The session's configuration, written as YAML; the community is a secret, so it is redacted.

### EXAMPLE 2
```powershell
$configuration = (New-FathomContext -Path ./samples/Lab/lab.yaml).Options
$configuration | Export-FathomConfiguration -Path ./lab.json
Get-Content -Path ./lab.json
```

```Output
{
  "Fathom": {
    "Environments": {
      "lab": {
        "Community": "***",
        "Timeout": "00:00:02",
        "Retries": 1,
        "Scopes": {
          "dc-a": {
            "Targets": {
              "core-1": {
                "Address": "127.0.0.1:1161"
              },
              "core-2": {
                "Address": "127.0.0.1:1162"
              }
            }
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
(Get-Content -Path ./lab.json -Raw | ConvertFrom-Json).Fathom.Environments.lab.Community
```

```Output
core-1
***
```

With -IncludeSecret the file is a working configuration: set as the context, it reads the switch. The redacted file reads back with `***` for its community, which no agent answers.

### EXAMPLE 4
```powershell
Set-FathomEnvironment -Name lab -Variables @{ Objects = 'sysName'; Interval = '30s' } | Out-Null
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./running.yaml
Get-Content -Path ./running.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
      Timeout: 00:00:02
      Retries: 1
      Variables:
      - Name: sysName
        Objects:
        - sysName
        Interval: 00:00:30
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
```

The running context's configuration, after a key was written into it in place: its Options are a configuration like any other. A context's Options show its secrets as `***`, as every view of the context does; exported with -IncludeSecret they are written as the context holds them, so the file reads back into the same tree.

### EXAMPLE 5
```powershell
Export-FathomConfiguration -Path ./running.ini
Get-Content -Path ./running.ini
```

```Output
[Fathom:Environments:lab]
Community=***
Timeout=00:00:02
Retries=1

[Fathom:Environments:lab:Variables:0]
Name=sysName

[Fathom:Environments:lab:Variables:0:Objects]
0=sysName

[Fathom:Environments:lab:Variables:0]
Interval=00:00:30

[Fathom:Environments:lab:Scopes:dc-a:Targets:core-1]
Address=127.0.0.1:1161

[Fathom:Environments:lab:Scopes:dc-a:Targets:core-2]
Address=127.0.0.1:1162
```

With no -Configuration, the session's own configuration; the extension chooses INI, a section per parent key.

### EXAMPLE 6
```powershell
Export-FathomConfiguration -Path ./running.env
Get-Content -Path ./running.env
```

```Output
Fathom__Environments__lab__Community=***
Fathom__Environments__lab__Timeout=00:00:02
Fathom__Environments__lab__Retries=1
Fathom__Environments__lab__Variables__0__Name=sysName
Fathom__Environments__lab__Variables__0__Objects__0=sysName
Fathom__Environments__lab__Variables__0__Interval=00:00:30
Fathom__Environments__lab__Scopes__dc-a__Targets__core-1__Address=127.0.0.1:1161
Fathom__Environments__lab__Scopes__dc-a__Targets__core-2__Address=127.0.0.1:1162
```

The same configuration as an environment file, for `docker run --env-file`: each key with `:` written `__`, the way a host's environment-variable provider reads it.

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
Fathom__Environments__lab__Scopes__dc-a__Targets__core-1__Address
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
The format to write: Yaml, Json, Ini, Environment or KeyPerFile. Without it the extension of -Path says it (`.yaml`, `.yml`, `.json`, `.ini`, `.env`); a directory needs `-Format KeyPerFile`.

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
Write the credentials as they are, so Set-FathomContext -Path or New-FathomContext can read the file back into the same tree. Without it every secret is written as `***`. On macOS and Linux a file written with it is its owner's alone (mode 0600, a key-per-file directory 0700), whatever the umask; on Windows it takes its folder's permissions. Keep it where a credential belongs.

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

### -Context
The context to work in: one New-FathomContext made, or any other FathomContext. The session's context when not given. An item that carries a Context property binds it by name.

```yaml
Type: FathomContext
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The session's context
Accept pipeline input: True (ByPropertyName)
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

[New-FathomContext](New-FathomContext.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
