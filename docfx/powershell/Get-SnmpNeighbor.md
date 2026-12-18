---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpNeighbor.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpNeighbor

## SYNOPSIS

Who is on each port of a device (LLDP), and how they are reached.

## SYNTAX

```
Get-SnmpNeighbor [-Target] <Object> [-Community <string>] [-Timeout <timespan>] [-Retries <int>] [-Version <SnmpVersion>]
 [-User <string>] [-Context <FathomContext>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpNeighbor reads a device's LLDP-MIB tables — `lldpRemTable`, `lldpLocPortTable` and `lldpRemManAddrTable` — and emits one SnmpNeighbor per box the device hears at the other end of a cable: Local (the device's own port, as `device:port`), ChassisId and ChassisIdSubtype, PortId, PortDescription, SystemName, SystemDescription, and ManagementAddresses (the addresses the neighbour says it is managed at). A device without LLDP neighbours emits nothing.

An SnmpNeighbor piped back into -Target is the device at the other end: the target of that name when the context has one, otherwise a target built from its first management address on port 161 with this call's -Community and -Timeout. A neighbour that is not in the context and reports no management address is an error. So `Get-SnmpNeighbor -Target core-1 | Get-SnmpNeighbor` walks one cable further, and any device cmdlet takes a neighbour as its target.

Beside a name in the context, the read goes through that target's node with the configuration's words: -Community, -Timeout, -Version and -User take effect for an address (and for a neighbour reached by its management address), not for a name. A device that does not answer writes a non-terminating error, so a piped list of devices carries on past it. Devices piped in are read one after another, not side by side.

The same neighbours are a folder of the Fathom: drive: `Fathom:\lab\dc-a\core-1\neighbors`, where each neighbour that is a device in the tree carries the Path of that device.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-SnmpNeighbor -Target core-1
```

```Output
Local               : core-1:Gi1/0/1
ChassisId           : 00:1A:2B:00:00:02
ChassisIdSubtype    : MacAddress
PortId              : Gi1/0/24
PortDescription     :
SystemName          : core-2
SystemDescription   :
ManagementAddresses : {127.0.0.1}
```

core-1 hears core-2 on its uplink Gi1/0/1, at core-2's port Gi1/0/24, managed at 127.0.0.1.

### EXAMPLE 2
```powershell
'core-1', 'core-2' | Get-SnmpNeighbor | Format-Table -Property Local, SystemName, PortId, ManagementAddresses
```

```Output
Local           SystemName PortId   ManagementAddresses
-----           ---------- ------   -------------------
core-1:Gi1/0/1  core-2     Gi1/0/24 {127.0.0.1}
core-2:Gi1/0/24 core-1     Gi1/0/1  {}
```

Both ends of the lab's one cable; core-2 hears core-1 but is told no management address for it.

### EXAMPLE 3
```powershell
Get-SnmpNeighbor -Target core-1 | ForEach-Object -MemberName ToString
```

```Output
core-1:Gi1/0/1 -> core-2:Gi1/0/24
```

A neighbour as one line of text: the local port, then the neighbour and its port.

### EXAMPLE 4
```powershell
Get-SnmpNeighbor -Target core-1 | Get-SnmpValue -Object sysName
Get-SnmpNeighbor -Target core-1 | Get-SnmpNeighbor | Get-SnmpValue -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-2             sysName.0                    core-2
core-1             sysName.0                    core-1
```

A neighbour piped onward is the device it names in the context: one cable out is core-2, two cables out is core-1 again.

### EXAMPLE 5
```powershell
Get-SnmpNeighbor -Target 127.0.0.1:1162 | Format-List -Property Local, SystemName, PortId
```

```Output
Local      : device:Gi1/0/24
SystemName : core-1
PortId     : Gi1/0/1
```

Read through an address, the local port is named `device`, since only a target of the context has a name to give it.

### EXAMPLE 6
```powershell
Get-ChildItem -Path Fathom:\lab\dc-a\core-1\neighbors -Name
(Get-Item -Path Fathom:\lab\dc-a\core-1\neighbors\core-2).Path
```

```Output
core-2
Fathom:/lab/dc-a/core-2
```

The drive lists the same neighbours by system name, and a neighbour in the tree links to its one path there.

### EXAMPLE 7
```powershell
Get-SnmpNeighbor -Target 127.0.0.1:1 -Timeout 1s
```

```Output
Get-SnmpNeighbor: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A device that does not answer is a non-terminating error naming the address and the timeout.

### EXAMPLE 8
```powershell
Set-FathomContext -Properties @{}
Get-SnmpNeighbor -Target 127.0.0.1:1162 | Get-SnmpNeighbor
Get-SnmpNeighbor -Target 127.0.0.1:1161 | Get-SnmpNeighbor -Timeout 1s
```

```Output
Get-SnmpNeighbor: neighbour 'core-1' is not a device in the context and reports no management address
Get-SnmpNeighbor: '127.0.0.1:161' did not answer within 3s (3 attempts of 1s)
```

In an empty context a neighbour is only its management address: core-2 is told none for core-1, and core-1's word for core-2 is 127.0.0.1 on port 161, where the lab does not listen.

## PARAMETERS

### -Retries
How many times a request is sent again after the first goes unanswered; 2 when not given, so a target that stays silent costs three timeouts. `-Retries 0` asks once. Beside a name in the context it overrides the configuration's retries for this call. A `Retries` column in piped rows binds to it.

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

### -Target
The device: a target's name in the context, an address (`host`, `host:port`, `[::1]:161`), an SnmpTarget, a node of the context's tree, an SnmpNeighbor, or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete.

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

### -Community
The community string for a device given by address, or reached through a neighbour's management address (`public` when not given). Beside a name in the context the configuration's community is used.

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
How long one exchange may take, for a device given by address or reached through a neighbour's management address: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the context the configuration's timeout is used.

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

### -Version
The protocol version for a device given by address: `V1`, `V2c` or `V3`; v2c when not given. A `Version` column in piped rows binds to it.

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
For SNMPv3, for a device given by address: the name of a user the context declares (`Set-FathomContext -Security`). Naming one implies `-Version V3`; passphrases never travel as parameters. An unknown name is an error that lists the users the context knows.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
A target's name or address.

### Fathom.Snmp.SnmpTarget
A target.

### Fathom.IFathomTargetNode
A node of the context's tree.

### Fathom.SnmpNeighbor
A neighbour another device heard: the device at the other end of the cable.

## OUTPUTS

### Fathom.SnmpNeighbor
Local, ChassisId, ChassisIdSubtype, PortId, PortDescription, SystemName, SystemDescription, ManagementAddresses.

## NOTES

The SDK's side is `node.NeighborsAsync()`, an extension on any ISnmpQueryable. Get-SnmpLink joins every device's neighbours to the devices of a scope; Find-SnmpDevice makes the neighbours of an `lldp://` seed targets of the context.

## RELATED LINKS

[Get-SnmpLink](Get-SnmpLink.md)

[Find-SnmpDevice](Find-SnmpDevice.md)

[Get-SnmpArpEntry](Get-SnmpArpEntry.md)

[about_Fathom](about_Fathom.md)
