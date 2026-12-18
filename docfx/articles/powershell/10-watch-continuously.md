<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 10. Watch continuously

A read is one instant. The configuration's **variables** declare what the context pulls, how often, and from
which targets: an environment, a scope or a target says `Variables:`, and everything beneath pulls it. What
they pull is the **plane**, started with the context and running until the context is replaced; a **watch** is
a named view of it. From the
prompt, three things answer questions about it: the context's `Status` (what the polls know about
themselves), the plane's `Current` (the latest sample of every object), and `Watch-SnmpValue` (the samples
as they arrive). The concepts behind them are in [Watching](../concepts/watching.md).

## Prerequisites

- The lab is running and the session's context is the lab's configuration, as in
  [step 9](09-config-files.md): `Set-FathomContext -Path ./samples/Lab/lab.yaml`.

## Pull a variable

The lab's configuration pulls nothing, so it has no plane. Writing a variable into the lab environment starts
one at once; the variable here pulls the operational status of every port on both switches, every second —
`ifOperStatus` is a column, and its name means every row of it:

```powershell
Set-FathomContext -Environments @{ lab = @{ Variables = @( @{ Name = 'ports'; Objects = @('ifOperStatus'); Interval = '1s' } ) } }
(Get-FathomContext).Plane | Format-Table -Property Leaves, Readers
```

```Output
Leaves Readers
------ -------
     2       0
```

One leaf per target: on the variable's interval, each switch is walked for the column, one sample per port.
`Readers` counts who is reading the plane's stream right now: nobody yet.

In a file the variable is a `Variables:` list on the lab's environment; the context's configuration, written
out with `Export-FathomConfiguration`, says so:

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
      Variables:
      - Name: ports
        Objects:
        - ifOperStatus
        Interval: 00:00:01
```

## The status

`Status` is what the polls know about themselves, merged up the tree. The polls have only just started, so
the loop waits until both answer:

```powershell
$ctx = Get-FathomContext
$deadline = (Get-Date).AddSeconds(5)
while ($ctx.Status.Answering -lt 2 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$ctx.Status | Format-List -Property Polls, Answering, Broken, Failures, LastFailure
$ctx.Status.Ticks -gt 0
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
$ctx.Plane.Current | Sort-Object -Property Target, { $_.Object.Name } | Format-Table -Property Target, Object, Value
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
Watch-SnmpValue -Where 'Value.ToInt64() == 2' -First 1 | Format-Table -Property Target, Object, Value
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
Set-FathomContext -Watches @{ 'core-1-ports' = @{ Where = 'Target == "core-1"' } }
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

A target that is down is counted, not fatal. Here the configuration gains a third target at an address where
nothing listens, with a short timeout and no retries so its failure comes quickly:

```powershell
$properties = @{
    Environments = @{
        lab = @{
            Community = 'public'
            Timeout   = '1s'
            Retries   = 0
            Scopes    = @{
                'dc-a' = @{
                    Targets = @(
                        @{ Name = 'core-1'; Address = '127.0.0.1:1161' }
                        @{ Name = 'core-2'; Address = '127.0.0.1:1162' }
                        @{ Name = 'edge-9'; Address = '127.0.0.1:1' }
                    )
                }
            }
            Variables = @( @{ Objects = @('sysUpTime'); Interval = '1s' } )
        }
    }
}
Set-FathomContext -Properties $properties
$ctx = Get-FathomContext
$deadline = (Get-Date).AddSeconds(10)
while (($ctx.Status.Answering -lt 2 -or $ctx.Status.Failures -lt 1) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
$ctx.Status | Format-List -Property Polls, Answering, Broken, LastFailure
$ctx.Plane.Current | Sort-Object -Property Target | Format-Table -Property Target, Object, @{ Name = 'UpTime'; Expression = { $_.Value } }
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
value, since it never answered. `Broken` would count targets whose breaker is open, had the configuration
declared a `Breaker`. When the device comes back, `Answering` climbs again at the next tick, and the polls
never restart.

The configuration that `-Properties` set, as a file says it:

```powershell
$ctx.Options | Export-FathomConfiguration -Path ./fathom.yaml
Get-Content -Path ./fathom.yaml
```

```Output
Fathom:
  Environments:
    lab:
      Timeout: 00:00:01
      Retries: 0
      Community: '***'
      Scopes:
        dc-a:
          Targets:
          - Address: 127.0.0.1:1161
            Name: core-1
          - Address: 127.0.0.1:1162
            Name: core-2
          - Address: 127.0.0.1:1
            Name: edge-9
      Variables:
      - Objects:
        - sysUpTime
        Interval: 00:00:01
```

## The stream is the C# side

The plane is also a stream: every sample as it arrives, with `Where`, `Select` and `Windows` over the time
axis. Reacting to samples in code is [Watch](../tutorial/05-watch.md) in the C# tutorial; from the prompt,
`Status`, `Current` and `Watch-SnmpValue` answer the questions a prompt asks.

## Clean up

The next configuration set with `Set-FathomContext -Properties` or `-Path` replaces the context, and the plane
stops with it:

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
$null -eq (Get-FathomContext).Plane
```

```Output
True
```

## Next steps

- [11. Compare and test](11-compare-and-test.md)
- Reference: [Get-FathomContext](../../powershell/Get-FathomContext.md) ·
  [Watch-SnmpValue](../../powershell/Watch-SnmpValue.md) · the `Variables` and `Watches` sections:
  [Configuration file](../reference/config-file.md)
