---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Receive-SnmpTrap.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Receive-SnmpTrap

## SYNOPSIS

The traps and informs a receiver hears, as they arrive, until stopped.

## SYNTAX

```
Receive-SnmpTrap [[-Receiver] <String>] [-First <Int32>] [-Timeout <TimeSpan>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Receive-SnmpTrap reads one of the context's receivers, the sockets the configuration's `Receivers:` section binds, and writes each notification to the pipeline as it arrives: an SnmpNotification, with Source (who sent it), Kind (TrapV2, InformRequest, or Trap for SNMPv1), TrapOid (which notification it is), Uptime (the sender's sysUpTime.0), Varbinds (the payload) and Community. In the shell it also has Notification, the TrapOid as the MIB names it (`linkDown`), and Payload, the varbinds as the screen shows them (`ifIndex.2 = 2`). An inform is acknowledged by the receiver when it arrives, whether or not anything reads it.

It keeps going until it is stopped: Ctrl+C, -First, -Timeout, or a downstream `Select-Object -First`. Nothing arriving before -Timeout is not an error.

The receiver belongs to the context, not to the command: it is opened on first use and kept open, so what arrives while nothing reads waits in its buffer (the receiver's `Buffer`) for the next Receive-SnmpTrap. When the buffer has had to drop notifications, Receive-SnmpTrap warns with the count. A receiver has one reader at a time: a script that holds the receiver's own cursor (`(Get-FathomContext).Receivers.Create(name).GetAsyncEnumerator(...)`) must dispose it first.

While it waits, Receive-SnmpTrap writes what the context logs to its own streams, as Watch-SnmpValue does: a notification the receiver refused (a v3 one from an unknown user, say) is a record of this cmdlet's.

A notification is also the list of its varbinds. Receive-SnmpTrap writes each one whole, and the prompt shows it as one row; a script block that outputs one itself (`ForEach-Object -Process { $_ }`) has PowerShell unroll it into its varbinds, so select properties instead.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$ctx = Get-FathomContext
$ctx['Receivers:traps:Bind'] = '127.0.0.1:0'
$ctx['Receivers:traps:Buffer'] = 256
$receiver = (Get-FathomContext).Receivers.Create('traps')
$sender = (Get-FathomContext).Senders.Create([Fathom.Snmp.SnmpTarget]@{ Name = 'manager'; EndPoint = $receiver.EndPoint })
$linkDown = [Fathom.Snmp.Oid]::Parse((Resolve-SnmpName -Name linkDown))
$ifIndex = [Fathom.Snmp.Oid]::Parse((Resolve-SnmpName -Name ifIndex.2))
$uptime = (Get-SnmpValue -Target core-1 -Object sysUpTime).Value
$null = [Fathom.SnmpNotifications]::Trap($linkDown, $sender).WithUptime($uptime).Add($ifIndex, [Fathom.Snmp.SnmpValue]::Integer(2)).SendAsync().GetAwaiter().GetResult()
Receive-SnmpTrap -First 1 -Timeout 5s | Format-Table -Property Kind, Notification, Uptime, Payload
```

```Output
  Kind Notification Uptime     Payload
  ---- ------------ ------     -------
TrapV2 linkDown     3.04:05:06 ifIndex.2 = 2
```

A receiver on a free loopback port, a trap sent to it as core-1 would send one (its second port went down), and the trap as it arrived. The context declares one receiver, so -Receiver is not needed.

### EXAMPLE 2
```powershell
$null = [Fathom.SnmpNotifications]::Trap($linkDown, $sender).WithUptime($uptime).Add($ifIndex, [Fathom.Snmp.SnmpValue]::Integer(2)).SendAsync().GetAwaiter().GetResult()
$null = [Fathom.SnmpNotifications]::Inform($linkDown, $sender).WithUptime($uptime).Add($ifIndex, [Fathom.Snmp.SnmpValue]::Integer(2)).SendAsync().GetAwaiter().GetResult()
Receive-SnmpTrap -Receiver traps -First 2 -Timeout 5s | Where-Object -Property Kind -EQ -Value InformRequest | Format-List -Property Kind, Notification, Payload
```

```Output
Kind         : InformRequest
Notification : linkDown
Payload      : ifIndex.2 = 2
```

With the receiver and sender of Example 1: a trap and an inform, both waiting in the receiver's buffer by the time it is read, and only the inform kept.

### EXAMPLE 3
```powershell
Receive-SnmpTrap -Receiver traps -Timeout 1s
(Get-FathomContext).Receivers.Create('traps').DroppedCount
```

```Output
0
```

Nothing more was sent, so a second of listening writes nothing, and the receiver has dropped nothing.

### EXAMPLE 4
```powershell
Set-FathomContext -Path ./samples/Lab/lab.yaml
Receive-SnmpTrap -Timeout 1s
```

```Output
Receive-SnmpTrap: the context declares no receiver: give it one ($ctx['Receivers:traps:Bind'] = '0.0.0.0:162', or Receivers: in the configuration) before receiving
```

The lab's configuration declares no receiver, so there is nothing to read; Receive-SnmpTrap says how to declare one.

## PARAMETERS

### -Receiver
The receiver to read, by its name in the context's `Receivers:` section. When not given, the one receiver the context declares; a context that declares several asks which.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: 0
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -First
Stop after this many notifications. When not given, the cmdlet writes notifications until it is stopped.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Timeout
How long to listen: `30s`, `5m`, `1h` (a bare number is seconds). When not given, the cmdlet listens until it is stopped. Nothing arriving in time is not an error.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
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

### None

## OUTPUTS

### Fathom.SnmpNotification
One per trap or inform, as it arrived.

## NOTES

Binding port 162, where devices send by default, needs privileges (root, or CAP_NET_BIND_SERVICE, on Linux). A service that reacts to notifications is the C# side: the receiver is an IAsyncEnumerable<SnmpNotification>, and the SDK's how-to "Traps and informs" shows it.

## RELATED LINKS

[Set-FathomContext](Set-FathomContext.md)

[Watch-SnmpValue](Watch-SnmpValue.md)

[Resolve-SnmpName](Resolve-SnmpName.md)

[about_Fathom](about_Fathom.md)
