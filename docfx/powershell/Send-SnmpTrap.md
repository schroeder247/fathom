---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Send-SnmpTrap.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Send-SnmpTrap

## SYNOPSIS

Send a trap, or an inform, to a manager.

## SYNTAX

```
Send-SnmpTrap [-Target] <Object> [-Notification] <String> [[-Payload] <IDictionary>] [-Uptime <TimeSpan>] [-Inform] [-PassThru] [-Community <String>] [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-Context <FathomContext>] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Send-SnmpTrap sends a notification the way a device does: unasked, to a manager. The notification is named from the MIB (`linkDown`, `coldStart`, or a dotted OID), and -Payload is a hashtable of objects and values, each value typed by its MIB definition, so an enumeration takes its label and a counter its number. -Uptime is the sender's sysUpTime.0 at the event; when it is not given, how long this session's process has been up.

The manager is -Target in any of the forms a read takes: a name in the context, an address (`nms-1:162`), a target, or the endpoint a receiver listens on (`$receiver.EndPoint`). The send goes through the context's sender for it, with the manager's community, version or v3 user.

A trap is sent once and never answered. -Inform sends an InformRequest, which the manager acknowledges; an unacknowledged inform is sent again with the same request id up to the target's Retries, and one nobody acknowledges is an InformNotAcknowledged error naming the manager. Nothing is written on success, as for any Send verb; -PassThru writes the notification that went.

The lab the examples below run against is described in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
$ctx = Get-FathomContext
$ctx['Receivers:traps:Bind'] = '127.0.0.1:0'
$receiver = $ctx.Receivers.Create('traps')
Send-SnmpTrap -Target $receiver.EndPoint -Notification linkDown -Payload @{ 'ifIndex.2' = 2 }
Receive-SnmpTrap -First 1 -Timeout 5s | Format-Table -Property Kind, Notification, Payload
```

```Output
  Kind Notification Payload
  ---- ------------ -------
TrapV2 linkDown     ifIndex.2 = 2
```

A receiver on a free loopback port, and a trap sent to it as core-1 would send one: its second port went down.

### EXAMPLE 2
```powershell
Send-SnmpTrap -Target $receiver.EndPoint -Notification linkDown -Payload @{ 'ifIndex.2' = 2; 'ifOperStatus.2' = 'down' } -Uptime 3.04:05:06 -Inform -PassThru | Format-List -Property Kind, Notification, Uptime, Payload
```

```Output
Kind         : InformRequest
Notification : linkDown
Uptime       : 3.04:05:06
Payload      : ifIndex.2 = 2; ifOperStatus.2 = down
```

With the receiver of Example 1: an inform, acknowledged, and written back with -PassThru. `'down'` is the label ifOperStatus's MIB gives the value 2.

### EXAMPLE 3
```powershell
Send-SnmpTrap -Target 127.0.0.1:1 -Notification coldStart -Inform -Timeout 200ms -Retries 0 -ErrorAction SilentlyContinue -ErrorVariable failed
$failed.Exception.Message
```

```Output
127.0.0.1:1 did not acknowledge the inform within 1 attempt(s) of 0.2s
```

An inform to where nothing listens: not acknowledged, and an error says so.

## PARAMETERS

### -Target
The manager: a name in the context (`nms-1`), an address (`host`, `host:port`, `[::1]:162`), a target, a node of the tree, an endpoint (`$receiver.EndPoint`), or a row with a Target, Address, ComputerName, HostName, IPAddress, Host or Name column. Several are each sent to in turn.

```yaml
Type: Object
Parameter Sets: (All)
Aliases: ComputerName, Address, Name

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: False
```

### -Notification
The notification, by its MIB name (`linkDown`, `coldStart`) or a dotted OID. Names tab-complete.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: True
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Payload
The varbinds it carries: object names (or OIDs) to values, each value typed by its MIB definition (`@{ 'ifOperStatus.2' = 'down' }`). A value already an SnmpValue is sent as it is; a value for an object no loaded MIB defines is refused. The varbinds go in tree order, which is the order of a notification's OBJECTS clause for the standard MIBs, or in the order an `[ordered]` hashtable gives.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: 2
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Uptime
The sender's uptime at the event (sysUpTime.0). How long this session's process has been up when not given.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The process's uptime
Accept pipeline input: False
Accept wildcard characters: False
```

### -Inform
Send an InformRequest, which the manager acknowledges, rather than a trap.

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

### -PassThru
Write the notification that went.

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

### -Community
The community string, for an address given here; `public` when not given.

```yaml
Type: String
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: public
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Timeout
How long one exchange may take: seconds (`5`), or with a unit (`500ms`, `2s`, `1m`), or a timespan. For an inform, how long each attempt waits for the acknowledgement.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases: TimeoutSeconds

Required: False
Position: Named
Default value: 5s
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Retries
How many times an unacknowledged inform is sent again; 2 when not given.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 2
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Version
The protocol version, for an address given here; v2c when not given. An inform needs v2c or v3.

```yaml
Type: SnmpVersion
Parameter Sets: (All)
Aliases:
Accepted values: V1, V2c, V3

Required: False
Position: Named
Default value: V2c
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -User
For SNMPv3: a user the context declares (Add-SnmpUser), by name. Naming one implies -Version V3.

```yaml
Type: String
Parameter Sets: (All)
Aliases: UserName

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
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

### -WhatIf
Shows what would happen if the cmdlet runs. The cmdlet is not run.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: wi

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Confirm
Prompts you for confirmation before running the cmdlet.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: cf

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.Object
A manager, as -Target takes one.

## OUTPUTS

### Fathom.SnmpNotification
With -PassThru, the notification that went.

## NOTES

In C# the same send is `sender.Trap(oid).Add(…).SendAsync()`, on a sender the context's Senders made for the manager.

## RELATED LINKS

[Receive-SnmpTrap](Receive-SnmpTrap.md)

[Resolve-SnmpName](Resolve-SnmpName.md)
