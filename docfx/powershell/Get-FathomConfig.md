---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomConfig.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomConfig

## SYNOPSIS

The session's config, live: the tree it made, every key in force with its source, or one target's settled words with where each came from.

## SYNTAX

### Config (Default)
```
Get-FathomConfig [-Config <FathomHost>] [<CommonParameters>]
```

### Hashtable
```
Get-FathomConfig -AsHashtable [-IncludeSecret] [-Config <FathomHost>] [<CommonParameters>]
```

### Effective
```
Get-FathomConfig -Effective [-Config <FathomHost>] [<CommonParameters>]
```

### Target
```
Get-FathomConfig [-Effective] -Target <String> [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

A runspace has one config from the moment anything asks for one until Set-FathomConfig says otherwise. It starts from the file $env:FATHOM_CONFIG names, else from fathom.yaml, fathom.yml or fathom.json in the user's config folder, which the fathom command reads too (~/.config/fathom-snmp on Linux, ~/Library/Application Support/fathom-snmp on macOS, %APPDATA%\fathom-snmp on Windows), else empty (no targets, no plane, the standard MIB). With -Config, it returns the config given, which is how a config New-FathomConfig made is looked at the same way. Get-FathomConfig returns it, and writes a warning when the file the config follows was saved with a change that was not taken (the reason is $config.ConfigError).

The config is the SDK's FathomHost. It reads by key path (`$config['Environments:lab:Timeout']`, `$config['Environments:lab:Scopes:dc-a:Targets:core-1:Address']`, `$config.GetSection('Environments:lab:Variables')`), and what the config made is on it: Environments (the tree; `$config.Environments.Targets['core-1']` is a target node, `$config.Environments['lab'].Scopes['dc-a']` a scope, `$config.Environments.Targets` every target node), Plane (the observation of everything the config's variables pull, or `$null` when nothing is pulled), Status (what the plane's polls know about themselves: Polls, Answering, Broken, Ticks, Failures, LastTickAt, LastDuration, LastFailureAt, LastFailure), Channels, Receivers, Senders and Agents (the factories the config's sections describe), Mib (the MIB names resolve against), Options (the config bound and validated, a FathomConfig), Files (the files the config was read from, as full paths) and ToDictionary() (the config as a plain tree). Shown on its own, a config is a summary: its files, any config error, its environments and targets, how its polls are going, its receivers and agents, and how many modules its MIB has; `Format-List *` shows everything on it.

The same object comes back after every noun cmdlet that writes it in place, and after a saved file changes it; Set-FathomConfig, with -Path or a config piped in, replaces it.

With -AsHashtable it returns the config as an ordered hashtable in its own shape, which PowerShell's own cmdlets carry: ConvertTo-Json writes it, and ConvertFrom-Json -AsHashtable reads it back. Its secrets are `***` unless -IncludeSecret is given.

With -Effective it returns every key in force, one object per key, each with the source that supplied it: `file <path>` for a JSON or YAML file, `environment variables`, `command line`, `set in place` for a key written into the running config (a noun cmdlet, `$config['…']`, or the config's Set method), `code` for a config made from a hashtable or an options graph, and `default` for a value nobody said that the config's types hold. Where two sources hold a key, the later one wins, as in any .NET configuration, and the one named is the winner.

With -Target it returns one target's settled words (Version, Community, User, Timeout, Retries, MaxRepetitions, Deadline, InFlight, Rate, Breaker, Interval, Stagger, its tags, the watches and policies in force), each with its origin in the tree: `default`, `environment <name>`, `scope <path>`, `target row`, or `policy <name>`; for a watch or a policy, why it is in force there.

No output carries a secret: a community or a passphrase is rendered by the host's redactor, `***` by default.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-FathomConfig | Format-List -Property Options, Environments, Plane, Status
```

```Output
Options      : Fathom.FathomConfig
Environments : {core-1, core-2}
Plane        :
Status       : FathomPollStatus { Polls = 0, Answering = 0, Broken = 0, Ticks = 0, Failures = 0, LastTickAt =
               , LastDuration = , LastFailureAt = , LastFailure =  }
```

The lab's config: its Options, the tree of targets it holds, and no plane, since the lab's config pulls nothing.

### EXAMPLE 2
```powershell
(Get-FathomConfig).Environments.Targets.Target | Format-Table -Property Name, EndPoint, Version, Community, Timeout, Retries
```

```Output
Name   EndPoint        Version Community Timeout  Retries
----   --------        ------- --------- -------  -------
core-1 127.0.0.1:1161     V2c ***       00:00:02       1
core-2 127.0.0.1:1162     V2c ***       00:00:02       1
```

Every target the config declares, where and how it is reached. The community renders as `***`.

### EXAMPLE 3
```powershell
$config = Get-FathomConfig
$config['Environments:lab:Timeout']
$config['Environments:lab:Scopes:dc-a:Targets:core-2:Address']
$config.GetSection('Environments:lab:Scopes').GetChildren().Key
```

```Output
00:00:02
127.0.0.1:1162
dc-a
```

The config reads by key path: a key by its path, a section's children by name.

### EXAMPLE 4
```powershell
(Get-FathomConfig).Environments | Get-SnmpValue -Object sysName | Sort-Object -Property Target | Format-Table -Property Target, Object, Value
```

```Output
Target Object    Value
------ ------    -----
core-1 sysName.0 core-1
core-2 sysName.0 core-2
```

The tree pipes into a read: every target node is a device, and each sample carries the name of the target it came from.

### EXAMPLE 5
```powershell
$config = Get-FathomConfig
[string]$config.Environments.Targets['core-1'].Target.EndPoint
$config.Environments['lab'].Scopes['dc-a'].Targets.Name
$null -eq $config.Plane
```

```Output
127.0.0.1:1161
core-1
core-2
True
```

A target node by name, wherever the tree holds it, and a scope's targets by the scope's name; the lab's config pulls nothing, so it has no plane.

### EXAMPLE 6
```powershell
Get-FathomConfig -Effective | ForEach-Object -Process { '{0} = {1} ({2})' -f $_.Key, $_.Value, $_.Source }
```

```Output
Environments:lab:Community = *** (file ./samples/Lab/lab.yaml)
Environments:lab:Retries = 1 (file ./samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:core-1:Address = 127.0.0.1:1161 (file ./samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:core-2:Address = 127.0.0.1:1162 (file ./samples/Lab/lab.yaml)
Environments:lab:Timeout = 00:00:02 (file ./samples/Lab/lab.yaml)
```

Every key the lab's file says, each named by the file it came from; the community is withheld.

### EXAMPLE 7
```powershell
(Get-FathomConfig).Set('Environments:lab:Scopes:dc-a:Timeout', '00:00:05')
Get-FathomConfig -Effective | Where-Object -Property Key -Like '*Timeout' | ForEach-Object -Process { '{0} = {1} ({2})' -f $_.Key, $_.Value, $_.Source }
```

```Output
Environments:lab:Scopes:dc-a:Timeout = 00:00:05 (set in place)
Environments:lab:Timeout = 00:00:02 (file ./samples/Lab/lab.yaml)
```

A key written into the running config sits over the file: the scope's timeout is `set in place`, the environment's is still the file's.

### EXAMPLE 8
```powershell
Get-FathomConfig -Target core-1 | Format-Table -Property Setting, Value, Origin
```

```Output
Setting        Value           Origin
-------        -----           ------
Path           lab/dc-a/core-1 the tree
Address        127.0.0.1:1161 target row
Version        V2c             default
Community      ***             environment lab
User                           default
Timeout        00:00:05        scope lab/dc-a
Retries        1               environment lab
MaxRepetitions 25              default
Deadline                       default
InFlight                       default
Rate                           default
Breaker                        default
Resilience                     default
Interval                       default
Stagger                        default
```

core-1's settled words: its timeout is its scope's, the nearer of the two levels that say one; its retries and community are the environment's; what nobody says is the default.

### EXAMPLE 9
```powershell
(Get-FathomConfig).Options.Environments['lab'] | Format-List -Property Community, Timeout, Retries
```

```Output
Community : ***
Timeout   : 00:00:02
Retries   : 1
```

The config itself, as written: the environment's words, the community withheld.

### EXAMPLE 10
```powershell
Get-FathomConfig | Export-FathomConfig -Path ./fathom.yaml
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
          Timeout: 00:00:05
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
```

The same config as a file says it: the lab's file, with the scope's timeout that Example 2 wrote in place.

### EXAMPLE 11
```powershell
Get-FathomConfig -AsHashtable | ConvertTo-Json -Depth 32
```

```Output
{
  "Environments": {
    "lab": {
      "Community": "***",
      "Timeout": "00:00:02",
      "Retries": 1,
      "Scopes": {
        "dc-a": {
          "Timeout": "00:00:05",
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
```

The config as the shell's own hashtable, written by ConvertTo-Json; its community is withheld.

### EXAMPLE 12
```powershell
Set-FathomEnvironment -Name lab -Interval 1s -Variables @{ Name = 'system'; Objects = 'sysName', 'sysUpTime' } | Out-Null
$config = Get-FathomConfig
$deadline = (Get-Date).AddSeconds(5)
while ($config.Status.Answering -lt 2 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$config.Status | Format-List -Property Polls, Answering, Broken
$config.Plane.Current | Sort-Object -Property Target, { $_.Object.Name } | Format-Table -Property Target, Object, @{ Name = 'Value'; Expression = { [string]$_.Value } }
```

```Output
Polls     : 2
Answering : 2
Broken    : 0


Target Object            Value
------ ------            -----
core-1 sysName.0         core-1
core-1 sysUpTimeInstance 3.04:05:06
core-2 sysName.0         core-2
core-2 sysUpTimeInstance 3.04:05:06
```

A variable written in place starts the plane: Status says both polls answer, and the plane's Current is the latest sample of every object.

### EXAMPLE 13
```powershell
(Get-FathomConfig).Options | Export-FathomConfig -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
      Timeout: 00:00:02
      Retries: 1
      Interval: 00:00:01
      Variables:
      - Name: system
        Objects:
        - sysName
        - sysUpTime
      Scopes:
        dc-a:
          Timeout: 00:00:05
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
```

The config's Options as a file says them: the lab's file, and the variable Example 6 wrote in place.

### EXAMPLE 14
```powershell
$config = Get-FathomConfig
$config['Logging:Level'] = 'Warning'
[object]::ReferenceEquals($config, (Get-FathomConfig))
Set-FathomConfig -Path ./samples/Lab/lab.yaml
[object]::ReferenceEquals($config, (Get-FathomConfig))
```

```Output
True
False
```

A key written in place leaves the same config; a new one set replaces it, and the old one is disposed.

## PARAMETERS

### -AsHashtable
Return the config as an ordered hashtable in its own shape, for ConvertTo-Json.

```yaml
Type: SwitchParameter
Parameter Sets: Hashtable
Aliases:

Required: True
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -IncludeSecret
With -AsHashtable, the credentials as they are, so the hashtable sets the same config again. Without it every secret is `***`.

```yaml
Type: SwitchParameter
Parameter Sets: Hashtable
Aliases:

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Effective
Return every key in force with the source that supplied it. Beside -Target it changes nothing: a target's words are always the effective ones.

```yaml
Type: SwitchParameter
Parameter Sets: Effective, Target
Aliases:

Required: True (Effective), False (Target)
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Target
The target whose settled words to return: a name in the config (`core-1`) or its path (`lab/dc-a/core-1`). A name the config does not declare is a non-terminating error that lists the names it does.

```yaml
Type: String
Parameter Sets: Target
Aliases:

Required: True
Position: Named
Default value: None
Accept pipeline input: False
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

### None

## OUTPUTS

### Fathom.FathomHost
Without a switch: the session's config, live.

### System.Collections.Specialized.OrderedDictionary
With -AsHashtable: the config as an ordered hashtable.

### Fathom.FathomEffectiveValue
With -Effective: Key, Value and Source, one per key in force.

### Fathom.FathomEffectiveSetting
With -Target: Setting, Value and Origin, one per settled word.

## RELATED LINKS

[Set-FathomConfig](Set-FathomConfig.md)

[Test-FathomConfig](Test-FathomConfig.md)

[Export-FathomConfig](Export-FathomConfig.md)

[Watch-SnmpValue](Watch-SnmpValue.md)

[about_Fathom](about_Fathom.md)
