---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpRoutingNeighbor.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpRoutingNeighbor

## SYNOPSIS

Who a router talks routing to: its OSPF neighbours, BGP peers and IS-IS adjacencies, every state.

## SYNTAX

```
Get-SnmpRoutingNeighbor [-Target] <Object> [-Protocol <SnmpRoutingProtocol>] [-Community <string>] [-Timeout <timespan>]
 [-Retries <int>] [-Version <SnmpVersion>] [-User <string>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpRoutingNeighbor reads what a router's own routing protocols say about the routers they talk to, each from its standard MIB: OSPF neighbours from `ospfNbrTable` (OSPF-MIB), BGP peers from `bgpPeerTable` (BGP4-MIB), IS-IS adjacencies from `isisISAdjTable` and their addresses (ISIS-MIB). It emits one SnmpRoutingNeighbor per neighbour, in every state — a peer that is down is the one worth seeing: Target (the router that reported it), Protocol, RouterId (who the neighbour is: its OSPF router id or BGP identifier, or its IS-IS system id written `0102.5500.0002`), Address (where the protocol reaches it), State (the protocol's own word: `full`, `twoWay`, `established`, `active`, `up`), Up, and RemoteAs for a BGP peer.

Up says whether the neighbour is one: OSPF at `twoWay` or beyond (two routers that are not each other's designated router stop at `twoWay`), BGP `established`, IS-IS `up`. RouterId is the same on every router that hears the neighbour, whichever link it is heard on, so it is what to group or match by; it is empty for a BGP peer that has not opened. Address is empty for an OSPF neighbour on an unnumbered link, or an IS-IS adjacency that reports no address; an IS-IS adjacency's address is its IPv4 one when it has one, and never a link-local IPv6 one.

-Protocol reads one protocol; without it all three are read, and a device that does not run one has none of its neighbours. An agent that refuses a protocol's table outright is read as not running it when no protocol is named, and is an error when that protocol is.

An SnmpRoutingNeighbor piped into -Target is the router it names, at its Address on port 161 with this call's -Community and -Timeout — on an unnumbered OSPF link at its router id, which is by custom a loopback address. Beside a name in the context the read goes through that target's node with the configuration's words. A device that does not answer writes a non-terminating error, so a piped list of routers carries on past it.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-SnmpRoutingNeighbor -Target core-1
```

```Output
Target             Protocol Neighbor         Address          State        AS
------             -------- --------         -------          -----        --
core-1             OSPF     10.255.0.2       10.40.0.2        full
core-1             BGP      10.255.0.2       10.255.0.2       established  64512
core-1             BGP      192.0.2.1        192.0.2.1        established  64500
core-1             BGP                       198.51.100.1     active       64501
core-1             IS-IS    0102.5500.0002   10.40.0.2        up
```

core-1 talks OSPF and IS-IS to core-2 across the cable, iBGP to core-2's loopback, and BGP to two upstreams, one of which has not come up.

### EXAMPLE 2
```powershell
Get-SnmpRoutingNeighbor -Target core-1 -Protocol Bgp | Where-Object -Property Up -EQ $false
```

```Output
Target             Protocol Neighbor         Address          State        AS
------             -------- --------         -------          -----        --
core-1             BGP                       198.51.100.1     active       64501
```

The BGP sessions that are not up: the second upstream, still `active`, has never opened, so there is no identifier to name it by.

### EXAMPLE 3
```powershell
'core-1', 'core-2' | Get-SnmpRoutingNeighbor -Protocol Ospf | Format-Table -Property Target, RouterId, Address, State
```

```Output
Target RouterId   Address   State
------ --------   -------   -----
core-1 10.255.0.2 10.40.0.2 full
core-2 10.255.0.1 10.40.0.1 full
```

Both ends of the OSPF adjacency, each naming the other by its router id and reaching it at its address on the link.

### EXAMPLE 4
```powershell
Get-SnmpRoutingNeighbor -Target core-2 -Protocol Isis | Format-List
```

```Output
Target   : core-2
Protocol : IS-IS
Neighbor : 0102.5500.0001
Address  : 10.40.0.1
State    : up
Up       : True
AS       :
```

An IS-IS adjacency, named by the neighbour's system id as routers print it.

### EXAMPLE 5
```powershell
Get-SnmpRoutingNeighbor -Target core-1 -Protocol Ospf | ForEach-Object -MemberName ToString
```

```Output
core-1 -> ospf 10.255.0.2 (full)
```

A neighbour as one line of text: the router that reported it, the protocol, who the neighbour is and its state.

### EXAMPLE 6
```powershell
Get-SnmpRoutingNeighbor -Target 127.0.0.1:1162 -Protocol Ospf | Format-Table -Property Target, RouterId, State
```

```Output
Target          RouterId   State
------          --------   -----
127.0.0.1:1162 10.255.0.1 full
```

Read through an address, the router that reported each neighbour is named by that address, so neighbours read from several addresses still say whose they are.

### EXAMPLE 7
```powershell
Get-SnmpRoutingNeighbor -Target 127.0.0.1:1 -Timeout 1s
```

```Output
Get-SnmpRoutingNeighbor: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A device that does not answer is a non-terminating error naming the address and the timeout.

## PARAMETERS

### -Protocol
One protocol: `Ospf`, `Bgp` or `Isis`. Every protocol when not given; a device that does not run one simply has none of its neighbours.

```yaml
Type: SnmpRoutingProtocol
Parameter Sets: (All)
Aliases:
Accepted values: Ospf, Bgp, Isis

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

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
The device: a target's name in the context, an address (`host`, `host:port`, `[::1]:161`), an SnmpTarget, a node of the context's tree, an SnmpNeighbor or SnmpRoutingNeighbor, or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete.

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
The community string for a device given by address, or reached through a neighbour's address (`public` when not given). Beside a name in the context the configuration's community is used.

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
How long one exchange may take, for a device given by address or reached through a neighbour's address: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the context the configuration's timeout is used.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
A target's name or address.

### Fathom.Snmp.SnmpTarget
A target.

### Fathom.IFathomTargetNode
A node of the context's tree.

### Fathom.SnmpRoutingNeighbor
A routing neighbour another router reported: the router at its address.

## OUTPUTS

### Fathom.SnmpRoutingNeighbor
Target, Protocol, RouterId, Address, State, Up, RemoteAs.

## NOTES

The SDK's side is `node.RoutingNeighborsAsync()`, an extension on any ISnmpQueryable. Find-SnmpDevice makes the neighbours of an `ospf://`, `bgp://` or `isis://` seed targets of the context, the way it does an `lldp://` seed's. BGP4-MIB carries IPv4 peers with two-byte AS numbers (a four-byte AS shows as 23456, AS_TRANS); OSPFv3, BGP over IPv6 and EIGRP live in vendor or newer MIBs this cmdlet does not read.

## RELATED LINKS

[Get-SnmpNeighbor](Get-SnmpNeighbor.md)

[Find-SnmpDevice](Find-SnmpDevice.md)

[about_Fathom](about_Fathom.md)
