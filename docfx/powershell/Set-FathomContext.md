---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Set-FathomContext.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Set-FathomContext

## SYNOPSIS

Make a context the runspace's: one read from a file, or one piped in.

## SYNTAX

### Context (Default)
```
Set-FathomContext -Context <FathomContext> [-PassThru] [<CommonParameters>]
```

### File
```
Set-FathomContext [-Path] <String> [-PassThru] [<CommonParameters>]
```

## DESCRIPTION

A runspace has one context (the SDK's FathomContext): the configuration, realised. Its environments of scopes and targets, the plane of everything its variables pull, and the watches over it, its receivers, agents and channel profiles, its MIB. Set-FathomContext makes a context the runspace's: the previous one ends its polls first, and every cmdlet without -Context works in the new one.

Given -Path, it reads a YAML or JSON file with a `Fathom:` root and follows it: save the file, and the context's tree follows, the context object unchanged. A save that does not validate, or a file deleted or left without a `Fathom:` root, is not taken: the last good configuration stays live, `$ctx.ConfigurationError` names the reason (and the key), Get-FathomContext writes it as a warning, and the next good save is taken. A file whose configuration cannot start — a MIB module or directory that is not there, a v3 user nothing declares — ends the command with that reason, and the previous context stays the runspace's, untouched.

Given a context through the pipeline, as New-FathomContext makes one, that context becomes the runspace's: `New-FathomContext | Set-FathomContext` starts the session from nothing.

What is in a context is written in place with the noun cmdlets (Add-, Set- and Remove- for FathomEnvironment, FathomScope, SnmpTarget, SnmpUser, FathomWatch, FathomPolicy and FathomSink, and Set-SnmpIdentify), and a section with no cmdlet of its own by its key path: `$ctx['Logging:Level'] = 'Debug'`. Save-FathomContext writes what was written into the followed file.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
Get-SnmpValue -Target core-1 -Object sysName | Format-Table -Property Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
```

The lab's own configuration, read from its file: from here on `core-1` and `core-2` are names every device cmdlet accepts.

### EXAMPLE 2
```powershell
New-FathomContext | Set-FathomContext
Add-FathomEnvironment -Name lab -Community public -Timeout 2s -Retries 1 | Out-Null
Add-SnmpTarget -Name core-1 -Address 127.0.0.1:1161 -Environment lab -Scope dc-a | Out-Null
Add-SnmpTarget -Name core-2 -Address 127.0.0.1:1162 -Environment lab -Scope dc-a | Out-Null
Save-FathomContext -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
Get-SnmpValue -Target core-1 -Object sysName | Format-Table -Property Target, Object, Value
```

```Output
Fathom:
  Environments:
    lab:
      Community: public
      Timeout: 00:00:02
      Retries: 1
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162

Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
```

The same lab without its file: an empty context made the session's, written a noun at a time, and saved as the tree `samples/Lab/lab.yaml` holds.

### EXAMPLE 3
```powershell
Copy-Item -Path ./samples/Lab/lab.yaml -Destination ./fathom.yaml
Set-FathomContext -Path ./fathom.yaml
$ctx = Get-FathomContext
(Get-Content -Path ./fathom.yaml -Raw) -replace 'Timeout: 00:00:02', 'Timeout: 00:00:04' | Set-Content -Path ./fathom.yaml
$deadline = (Get-Date).AddSeconds(10)
while ($ctx['Environments:lab:Timeout'] -ne '00:00:04' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
$ctx['Environments:lab:Timeout']
[object]::ReferenceEquals($ctx, (Get-FathomContext))
```

```Output
00:00:04
True
```

A file is followed: the file is saved with a new timeout, and the same context reads it.

### EXAMPLE 4
```powershell
$side = New-FathomContext -Path ./samples/Lab/lab.yaml
Set-FathomEnvironment -Context $side -Name lab -Variables sysUpTime -Interval 1s | Out-Null
$side | Set-FathomContext
Watch-SnmpValue -First 2 | Sort-Object -Property Target | Format-Table -Property Target, Object, Value
```

```Output
Target Object            Value
------ ------            -----
core-1 sysUpTimeInstance 3.04:05:06
core-2 sysUpTimeInstance 3.04:05:06
```

A context made beside the session's, written, then piped in: the file read, a variable added to its environment, and the session reading its plane.

## PARAMETERS

### -Context
The context to make the runspace's, as New-FathomContext made it.

```yaml
Type: FathomContext
Parameter Sets: Context
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: True (ByValue)
Accept wildcard characters: False
```

### -Path
A file with a `Fathom:` root in any format .NET's configuration reads: YAML (`.yaml`, `.yml`), JSON, INI (`.ini`), or a key-per-file directory. Over it, as a host lays its own: the file's environment overlay beside it (`fathom.Production.yaml`), `Fathom__…` environment variables, and the credentials directory CREDENTIALS_DIRECTORY names. Every file is followed with the framework's own reload, so a save reaches the tree without a restart. From the pipeline it binds a file's FullName or PSPath.

```yaml
Type: String
Parameter Sets: File
Aliases: PSPath, FullName

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -PassThru
Also write the context to the pipeline. Without it the cmdlet writes nothing; Get-FathomContext returns the same object.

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

### Fathom.FathomContext
The context to make the runspace's.

### System.String
A file's path, by its FullName or PSPath.

## OUTPUTS

### Fathom.FathomContext
With -PassThru: the context that is now the runspace's.

## NOTES

A configuration can name an agent in its Agents section, say where it binds, and with `Serves` name a variable set saved as JSON (`SnmpVariableSet.ToJson`) for it to answer from; anything richer is supplied in code (`AddSnmpAgent`).

The configuration's Identify section is followed: a context that carries it identifies its targets, and Set-SnmpIdentify written in place starts, re-paces or stops identification.

## RELATED LINKS

[Get-FathomContext](Get-FathomContext.md)

[New-FathomContext](New-FathomContext.md)

[Save-FathomContext](Save-FathomContext.md)

[Set-SnmpIdentify](Set-SnmpIdentify.md)

[about_Fathom](about_Fathom.md)
