---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Invoke-SnmpWalk.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Invoke-SnmpWalk

## SYNOPSIS

Walk a subtree of a device: a sample for each object, or a table as its rows.

## SYNTAX

```
Invoke-SnmpWalk [-Target] <Object> [-Subtree] <String> [-AsList] [-ThrottleLimit <Int32>]
 [-Community <String>] [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Invoke-SnmpWalk asks a device for every object beneath -Subtree, in OID order, and emits one SnmpVariableSample per object as it arrives. On a v2c or v3 target the walk is GETBULK — up to twenty-five successors per round trip, fewer if the agent answers tooBig — and on a v1 target it is one GETNEXT per object; it ends at the first object outside the subtree, or at endOfMibView. A subtree that is a table (`ifTable`, or its row `ifEntry`) comes back as the table: the rows Get-SnmpTable gives, once the walk is done. -AsList gives its objects one by one instead, as every other subtree does. A subtree with nothing beneath its root — an instance such as `sysName.0` — is read with one GET and answers that instance, as `snmpwalk` does. -Subtree is a MIB name (`system`, `ifTable`, `interfaces`) or a dotted OID.

Each sample has the same shape Get-SnmpValue emits, so the shell's own verbs compose on names and values: `Where-Object { $_.Object.Name -like 'ifInOctets.*' }`, `Group-Object { $_.Definition.Name }`, `Where-Object Value -gt 1000`, `Sort-Object Value`. The walk is a stream: `Select-Object -First` stops it at the device, and a long walk of one target reports progress.

Several targets piped in are walked side by side, at most -ThrottleLimit at once, and each sample says which target it came from. Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
Invoke-SnmpWalk -Target core-1 -Subtree system
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysDescr.0                   Fathom lab switch
core-1             sysObjectID.0                linux
core-1             sysUpTimeInstance            3.04:05:06.00
core-1             sysContact.0                 noc@example.net
core-1             sysName.0                    core-1
core-1             sysLocation.0                dc-a, rack 4
core-1             sysServices.0                0
core-1             sysORLastChange.0            00:00:00.00
core-1             sysORID.1                    ifMIB
core-1             sysORID.2                    lldpMIB
core-1             sysORID.3                    ipMIB
core-1             sysORDescr.1                 IF-MIB
core-1             sysORDescr.2                 LLDP-MIB
core-1             sysORDescr.3                 IP-MIB
core-1             sysORUpTime.1                00:00:00.00
core-1             sysORUpTime.2                00:00:00.00
core-1             sysORUpTime.3                00:00:00.00
```

The system group of core-1 in OID order, sysORTable's columns included because the table sits beneath `system`.

### EXAMPLE 2

```powershell
Invoke-SnmpWalk -Target core-1 -Subtree ifTable -AsList | Where-Object { $_.Object.Name -like 'ifInOctets.*' } | ForEach-Object { '{0} = {1:N0} octets' -f $_.Object.Name, $_.Value }
```

```Output
ifInOctets.1 = 5,242,880 octets
ifInOctets.2 = 0 octets
```

One column of the table, its objects listed one by one and filtered by name on the way past; each Value is a number, so it formats as one.

### EXAMPLE 3

```powershell
$columns = Invoke-SnmpWalk -Target core-1 -Subtree ifTable -AsList | Group-Object -Property { $_.Definition.Name } -NoElement
$columns | Select-Object -First 3
$columns.Count
```

```Output
Count Name
----- ----
    2 ifAdminStatus
    2 ifDescr
    2 ifIndex
20
```

What the device implements of ifTable, grouped by the MIB definition every sample carries: twenty columns, each with a cell for both interfaces.

### EXAMPLE 4

```powershell
Invoke-SnmpWalk -Target core-1 -Subtree interfaces | Select-Object -First 3
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             ifIndex.1                    1
core-1             ifIndex.2                    2
core-1             ifDescr.1                    Gi1/0/1
```

The first three objects beneath `interfaces`; `Select-Object -First` ends the walk at the device rather than discarding the rest.

### EXAMPLE 5

```powershell
(Get-FathomConfig).Environments | Invoke-SnmpWalk -Subtree ifDescr | Sort-Object -Property Target -Stable
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             ifDescr.1                    Gi1/0/1
core-1             ifDescr.2                    Gi1/0/2
core-2             ifDescr.1                    Gi1/0/24
core-2             ifDescr.2                    Gi1/0/23
```

Both targets of the config's tree walked side by side, sorted by the Target each sample carries.

### EXAMPLE 6

```powershell
Invoke-SnmpWalk -Target core-2 -Subtree 1.0.8802.1.1.2.1.4.1.1.9 | ForEach-Object { '{0} hears {1}' -f $_.Target, [string]$_.Value }
```

```Output
core-2 hears core-1
```

A dotted OID (lldpRemSysName) walks like a name, and the LLDP neighbour core-2 hears on its uplink is core-1.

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
The device: a target's name in the config (`core-1`), or its path when more than one has the name (`lab/core-1`), several by a scope's path or a wildcard (`lab/dc-a`, `core-*`, `*` for all), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a target node of the config's tree (`(Get-FathomConfig).Environments` pipes in every one), or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete, with the address and version as the tooltip.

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

### -Subtree
The subtree to walk: a MIB name or a dotted OID. Tab-completes from the config's MIB.

```yaml
Type: String
Parameter Sets: (All)
Aliases: Oid

Required: True
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -AsList
For a table, each object on its own, a sample with its OID and type, rather than the table's rows.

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

### -ThrottleLimit
How many targets to read at once when several are piped in: 1 to 1024, 32 when not given. One target is streamed straight to the pipeline; two or more are read side by side, and each answer says which target it came from.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 32
Accept pipeline input: False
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
A target node of the config's tree.

### System.Management.Automation.PSObject
A row from Import-Csv, ConvertFrom-Json or `[pscustomobject]`; its Community, Timeout, Version and User columns bind to those parameters.

## OUTPUTS

### Fathom.SnmpVariableSample
One per object beneath the subtree; for a table, its rows unless -AsList is given.

## RELATED LINKS

[Get-SnmpTable](Get-SnmpTable.md)

[Get-SnmpValue](Get-SnmpValue.md)

[about_Fathom](about_Fathom.md)
