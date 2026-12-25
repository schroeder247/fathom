---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpPort.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpPort

## SYNOPSIS

A device's ports: up or down and since when, how fast, what has gone wrong on them, and how busy they are.

## SYNTAX

```
Get-SnmpPort [-Target] <Object> [-Down] [-Errors] [-Busy <int>] [-Over <timespan>] [-Community <string>]
 [-Timeout <timespan>] [-Retries <int>] [-Version <SnmpVersion>] [-User <string>] [-Config <FathomHost>]
 [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpPort joins IF-MIB's `ifTable` and `ifXTable` and emits one SnmpInterface per port, in `ifIndex` order: Name (`ifName`, or `ifDescr` where the device gives none), Alias (the port's description), AdminStatus and OperStatus, Speed in bits a second, Since (how long it has been as it is), and Errors and Discards, in and out together, since the counters began. What the device does not say is empty. The table shows a port somebody switched off as `Disabled`.

-Over watches the counters for that long and adds InRate and OutRate in bits a second, ErrorRate (errors and discards a second), and Utilization, how busy the busier direction was as a percentage of the speed. Many switches refresh their counters only every few seconds, so 5 seconds or more gives a steadier number than 1. A device that restarts while it is watched has no rates.

-Down, -Errors and -Busy each leave out the ports they do not describe; given together, a port must match them all. A port that is switched off is not down.

Beside a name in the config, the read takes the config's words for that target, and -Community, -Timeout, -Retries, -Version and -User override them for this call, as in every read. A device that does not answer writes a non-terminating error, so a piped list of devices carries on past it. Devices piped in are read one after another, so -Over waits once for each.

Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1
```powershell
Get-SnmpPort -Target core-1
```

```Output
Target          Name           Status     Since      Speed  Errors Discards         In        Out  Busy Alias
------          ----           ------     -----      -----  ------ --------         --        ---  ---- -----
core-1          Gi1/0/1        Up         3d 4h     1 Gbps       0        0
core-1          Gi1/0/2        Down       3d 4h     1 Gbps       0        0
```

Every port of core-1. In, Out and Busy are empty because nothing was watched.

### EXAMPLE 2
```powershell
'core-1', 'core-2' | Get-SnmpPort -Down
```

```Output
Target          Name           Status     Since      Speed  Errors Discards         In        Out  Busy Alias
------          ----           ------     -----      -----  ------ --------         --        ---  ---- -----
core-1          Gi1/0/2        Down       3d 4h     1 Gbps       0        0
```

The ports that are enabled and have no link, over both switches.

### EXAMPLE 3
```powershell
Get-SnmpPort -Target core-1 -Over 1s | Format-Table -Property Name, Speed, InRate, OutRate, Utilization, ErrorRate
```

```Output
Name         Speed InRate OutRate Utilization ErrorRate
----         ----- ------ ------- ----------- ---------
Gi1/0/1 1000000000   0.00    0.00        0.00      0.00
Gi1/0/2 1000000000   0.00    0.00        0.00      0.00
```

Two readings one second apart, as numbers a script compares. The lab is idle, so its rates are zero.

### EXAMPLE 4
```powershell
Get-SnmpPort -Target core-1 -Busy 80
Get-SnmpPort -Target core-1 -Errors -Over 1s
```

The ports at 80 percent of their speed or more, watched for five seconds, and the ports losing packets right now. The lab has neither.

### EXAMPLE 5
```powershell
Get-SnmpPort -Target core-1 -Down | Get-SnmpValue -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
```

A port piped onward is the device it is on.

### EXAMPLE 6
```powershell
Get-SnmpPort -Target 127.0.0.1:1 -Timeout 1s
```

```Output
Get-SnmpPort: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A device that does not answer is a non-terminating error naming the address and the timeout.

## PARAMETERS

### -Busy
Only the ports at this percentage of their speed or more, in either direction. Watches for five seconds unless -Over says how long.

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

### -Down
Only the ports that are down and should not be: enabled, with no link.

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

### -Errors
Only the ports losing packets, to errors or discards: while they were watched with -Over, or ever without it.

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

### -Over
Watch the counters this long and work out the rates: seconds (`5`), a number with a unit (`500ms`, `10s`, `1m`), or a timespan (`00:00:10`). No rates when not given, unless -Busy asks for them.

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

### Fathom.SnmpInterface
Target, Index, Name, Alias, AdminStatus, OperStatus, IsDown, Speed, Since, Errors, Discards, InRate, OutRate, ErrorRate, Utilization, HasErrors.

## NOTES

The SDK's side is `node.InterfacesAsync(over)`, an extension on any ISnmpQueryable. At the CLI it is `fathom ports`.

## RELATED LINKS

[Get-SnmpNeighbor](Get-SnmpNeighbor.md)

[Get-SnmpTable](Get-SnmpTable.md)

[Watch-SnmpValue](Watch-SnmpValue.md)

[about_Fathom](about_Fathom.md)
