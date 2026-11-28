---
external help file: Fathom.PowerShell.dll-Help.xml
Module Name: Fathom
online version:
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Export-FathomConfiguration

## SYNOPSIS

Write a configuration to a YAML or JSON file, its credentials redacted unless asked for.

## SYNTAX

```
Export-FathomConfiguration [-Path] <String> -Configuration <FathomConfiguration> [-IncludeSecret] [<CommonParameters>]
```

## DESCRIPTION

Export-FathomConfiguration writes a configuration (the SDK's FathomConfiguration, as New-FathomConfiguration, Import-FathomConfiguration and the configuration's verbs hand it on, or a context's Options) to a file under a `Fathom:` root: YAML when the file ends in `.yaml` or `.yml`, JSON otherwise. It is the same file Set-FathomContext -Path, Import-FathomConfiguration, the SDK and the CLI read. Keys the configuration does not set are left out, and an existing file is overwritten. It writes nothing to the pipeline.

Every credential the SDK marks as a secret (a community, a v3 user's passphrases and keys, an agent's community per network — the network kept, its community withheld) is written as `***` unless -IncludeSecret is given: a file gets committed, pasted into a ticket and attached to an email, so the safe form is the default, and a file written that way describes the configuration rather than working as one. -IncludeSecret writes the credentials as they are, so the file reads back into the same tree.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
New-FathomConfiguration | Add-SnmpEnvironment -Name lab -Community public | Export-FathomConfiguration -Path ./fathom.yaml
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
Get-SnmpValue -Target core-1 -Object sysName.0 | ForEach-Object -Process { [string]$_.Value }
(Import-FathomConfiguration -Path ./lab.json).Environments['lab'].Community
```

```Output
core-1
***
```

With -IncludeSecret the file is a working configuration: set as the context, it reads the switch. The redacted file reads back with `***` for its community, which no agent answers.

### EXAMPLE 4
```powershell
Set-FathomContext -Watches @{ system = @{ Objects = @('sysName.0'); Interval = '30s' } }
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
      - sysName.0
      Interval: 00:00:30
```

The running context's configuration, after a key was written into it in place: its Options are a configuration like any other. A context's Options show its secrets as `***`, as every view of the context does; exported with -IncludeSecret they are written as the context holds them, so the file reads back into the same tree.

## PARAMETERS

### -Path
The file to write: YAML for `.yaml` and `.yml`, JSON for any other extension. A relative path is relative to the current location; an existing file is overwritten.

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
The configuration to write, usually from the pipeline.

```yaml
Type: FathomConfiguration
Parameter Sets: (All)
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### -IncludeSecret
Write the credentials as they are, so Import-FathomConfiguration or Set-FathomContext -Path can read the file back into the same tree. Without it every secret is written as `***`. Keep a file written with it where a credential belongs.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### Fathom.FathomConfiguration
The configuration to write.

## OUTPUTS

### None
The file is the output.

## RELATED LINKS

[Import-FathomConfiguration](Import-FathomConfiguration.md)

[New-FathomConfiguration](New-FathomConfiguration.md)

[Set-FathomContext](Set-FathomContext.md)

[about_Fathom](about_Fathom.md)
