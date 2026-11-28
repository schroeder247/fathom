---
external help file: Fathom.PowerShell.dll-Help.xml
Module Name: Fathom
online version:
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomConfiguration

## SYNOPSIS

The runspace's configuration: as written, as in force with the source of every key, or one target's settled words with where each came from.

## SYNTAX

### Configuration (Default)
```
Get-FathomConfiguration [<CommonParameters>]
```

### Effective
```
Get-FathomConfiguration -Effective [<CommonParameters>]
```

### Target
```
Get-FathomConfiguration [-Effective] -Target <String> [<CommonParameters>]
```

## DESCRIPTION

Without a switch, Get-FathomConfiguration returns the configuration the context was made from and written to since: a FathomConfiguration, the same object Import-FathomConfiguration returns and the context's Options are, its secrets shown as `***`.

With -Effective it returns every key in force, one object per key, each with the source that supplied it: `file <path>` for a JSON or YAML file, `environment variables`, `command line`, `set in place` for a key written into the running context (Set-FathomContext with keys, or the context's Set method), `code` for a context made from a hashtable or an options graph, and `default` for a value nobody said that the configuration's types hold. Where two sources hold a key, the later one wins, as in any .NET configuration, and the one named is the winner.

With -Target it returns one target's settled words (Version, Community, User, Timeout, Retries, MaxRepetitions, Deadline, InFlight, Rate, Breaker, Interval, Stagger, its tags, the watches and policies in force), each with its origin in the tree: `default`, `environment <name>`, `scope <path>`, `target row`, or `policy <name>`; for a watch or a policy, why it is in force there.

No output carries a secret: a community or a passphrase is rendered by the host's redactor, `***` by default.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-FathomConfiguration -Effective | ForEach-Object -Process { '{0} = {1} ({2})' -f $_.Key, $_.Value, $_.Source }
```

```Output
Environments:lab:Community = *** (file ./samples/Lab/lab.yaml)
Environments:lab:Retries = 1 (file ./samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:0:Address = 127.0.0.1:1161 (file ./samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:0:Name = core-1 (file ./samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:1:Address = 127.0.0.1:1162 (file ./samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:1:Name = core-2 (file ./samples/Lab/lab.yaml)
Environments:lab:Timeout = 00:00:02 (file ./samples/Lab/lab.yaml)
```

Every key the lab's file says, each named by the file it came from; the community is withheld.

### EXAMPLE 2
```powershell
(Get-FathomContext).Set('Environments:lab:Scopes:dc-a:Timeout', '00:00:05')
Get-FathomConfiguration -Effective | Where-Object -Property Key -Like '*Timeout' | ForEach-Object -Process { '{0} = {1} ({2})' -f $_.Key, $_.Value, $_.Source }
```

```Output
Environments:lab:Scopes:dc-a:Timeout = 00:00:05 (set in place)
Environments:lab:Timeout = 00:00:02 (file ./samples/Lab/lab.yaml)
```

A key written into the running context sits over the file: the scope's timeout is `set in place`, the environment's is still the file's.

### EXAMPLE 3
```powershell
Get-FathomConfiguration -Target core-1 | Format-Table -Property Setting, Value, Origin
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
Interval                       default
Stagger                        default
```

core-1's settled words: its timeout is its scope's, the nearer of the two levels that say one; its retries and community are the environment's; what nobody says is the default.

### EXAMPLE 4
```powershell
(Get-FathomConfiguration).Environments['lab'] | Format-List -Property Community, Timeout, Retries
```

```Output
Community : ***
Timeout   : 00:00:02
Retries   : 1
```

The configuration itself, as written: the environment's words, the community withheld.

## PARAMETERS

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
The target whose settled words to return: a name in the context (`core-1`) or its path (`lab/dc-a/core-1`). A name the configuration does not declare is a non-terminating error that lists the names it does.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### None

## OUTPUTS

### Fathom.FathomConfiguration
Without a switch: the configuration, its secrets withheld.

### Fathom.FathomEffectiveValue
With -Effective: Key, Value and Source, one per key in force.

### Fathom.FathomEffectiveSetting
With -Target: Setting, Value and Origin, one per settled word.

## RELATED LINKS

[Get-FathomContext](Get-FathomContext.md)

[Set-FathomContext](Set-FathomContext.md)

[Import-FathomConfiguration](Import-FathomConfiguration.md)

[about_Fathom](about_Fathom.md)
