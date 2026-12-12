---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Send-SnmpTrap.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Send-SnmpTrap

## SYNOPSIS

Sends a trap, or with -Inform an inform, to a manager: the notification by its MIB name, its varbinds typed by the MIB.

## SYNTAX

```
Send-SnmpTrap [-Target] <Object> [-Notification] <String> [-Varbind <IDictionary>] [-Uptime <TimeSpan>] [-Inform]
 [-Community <String>] [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-WhatIf]
 [-Confirm] [<CommonParameters>]
```

## DESCRIPTION

Send-SnmpTrap sends one notification to each manager -Target names: an address, a name in the context, or anything a device cmdlet takes. An address without a port is UDP 162, where managers listen (RFC 3417), not an agent's 161, and so is a name the context declares whose address names no port: a target row's address otherwise means an agent's.

The notification is its snmpTrapOID.0: a NOTIFICATION-TYPE's name, such as `linkDown` or `coldStart`, or the dotted OID of one no loaded MIB defines. A name the MIB defines as anything else, such as `sysName`, is refused. -Varbind is its payload, object names and their values typed by the MIB as Set-SnmpValue types one: an enumeration by its label, an OID by its name. `[ordered]@{}` keeps their order; a value that is already an SnmpValue goes as it is. The sysUpTime.0 it carries is how long this session has been up, unless -Uptime says.

A trap is sent and not answered. An inform is acknowledged by the manager, and sent again, the same request, as -Retries says until it is (RFC 3413). An inform nobody acknowledges is a non-terminating error, SnmpNoAnswer with the category ConnectionError, as a device that does not answer is. SNMPv1 has no inform, so -Inform at version 1 is refused before anything is sent.

Send-SnmpTrap writes nothing when it succeeds, and -WhatIf says what it would send and where.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Set-FathomContext -Receivers @{ traps = @{ Bind = '127.0.0.1:0'; Buffer = 256 } }
$manager = (Get-FathomContext).Receivers.Create('traps').EndPoint.ToString()
Send-SnmpTrap -Target $manager -Notification linkDown -Varbind @{ 'ifIndex.2' = 2 }
Receive-SnmpTrap -First 1 -Timeout 5s | Format-Table -Property Kind, Notification, Payload
```

```Output
  Kind Notification Payload
  ---- ------------ -------
TrapV2 linkDown     ifIndex.2 = 2
```

A receiver on a free loopback port stands in for the manager, and a trap sent to it, as core-1 would send one when its second port goes down, arrives named by the MIB.

### EXAMPLE 2
```powershell
$uptime = (Get-SnmpValue -Target core-1 -Object sysUpTime).Value
$event = [ordered]@{ 'ifIndex.2' = 2; 'ifAdminStatus.2' = 'down' }
Send-SnmpTrap -Target $manager -Notification linkDown -Varbind $event -Uptime $uptime -Inform
Receive-SnmpTrap -First 1 -Timeout 5s | Format-List -Property Kind, Notification, Uptime, Payload
```

```Output
Kind         : InformRequest
Notification : linkDown
Uptime       : 3.04:05:06
Payload      : ifIndex.2 = 2; ifAdminStatus.2 = down
```

With the receiver of Example 1: an inform, which the receiver acknowledged, carrying core-1's uptime and two varbinds in the order given, the enumeration written by its label.

### EXAMPLE 3
```powershell
Send-SnmpTrap -Target 127.0.0.1 -Notification coldStart -WhatIf
```

```Output
What if: Performing the operation "Send SNMP trap" on target "127.0.0.1:162 coldStart".
```

An address without a port means the manager's port, 162; -WhatIf says so, and sends nothing.

### EXAMPLE 4
```powershell
Send-SnmpTrap -Target 127.0.0.1:9 -Notification coldStart -Inform -Timeout 1s -Retries 1
```

```Output
Send-SnmpTrap: '127.0.0.1:9' did not acknowledge the inform (2 attempt(s) of 1s)
```

Nothing listens on port 9, so the inform is sent twice and never acknowledged: a non-terminating error, which -ErrorAction Stop makes stop a script.

## PARAMETERS

### -Target
The manager: an address (`host`, `host:port`, `[::1]:162`; port 162 when not given), a name the context declares (on 162 unless its declared address names a port), or anything a device cmdlet takes as its target. Several are each sent to in turn.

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
The notification: a NOTIFICATION-TYPE's name (`linkDown`, `coldStart`), or a dotted OID. It is sent as the notification's snmpTrapOID.0.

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

### -Varbind
The notification's varbinds: object names (`ifIndex.2`, `sysLocation`) and their values, typed by the MIB as Set-SnmpValue types a value. `[ordered]@{}` keeps their order. A value that is already an SnmpValue goes as it is, which is the way to send an object no loaded MIB defines.

```yaml
Type: IDictionary
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Uptime
The sender's sysUpTime.0 the notification carries: `42s`, `3d`, `00:10:00`, or a timespan. When not given, how long this session has been up. At most what TimeTicks carries, 2^32 hundredths of a second (about 497 days): a longer one is refused (UptimeOutOfRange) rather than sent wrapped.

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

### -Inform
Send an inform, which the manager acknowledges, in place of a trap, which it does not. It is sent again as -Retries says until it is acknowledged.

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
The community string, for a manager given as an address here; `public` when not given.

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
How long an inform waits for each acknowledgement: seconds (`5`), with a unit (`500ms`, `2s`), or a timespan. A trap waits for nothing.

```yaml
Type: TimeSpan
Parameter Sets: (All)
Aliases: TimeoutSeconds

Required: False
Position: Named
Default value: 00:00:05
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -Retries
How many times an inform is sent again after the first goes unacknowledged; 2 when not given.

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
The protocol version, for a manager given as an address here; v2c when not given. V1 sends an SNMPv1 trap and has no inform; V3 needs -User.

```yaml
Type: SnmpVersion
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: None
Accept pipeline input: True (ByPropertyName)
Accept wildcard characters: False
```

### -User
For SNMPv3: a user the context declares, by name. Naming one implies -Version V3.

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

### -WhatIf
Shows what would be sent, and where, without sending it.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: wi

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### -Confirm
Asks before sending.

```yaml
Type: SwitchParameter
Parameter Sets: (All)
Aliases: cf

Required: False
Position: Named
Default value: False
Accept pipeline input: False
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.Object
A manager, by -Target, from the pipeline.

## OUTPUTS

### None
It writes nothing when it succeeds.

## NOTES

A manager that reacts to notifications, or a service that sends them on an event, is the C# side: the SDK's how-to "Traps and informs" shows both.

## RELATED LINKS

[Receive-SnmpTrap](Receive-SnmpTrap.md)

[Set-SnmpValue](Set-SnmpValue.md)

[Resolve-SnmpName](Resolve-SnmpName.md)

[about_Fathom](about_Fathom.md)
