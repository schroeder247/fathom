<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 6. Traps and informs

A **notification** is what a device sends unasked: a **trap**, fire and forget, or an **inform**, which the
manager acknowledges. The configuration's `Receivers` section binds a **receiver** — a stream of notifications
on a socket — and the context's senders send them. There is no cmdlet for either; this step uses the SDK's
own verbs from the prompt, through the context.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`.
- The lab's switches send no notifications, so this step sends its own, as core-1 would.

## Declare a receiver

```powershell
Set-FathomContext -Receivers @{ traps = @{ Bind = '127.0.0.1:0'; Buffer = 256 } }
$receiver = (Get-FathomContext).Receivers.Create('traps')
$receiver.EndPoint.Address.ToString()
```

```Output
127.0.0.1
```

`Bind` is where it listens: port 0 takes any free port, and a real manager binds 162, which needs
privileges. `Buffer` is how many notifications it holds for a reader that has not caught up, and `WhenFull`
what it does beyond that. `Create` opens the socket on first use and hands the same receiver back each time.

In a file the receiver is the `Receivers` section, beside the lab's environment; the context's configuration,
written out, says so:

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
  Receivers:
    traps:
      Bind: 127.0.0.1:0
      Buffer: 256
      WhenFull: Wait
```

## Send a trap, and an inform

A **sender** is minted for a manager — a target whose endpoint is where the receiver listens — and the
notification is built on it: its identity (`snmpTrapOID.0`), the sender's uptime, then the payload. This
one says core-1's second port went down:

```powershell
$manager = [Fathom.Snmp.SnmpTarget]@{ Name = 'manager'; EndPoint = $receiver.EndPoint }
$sender = (Get-FathomContext).Senders.Create($manager)
$linkDown = [Fathom.Snmp.Oid]::Parse((Resolve-SnmpName -Name linkDown))
$ifIndex = [Fathom.Snmp.Oid]::Parse((Resolve-SnmpName -Name ifIndex.2))
$uptime = [timespan](Get-SnmpValue -Target core-1 -Object sysUpTime).Value

[Fathom.SnmpNotifications]::Trap($linkDown, $sender).WithUptime($uptime).Add($ifIndex, [Fathom.Snmp.SnmpValue]::Integer(2)).SendAsync().GetAwaiter().GetResult()
[Fathom.SnmpNotifications]::Inform($linkDown, $sender).WithUptime($uptime).Add($ifIndex, [Fathom.Snmp.SnmpValue]::Integer(2)).SendAsync().GetAwaiter().GetResult()
```

```Output
True
True
```

`SendAsync` answers whether the notification went. For a trap that is "it was sent"; for an inform it is
"the manager acknowledged it" — the receiver acknowledges by the socket the inform arrived on, and a sender
retransmits an unacknowledged inform with the same request id up to the target's `Retries` before answering
`False`.

## Read what arrived

The receiver is a stream (`IAsyncEnumerable<SnmpNotification>`). A cmdlet pipeline is synchronous, so read
it with its cursor — here the two that were sent, waiting up to five seconds for each:

```powershell
$cursor = $receiver.GetAsyncEnumerator([System.Threading.CancellationToken]::None)
foreach ($i in 1..2) {
    if (-not $cursor.MoveNextAsync().AsTask().Wait(5000)) { break }
    $notification = $cursor.Current
    [pscustomobject]@{
        Kind         = $notification.Kind
        From         = $notification.Source.Address
        Notification = Resolve-SnmpName -Name $notification.TrapOid.Text
        Uptime       = $notification.Uptime
        Payload      = ($notification.Varbinds | ForEach-Object -Process { '{0} = {1}' -f (Resolve-SnmpName -Name $_.Oid.Text), $_.Value }) -join '; '
    }
}
"dropped: $($receiver.DroppedCount)"
```

```Output
Kind         : TrapV2
From         : 127.0.0.1
Notification : linkDown
Uptime       : 3.04:05:06
Payload      : ifIndex.2 = 2

Kind         : InformRequest
From         : 127.0.0.1
Notification : linkDown
Uptime       : 3.04:05:06
Payload      : ifIndex.2 = 2

dropped: 0
```

Each notification is one `SnmpNotification`: `Source` (who sent it), `Kind` (`TrapV2` or
`InformRequest`), `TrapOid` (its identity, which the MIB names), `Uptime` (the sender's `sysUpTime.0`),
`Varbinds` (the payload, the preamble stripped) and `Community`. `DroppedCount` counts what the buffer
could not hold — never a silent loss and never a stalled socket. A notification is also the list of its
varbinds, so PowerShell unrolls one written to the pipeline as it stands; shape it into an object first, as
the loop does. A receiver has one reader at a time; a
second `GetAsyncEnumerator` is refused until the first is disposed.

Receiving is where a shell is at its weakest: a loop like this is fine to test a receiver or to drain a
backlog, and a service that reacts to notifications is the C# side — [Traps and informs](../how-to/traps-and-informs.md).

## What a device sends

Point a real device's trap destination at the receiver's address and port — net-snmp's
`snmptrap -v2c -c public <address> '' linkDown ifIndex i 2` sends the same trap from a shell — and the same
loop shows it.

## Clean up

The receiver, its socket included, belongs to the context; a new configuration replaces the context and closes
it:

```powershell
$cursor.DisposeAsync().AsTask().Wait()
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

## Next steps

- [7. Explore the MIB](07-explore-the-mib.md)
- Reference: [Set-FathomContext](../../powershell/Set-FathomContext.md); the `Receivers` section: [Configuration file](../reference/config-file.md)
- The same in C#: [Traps and informs](../how-to/traps-and-informs.md)
