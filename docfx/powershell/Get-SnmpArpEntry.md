---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpArpEntry.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpArpEntry

## SYNOPSIS

A device's neighbour cache (IP-MIB ipNetToPhysicalTable, or the older ipNetToMediaTable): which address is at which MAC, on which interface.

## SYNTAX

```
Get-SnmpArpEntry [-Target] <Object> [-Community <string>] [-Timeout <timespan>] [-Retries <int>] [-Version <SnmpVersion>]
 [-User <string>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpArpEntry reads a device's `ipNetToPhysicalTable`, or, when that holds nothing, the `ipNetToMediaTable` it replaced, which older switches still answer alone. It emits one object per entry: Target (the device), Interface (the ifIndex it was learned on), Address (the IPv4 or IPv6 address, read from the row's index; other address types as hex), PhysicalAddress (the MAC as twelve hex digits), Type (`Dynamic`, `Static`, …) and State (`Reachable`, `Stale`, …; empty from the older table, which has none).

Beside a name in the config, the read takes the config's words for that target, and -Community, -Timeout, -Retries, -Version and -User override them for this call, as in every read. A device that does not answer writes a non-terminating error, so a piped list of devices carries on past it. Devices piped in are read one after another, not side by side.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-SnmpArpEntry -Target core-1
```

```Output
Target             Address                                  PhysicalAddress   Interface State
------             -------                                  ---------------   --------- -----
core-1             10.40.0.9                                001A2B000009              1 Reachable
```

core-1's one cache entry: 10.40.0.9, learned on interface 1.

### EXAMPLE 2
```powershell
foreach ($name in 'core-1', 'core-2') {
    Get-SnmpArpEntry -Target $name | Select-Object -Property @{ Name = 'Target'; Expression = { $name } }, Address, PhysicalAddress, Interface
}
```

```Output
Target Address   PhysicalAddress Interface
------ -------   --------------- ---------
core-1 10.40.0.9 001A2B000009            1
core-2 10.40.0.9 001A2B000009            1
```

Both switches' caches, with the device each entry came from added as a column.

### EXAMPLE 3
```powershell
$entry = Get-SnmpArpEntry -Target 127.0.0.1:1162
([ipaddress]$entry.Address).AddressFamily
[System.Net.NetworkInformation.PhysicalAddress]::Parse($entry.PhysicalAddress)
```

```Output
InterNetwork
001A2B000009
```

The fields are text; cast Address to `[ipaddress]` and parse PhysicalAddress to work with them as the .NET types.

### EXAMPLE 4
```powershell
Get-SnmpArpEntry -Target 127.0.0.1:1 -Timeout 1s
```

```Output
Get-SnmpArpEntry: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A device that does not answer is a non-terminating error naming the address and the timeout.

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

## OUTPUTS

### System.Management.Automation.PSObject
One per entry, with the type name Fathom.SnmpArpEntry: Interface, Address, PhysicalAddress, Type, State.

## NOTES

The SDK's side is `node.GetAsync(IpMib.IpNetToPhysicalTable)`, which returns the typed rows this cmdlet renders.

## RELATED LINKS

[Get-SnmpNeighbor](Get-SnmpNeighbor.md)

[Get-SnmpTable](Get-SnmpTable.md)

[about_Fathom](about_Fathom.md)
