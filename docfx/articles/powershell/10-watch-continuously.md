<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 10. Watch continuously

A read is one instant. The config's **variables** declare what it pulls, how often, and from
which targets: an environment, a scope or a target says `Variables:`, and everything beneath pulls it. What
they pull is the **plane**, started with the config and running until it is replaced; a **watch** is
a named view of it. From the
prompt, three things answer questions about it: the config's `Status` (what the polls know about
themselves), the plane's `Current` (the latest sample of every object), and `Watch-SnmpValue` (the samples
as they arrive). The concepts behind them are in [Watching](../concepts/watching.md).

## Prerequisites

- The lab is running and the session's config is the lab's, as in
  [step 9](09-config-files.md): `Set-FathomConfig -Path ./samples/Lab/lab.yaml`.

## Pull a variable

The lab's config pulls nothing, so it has no plane. Writing a variable into the lab environment starts
one at once; the variable here pulls the operational status of every port on both switches, every second —
`ifOperStatus` is a column, and its name means every row of it:

```powershell
Set-FathomEnvironment -Name lab -Variables @{ Name = 'ports'; Objects = 'ifOperStatus'; Interval = '1s' } | Out-Null
(Get-FathomConfig).Plane | Format-Table -Property Leaves, Readers
```

```Output
Leaves Readers
------ -------
     2       0
```

One leaf per target: on the variable's interval, each switch is walked for the column, one sample per port.
`Readers` counts who is reading the plane's stream right now: nobody yet.

In a file the variable is a `Variables:` list on the lab's environment; the session's config, written
out with `Export-FathomConfig`, says so:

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
      Variables:
      - Name: ports
        Objects:
        - ifOperStatus
        Interval: 00:00:01
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
```

## The status

`Status` is what the polls know about themselves, merged up the tree. The polls have only just started, so
the loop waits until both answer:

```powershell
$config = Get-FathomConfig
$deadline = (Get-Date).AddSeconds(5)
while ($config.Status.Answering -lt 2 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$config.Status | Format-List -Property Polls, Answering, Broken, Failures, LastFailure
$config.Status.Ticks -gt 0
```

```Output
Polls       : 2
Answering   : 2
Broken      : 0
Failures    : 0
LastFailure :

True
```

Two polls, both answering, nothing broken and nothing failed. `Ticks` grows by one per poll per interval, and
`LastTickAt` says when the last one was.

## The latest value of everything

`Current` is the latest sample of every object the plane has seen, read without draining anything:

```powershell
$config.Plane.Current | Sort-Object -Property Target, { $_.Object.Name } | Format-Table -Property Target, Object, Value
```

```Output
Target Object         Value
------ ------         -----
core-1 ifOperStatus.1 up
core-1 ifOperStatus.2 down
core-2 ifOperStatus.1 up
core-2 ifOperStatus.2 up
```

core-1's second port is down. Read `Current` again a moment later and the `At` of each
sample has moved on.

## The samples as they arrive

`Watch-SnmpValue` is the plane, live: every sample as it is polled, filtered in the plane's own grammar,
until `-First` (or Ctrl+C) stops it. Here, the first sample of a port that is down:

```powershell
Watch-SnmpValue -Where 'Value == 2' -First 1 | Format-Table -Property Target, Object, Value
```

```Output
Target Object         Value
------ ------         -----
core-1 ifOperStatus.2 down
```

The predicate grammar and more examples are on [Watch-SnmpValue](../../powershell/Watch-SnmpValue.md).

## Name a watch

A predicate you keep is a **watch**: a named view of the plane that polls nothing of its own. It narrows the
samples with `Where`, feeds the sinks it names, and carries rules that log when a sample matches. Here the
view of core-1's ports:

```powershell
Add-FathomWatch -Name core-1-ports -Where 'Target == "core-1"' | Out-Null
Watch-SnmpValue -Watch core-1-ports -First 2 | Sort-Object -Property { $_.Object.Name } | Format-Table -Property Target, Object, Value
```

```Output
Target Object         Value
------ ------         -----
core-1 ifOperStatus.1 up
core-1 ifOperStatus.2 down
```

Only core-1's samples come through, though the plane still pulls both switches.

## A target that does not answer

A target that is down is counted, not fatal. Here a new config has a third target at an address where
nothing listens, with a short timeout and no retries so its failure comes quickly:

```powershell
New-FathomConfig | Set-FathomConfig
Add-FathomEnvironment -Name lab -Community public -Timeout 1s -Retries 0 -Variables @{ Objects = 'sysUpTime'; Interval = '1s' } | Out-Null
Add-SnmpTarget -Name core-1 -Address 127.0.0.1:1161 -Environment lab -Scope dc-a | Out-Null
Add-SnmpTarget -Name core-2 -Address 127.0.0.1:1162 -Environment lab -Scope dc-a | Out-Null
Add-SnmpTarget -Name edge-9 -Address 127.0.0.1:1 -Environment lab -Scope dc-a | Out-Null
$config = Get-FathomConfig
$deadline = (Get-Date).AddSeconds(10)
while (($config.Status.Answering -lt 2 -or $config.Status.Failures -lt 1) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$config.Status | Format-List -Property Polls, Answering, Broken, LastFailure
$config.Plane.Current | Sort-Object -Property Target | Format-Table -Property Target, Object, @{ Name = 'UpTime'; Expression = { $_.Value } }
```

```Output
Polls       : 3
Answering   : 2
Broken      : 0
LastFailure : SnmpUnreachableException: '127.0.0.1:1' did not answer within 1s


Target Object            UpTime
------ ------            ------
core-1 sysUpTimeInstance 3.04:05:06
core-2 sysUpTimeInstance 3.04:05:06
```

Three polls, two answering; the dark one's failures are counted and the last one named. It has no latest
value, since it never answered. `Broken` would count targets whose breaker is open, had the config
declared a `Breaker`. When the device comes back, `Answering` climbs again at the next tick, and the polls
never restart.

The config those cmdlets wrote, as a file says it:

```powershell
$config.Options | Export-FathomConfig -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Community: '***'
      Timeout: 00:00:01
      Retries: 0
      Variables:
      - Name: sysUpTime
        Objects:
        - sysUpTime
        Interval: 00:00:01
      Scopes:
        dc-a:
          Targets:
            core-1:
              Address: 127.0.0.1:1161
            core-2:
              Address: 127.0.0.1:1162
            edge-9:
              Address: 127.0.0.1:1
```

## The stream is the C# side

The plane is also a stream: every sample as it arrives, with `Where`, `Select` and `Windows` over the time
axis. Reacting to samples in code is [Watch](../tutorial/05-watch.md) in the C# tutorial; from the prompt,
`Status`, `Current` and `Watch-SnmpValue` answer the questions a prompt asks.

## Clean up

The next config set with `Set-FathomConfig` replaces this one, and the plane stops with it:

```powershell
Set-FathomConfig -Path ./samples/Lab/lab.yaml
$null -eq (Get-FathomConfig).Plane
```

```Output
True
```

## Next steps

- [11. Compare and test](11-compare-and-test.md)
- Reference: [Get-FathomConfig](../../powershell/Get-FathomConfig.md) ·
  [Watch-SnmpValue](../../powershell/Watch-SnmpValue.md) · the `Variables` and `Watches` sections:
  [Config file](../reference/config-file.md)
