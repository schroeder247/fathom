<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 6. Traps and informs

A **notification** is what a device sends unasked: a **trap**, fire and forget, or an **inform**, which the
manager acknowledges. The configuration's `Receivers` section binds a **receiver** — a stream of notifications
on a socket — and `Receive-SnmpTrap` reads it onto the pipeline. Sending is what a device does, so it has no
cmdlet: this step sends with the SDK's own verbs from the prompt, through the context's senders.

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
$uptime = (Get-SnmpValue -Target core-1 -Object sysUpTime).Value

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

`Receive-SnmpTrap` writes each notification to the pipeline as it arrives, until it is stopped (Ctrl+C), `-First`
have arrived, or `-Timeout` has passed — here the two that were sent, giving up after five seconds:

```powershell
Receive-SnmpTrap -Receiver traps -First 2 -Timeout 5s | Format-List -Property Kind, Notification, Uptime, Payload
"dropped: $($receiver.DroppedCount)"
```

```Output
Kind         : TrapV2
Notification : linkDown
Uptime       : 3.04:05:06
Payload      : ifIndex.2 = 2

Kind         : InformRequest
Notification : linkDown
Uptime       : 3.04:05:06
Payload      : ifIndex.2 = 2

dropped: 0
```

Each notification is one `SnmpNotification`: `Source` (who sent it), `Kind` (`TrapV2` or `InformRequest`),
`TrapOid` (its identity), `Uptime` (the sender's `sysUpTime.0`), `Varbinds` (the payload, the preamble stripped) and
`Community`. In the shell it also has `Notification`, the identity as the MIB names it, and `Payload`, the varbinds
as the screen shows them, so `Where-Object -Property Notification -EQ -Value linkDown` keeps the link-downs.
`-Receiver` can be left out when the context declares one receiver; at the prompt a notification is a row of
`Kind`, `Source`, `Notification`, `Uptime` and `Payload`.

The receiver belongs to the context, not the command: what arrives while nothing reads waits in its buffer
(`Buffer`, 256 here) for the next `Receive-SnmpTrap`, and `DroppedCount` counts what the buffer could not hold —
never a silent loss and never a stalled socket; the cmdlet warns when it is not zero. A receiver has one reader at
a time. A notification is also the list of its varbinds, so a script that writes one out of a `ForEach-Object`
block unrolls it; select its properties instead, as `Format-List` does here.

Receiving is where a shell is at its weakest: the cmdlet is for testing a receiver, draining a backlog or watching
a device at the prompt, and a service that reacts to notifications is the C# side — [Traps and informs](../how-to/traps-and-informs.md).

## What a device sends

Point a real device's trap destination at the receiver's address and port — net-snmp's
`snmptrap -v2c -c public <address> '' linkDown ifIndex i 2` sends the same trap from a shell — and
`Receive-SnmpTrap` shows it.

## Clean up

The receiver, its socket included, belongs to the context; a new configuration replaces the context and closes
it:

```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
```

## Next steps

- [7. Explore the MIB](07-explore-the-mib.md)
- Reference: [Receive-SnmpTrap](../../powershell/Receive-SnmpTrap.md), [Set-FathomContext](../../powershell/Set-FathomContext.md); the `Receivers` section: [Configuration file](../reference/config-file.md)
- The same in C#: [Traps and informs](../how-to/traps-and-informs.md)
