---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpNeighbor.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpNeighbor

## SYNOPSIS

Who is on each port of a device (LLDP, or CDP), and how they are reached.

## SYNTAX

```
Get-SnmpNeighbor [-Target] <Object> [-Community <string>] [-Timeout <timespan>] [-Retries <int>] [-Version <SnmpVersion>]
 [-User <string>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpNeighbor reads a device's LLDP-MIB tables — `lldpRemTable`, `lldpLocPortTable` and `lldpRemManAddrTable` — and emits one SnmpNeighbor per box the device hears at the other end of a cable: Local (the device's own port, as `device:port`), ChassisId and ChassisIdSubtype, PortId, PortDescription, SystemName, SystemDescription, ManagementAddresses (the addresses the neighbour says it is managed at), and Source (`lldp` or `cdp`). A device that hears no one by LLDP is asked for its CDP neighbours, for a Cisco network that runs CDP alone; one without either emits nothing.

An SnmpNeighbor piped back into -Target is the device at the other end: the target of that name when the config has one, otherwise a target built from its first management address on port 161 with this call's -Community and -Timeout. A neighbour that is not in the config and reports no management address is an error. So `Get-SnmpNeighbor -Target core-1 | Get-SnmpNeighbor` walks one cable further, and any device cmdlet takes a neighbour as its target.

Beside a name in the config, the read takes the config's words for that target, and -Community, -Timeout, -Retries, -Version and -User override them for this call, as in every read. A device that does not answer writes a non-terminating error, so a piped list of devices carries on past it. Devices piped in are read one after another, not side by side.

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
Source              : lldp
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

A neighbour piped onward is the device it names in the config: one cable out is core-2, two cables out is core-1 again.

### EXAMPLE 5
```powershell
Get-SnmpNeighbor -Target 127.0.0.1:1162 | Format-List -Property Local, SystemName, PortId
```

```Output
Local      : 127.0.0.1:1162:Gi1/0/24
SystemName : core-1
PortId     : Gi1/0/1
```

Read through an address, the local port is named by that address, since only a target of the config has a name to give it.

### EXAMPLE 6
```powershell
Get-SnmpNeighbor -Target 127.0.0.1:1 -Timeout 1s
```

```Output
Get-SnmpNeighbor: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A device that does not answer is a non-terminating error naming the address and the timeout.

### EXAMPLE 7
```powershell
New-FathomConfig | Set-FathomConfig
Get-SnmpNeighbor -Target 127.0.0.1:1162 | Get-SnmpNeighbor
Get-SnmpNeighbor -Target 127.0.0.1:1161 | Get-SnmpNeighbor -Timeout 1s
```

```Output
Get-SnmpNeighbor: neighbour 'core-1' is not a device in the config and reports no management address
Get-SnmpNeighbor: '127.0.0.1:161' did not answer within 3s (3 attempts of 1s)
```

In an empty config a neighbour is only its management address: core-2 is told none for core-1, and core-1's word for core-2 is 127.0.0.1 on port 161, where the lab does not listen.

## PARAMETERS

### -Retries
How many times a request is sent again after the first goes unanswered; 2 when not given, so a target that stays silent costs three timeouts. `-Retries 0` asks once. Beside a name in the config it overrides the config's retries for this call. A `Retries` column in piped rows binds to it.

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
The device: a target's name in the config, or its path when more than one has the name (`lab/core-1`), several by a scope's path or a wildcard (`lab/dc-a`, `core-*`, `*` for all), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a node of the config's tree, an SnmpNeighbor, or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete.

```yaml
Type: Object
Parameter Sets: (All)
Aliases: ComputerName, Address, Name

Required: True
Position: 0
Default value: None
Accept pipeline input: True (ByPropertyName, ByValue)
Accept wildcard characters: True
```

### -Community
The community string, for an address given inline (`public` when not given); beside a name in the config it overrides the config's community for this call.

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
How long one exchange may take: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the config it overrides the config's timeout for this call. `-TimeoutSeconds` is its alias, so older scripts still bind.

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
The protocol version for this call: `V1`, `V2c` or `V3`. v2c when not given for an address; beside a name it overrides the config. A `Version` column in piped rows binds to it.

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
For SNMPv3: the name of a user the config declares (`Add-SnmpUser`). Naming one implies `-Version V3`; passphrases never travel as parameters. An unknown name is an error that lists the users the config knows.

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

### -Config
The config to work in: one New-FathomConfig made, or any other FathomHost. The session's config when not given. An item that carries a Config property binds it by name.

```yaml
Type: FathomHost
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: The session's config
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
A node of the config's tree.

### Fathom.SnmpNeighbor
A neighbour another device heard: the device at the other end of the cable.

## OUTPUTS

### Fathom.SnmpNeighbor
Local, ChassisId, ChassisIdSubtype, PortId, PortDescription, SystemName, SystemDescription, ManagementAddresses.

## NOTES

The SDK's side is `node.NeighborsAsync()`, an extension on any ISnmpQueryable. Get-SnmpLink joins every device's neighbours to the devices of a scope; Find-SnmpDevice makes the neighbours of an `lldp://` seed targets of the config.

## RELATED LINKS

[Get-SnmpLink](Get-SnmpLink.md)

[Find-SnmpDevice](Find-SnmpDevice.md)

[Get-SnmpArpEntry](Get-SnmpArpEntry.md)

[about_Fathom](about_Fathom.md)
