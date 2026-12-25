---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpTable.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpTable

## SYNOPSIS

Read a conceptual table as rows: its compiled records when the config knows the table as a type, else the SDK's generic rows.

## SYNTAX

```
Get-SnmpTable [-Target] <Object> [-Table] <String> [-Column <String[]>] [-AsDictionary] [-ThrottleLimit <Int32>]
 [-Community <String>] [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>] [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpTable walks the table -Table names and shapes what came back. A table the config knows as a type — every table of the modules the SDK ships typed (SNMPv2-MIB, IF-MIB, IP-MIB, LLDP-MIB, BRIDGE-MIB, ENTITY-MIB, HOST-RESOURCES-MIB) and of every module Import-SnmpMib compiled — comes back as its compiled records, the same objects the SDK's `GetTableAsync` returns in C#: `ifTable` is `Fathom.Mibs.IfMib+IfEntry`, one property per column, each typed as its MIB declares it — an enumerated INTEGER is an enum (`Up`, and `-eq up` still matches), a counter a `Counter32`, TimeTicks a TimeSpan, a MAC a PhysicalAddress, an OID an Oid — and the INDEX columns are properties too (`IfIndex`), decoded from the row's arcs. A column the device did not answer is `$null`, never `0`; one it answered with another type than the MIB declares is `$null` too, and the row's `Unreadable` property holds what it sent. Octets the MIB does not call text are a byte array. A table with no compiled type comes back as the SDK's generic `Fathom.SnmpRow`, with a property per column the device answered and Index as text.

Either way every row carries the Target it came from, so rows from many targets still say whose they are, and Where-Object, Sort-Object, Format-Table, Export-Csv and ConvertTo-Json work on them directly. Property names are case-insensitive in PowerShell, so `ifOperStatus` and `IfOperStatus` name the same column. The default view is the target, the INDEX columns and the first columns after them, four in all; name the columns you want with Format-Table or Select-Object, or see them all with `Select-Object -Property *`.

-Column reads only the columns it names, each a walk of its own, so the rest of a wide table is never asked for; those columns, after the target and the row's index, are what the row shows. The row's other properties are empty.

-AsDictionary emits the table as one object per target instead of streaming its rows: for a compiled table the dictionary of rows keyed by their typed INDEX, in index order — `$t[3]` is the row of interface 3, as `GetAsync` answers in C# and as Get-SnmpModule's table properties hold.

Several targets piped in are read side by side, at most -ThrottleLimit at once. Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
Get-SnmpTable -Target core-1 -Table ifTable
```

```Output
Target IfIndex IfDescr         IfType
------ ------- -------         ------
core-1       1 Gi1/0/1 EthernetCsmacd
core-1       2 Gi1/0/2 EthernetCsmacd
```

core-1's interface table in the default view: the target, the INDEX column and the first two columns after it.

### EXAMPLE 2

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Format-Table -Property IfIndex, IfDescr, IfSpeed, IfOperStatus, IfInOctets, IfLastChange
```

```Output
IfIndex IfDescr    IfSpeed IfOperStatus IfInOctets IfLastChange
------- -------    ------- ------------ ---------- ------------
      1 Gi1/0/1 1000000000           Up 5242880    00:00:00
      2 Gi1/0/2 1000000000         Down 0          00:00:00
```

The columns you name, each as the type it is: the status an enum, the speed a number, the counter a Counter32, ifLastChange a TimeSpan.

### EXAMPLE 3

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Where-Object -Property ifOperStatus -EQ -Value up | Select-Object -ExpandProperty IfDescr
```

```Output
Gi1/0/1
```

The interfaces that are up, compared by the label: PowerShell converts `up` to the enum.

### EXAMPLE 4

```powershell
$table = Get-SnmpTable -Target core-1 -Table ifTable -AsDictionary
$table[2].IfDescr
$table.Keys
```

```Output
Gi1/0/2
1
2
```

The table as the one keyed collection: the row of interface 2 by its INDEX, and the keys in index order.

### EXAMPLE 5

```powershell
$rows = (Get-FathomConfig).Environments | Get-SnmpTable -Table ifTable | Sort-Object -Property Target, IfIndex
$rows | Format-Table -Property Target, IfIndex, IfDescr, IfOperStatus, IfInOctets
($rows | ForEach-Object { $_.IfInOctets.Value } | Measure-Object -Sum).Sum / 1MB
```

```Output
Target IfIndex IfDescr  IfOperStatus IfInOctets
------ ------- -------  ------------ ----------
core-1       1 Gi1/0/1            Up 5242880
core-1       2 Gi1/0/2          Down 0
core-2       1 Gi1/0/24           Up 7340032
core-2       2 Gi1/0/23           Up 1048576

13
```

Every target of the config's tree piped in, the rows sorted by target and by the typed INDEX, and ifInOctets summed across both switches through the counter's Value.

### EXAMPLE 6

```powershell
Get-SnmpTable -Target core-1 -Table ipNetToPhysicalTable | Format-List -Property IpNetToPhysicalIfIndex, IpNetToPhysicalNetAddress, IpNetToPhysicalPhysAddress, IpNetToPhysicalType, IpNetToPhysicalState
```

```Output
IpNetToPhysicalIfIndex     : 1
IpNetToPhysicalNetAddress  : 10.40.0.9
IpNetToPhysicalPhysAddress : 001A2B000009
IpNetToPhysicalType        : Dynamic
IpNetToPhysicalState       : Reachable
```

core-1's one ARP entry: the interface and the address are the row's INDEX, decoded into typed properties; the type and state are enums.

### EXAMPLE 7

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Select-Object -Property Target, IfIndex, IfDescr, IfOperStatus | ConvertTo-Csv
```

```Output
"Target","IfIndex","IfDescr","IfOperStatus"
"core-1","1","Gi1/0/1","Up"
"core-1","2","Gi1/0/2","Down"
```

The rows leave the shell as rows; Export-Csv writes the same lines to a file.

### EXAMPLE 8
```powershell
Get-SnmpTable -Target core-1 -Table ifTable -Column ifDescr, ifOperStatus
```

```Output
Target Index ifDescr ifOperStatus
------ ----- ------- ------------
core-1 1     Gi1/0/1           Up
core-1 2     Gi1/0/2         Down
```

Two columns of the table, and only those two are read.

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
The device: a target's name in the config (`core-1`), or its path when more than one has the name (`lab/core-1`), several by a scope's path or a wildcard (`lab/dc-a`, `core-*`, `*` for all), an address (`host`, `host:port`, `[::1]:161`, an `[ipaddress]`), an SnmpTarget, a target node of the config's tree (`(Get-FathomConfig).Environments` pipes in every one), a neighbour from Get-SnmpNeighbor (the target it names when the config has it, else its management address), or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete, with the address and version as the tooltip.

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

### -Table
The table: its descriptor (`ifTable`, `IF-MIB::ifTable`) or its OID (`1.3.6.1.2.1.2.2`). Tab-completes from the config's MIB. A name the MIB defines as something other than a table — a scalar such as `sysName`, a row or a column — is refused with an error saying what it is, before anything is sent.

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

### -Column
Only these columns: by name (`ifOperStatus`), or by their number in the row (`8`). Only they are read, and they are what the row shows. A column the table does not have is refused, naming the ones it has.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases: Columns, Property

Required: False
Position: Named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -AsDictionary
Emit one object per target rather than streaming rows: for a compiled table the `IReadOnlyDictionary` of its rows keyed by their typed INDEX, in index order (`$t[3]`, `$t.Keys`); for a table with no compiled type the SDK's `SnmpTable` (`$t['3']`, by the index as text). The object carries the Target it came from.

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

### Fathom.SnmpNeighbor
A neighbour heard over LLDP, from Get-SnmpNeighbor.

### System.Management.Automation.PSObject
A row from Import-Csv, ConvertFrom-Json or `[pscustomobject]`; its Community, Timeout, Version and User columns bind to those parameters.

## OUTPUTS

### Fathom.Mibs.IfMib+IfEntry (and every compiled row type)
For a table the config knows as a type, one compiled record per row, with a Target property.

### Fathom.SnmpRow
For a table with no compiled type, one generic row per row, with Target, Index and a property per column.

### System.Collections.Generic.IReadOnlyDictionary`2
With -AsDictionary, for a compiled table: the rows keyed by their typed INDEX.

## RELATED LINKS

[Invoke-SnmpWalk](Invoke-SnmpWalk.md)

[Get-SnmpModule](Get-SnmpModule.md)

[Get-SnmpMibNode](Get-SnmpMibNode.md)

[about_Fathom](about_Fathom.md)
