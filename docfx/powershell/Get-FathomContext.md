---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-FathomContext.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-FathomContext

## SYNOPSIS

The runspace's context: the configuration, realised.

## SYNTAX

```
Get-FathomContext [<CommonParameters>]
```

## DESCRIPTION

A runspace has one context from the moment anything asks for one (the empty configuration, realised: no targets, no plane, the standard MIB) until Set-FathomContext says otherwise. Get-FathomContext returns it, and writes a warning when the file the context follows was saved with a change that was not taken (the reason is $ctx.ConfigurationError).

The context is the SDK's FathomContext. It reads like configuration, by key path (`$ctx['Environments:lab:Timeout']`, `$ctx['Environments:lab:Scopes:dc-a:Targets:0:Address']`, `$ctx.GetSection('Watches')`), and what the configuration made is on it: Environments (the tree; `$ctx.Environments.Targets['core-1']` is a target node, `$ctx.Environments['lab'].Scopes['dc-a']` a scope, `$ctx.Environments.Targets` every target node), Plane (the observation the configuration's `Watches:` section declares, or `$null` without one), Status (what the plane's polls know about themselves: Polls, Answering, Broken, Ticks, Failures, LastTickAt, LastDuration, LastFailureAt, LastFailure), Channels, Receivers, Senders and Agents (the factories the configuration's sections describe), Mib (the MIB names resolve against), Options (the configuration bound and validated, a FathomConfiguration like the one Import-FathomConfiguration returns), Files (the files the configuration was read from, as full paths) and ToDictionary() (the configuration as a plain tree). Shown on its own, a context is a summary: its files, any configuration error, its environments and targets, how its polls are going, its receivers and agents, and how many modules its MIB has; `Format-List *` shows everything on it.

The same object comes back after every Set-FathomContext that writes keys in place or that a saved file changes; a new configuration, through -Properties, -Path or the pipeline, replaces it.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-FathomContext | Format-List -Property Options, Environments, Plane, Status
```

```Output
Options      : Fathom.FathomConfiguration
Environments : {core-1, core-2}
Plane        :
Status       : FathomPollStatus { Polls = 0, Answering = 0, Broken = 0, Ticks = 0, Failures = 0, LastTickAt =
               , LastDuration = , LastFailureAt = , LastFailure =  }
```

The lab's context: the configuration it was made from, the tree of targets it holds, and no plane, since the lab's configuration declares no watches.

### EXAMPLE 2
```powershell
(Get-FathomContext).Environments.Targets.Target | Format-Table -Property Name, EndPoint, Version, Community, Timeout, Retries
```

```Output
Name   EndPoint        Version Community Timeout  Retries
----   --------        ------- --------- -------  -------
core-1 127.0.0.1:1161     V2c ***       00:00:02       1
core-2 127.0.0.1:1162     V2c ***       00:00:02       1
```

Every target the configuration declares, where and how it is reached. The community renders as `***`.

### EXAMPLE 3
```powershell
$ctx = Get-FathomContext
$ctx['Environments:lab:Timeout']
$ctx['Environments:lab:Scopes:dc-a:Targets:1:Address']
$ctx.GetSection('Environments:lab:Scopes').GetChildren().Key
```

```Output
00:00:02
127.0.0.1:1162
dc-a
```

The context reads like configuration: a key by its path, a section's children by name.

### EXAMPLE 4
```powershell
(Get-FathomContext).Environments | Get-SnmpValue -Object sysName | Sort-Object -Property Target
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
core-2             sysName                      core-2
```

The tree pipes into a read: every target node is a device, and each sample carries the name of the target it came from.

### EXAMPLE 5
```powershell
$ctx = Get-FathomContext
[string]$ctx.Environments.Targets['core-1'].Target.EndPoint
$ctx.Environments['lab'].Scopes['dc-a'].Targets.Name
$null -eq $ctx.Plane
```

```Output
127.0.0.1:1161
core-1
core-2
True
```

A target node by name, wherever the tree holds it, and a scope's targets by the scope's name; the lab's configuration declares no watches, so it has no plane.

### EXAMPLE 6
```powershell
Set-FathomContext -Watches @{ system = @{ Objects = @('sysName', 'sysUpTime'); Interval = '1s' } }
$ctx = Get-FathomContext
$deadline = (Get-Date).AddSeconds(5)
while ($ctx.Status.Answering -lt 2 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$ctx.Status | Format-List -Property Polls, Answering, Broken
$ctx.Plane.Current | Sort-Object -Property Target, { $_.Object.Name }
```

```Output
Polls     : 2
Answering : 2
Broken    : 0


Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
core-1             sysUpTime                    3.04:05:06.00
core-2             sysName                      core-2
core-2             sysUpTime                    3.04:05:06.00
```

A watch written in place starts the plane: Status says both polls answer, and the plane's Current is the latest sample of every object.

### EXAMPLE 7
```powershell
(Get-FathomContext).Options | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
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
      - sysUpTime
      Interval: 00:00:01
```

The context's Options as a file says them: the lab's file, and the `Watches:` section the key in Example 6 wrote in place.

### EXAMPLE 8
```powershell
$ctx = Get-FathomContext
Set-FathomContext -Logging @{ Level = 'Warning' }
[object]::ReferenceEquals($ctx, (Get-FathomContext))
Set-FathomContext -Path ./samples/Lab/lab.yaml
[object]::ReferenceEquals($ctx, (Get-FathomContext))
```

```Output
True
False
```

Keys written in place leave the same context; a new configuration replaces it, and the old one is disposed.

## PARAMETERS

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### None

## OUTPUTS

### Fathom.FathomContext
The runspace's context.

## RELATED LINKS

[Set-FathomContext](Set-FathomContext.md)

[Watch-SnmpValue](Watch-SnmpValue.md)

[about_Fathom](about_Fathom.md)
