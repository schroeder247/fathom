---
external help file: Fathom.PowerShell.dll-Help.xml
Module Name: Fathom
online version:
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpTable

## SYNOPSIS

Read a conceptual table as rows, each row its index and its columns.

## SYNTAX

```
Get-SnmpTable [-Target] <Object> [-Table] <String> [-ThrottleLimit <Int32>] [-Community <String>]
 [-Timeout <TimeSpan>] [-Version <SnmpVersion>] [-User <String>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpTable walks the table -Table names and shapes what came back by the MIB's definition of it, emitting one object per row: its Target, its Index (the OID suffix that identifies the row, as text: `1` for the first interface), a property per column the device answered, and its Table. Each cell is the value an operator compares against: an enumerated INTEGER by its label (`up`, not `1`), any other INTEGER as a number unless its textual convention has a DISPLAY-HINT, counters and gauges as numbers so Sort-Object and Measure-Object work on them, TimeTicks as a TimeSpan, and everything else — an INTEGER with a DISPLAY-HINT such as ifIndex included — as text, the way the MIB's DISPLAY-HINT renders it (a MAC as `00:1A:2B:…`). A cell the agent says is absent is `$null`. Where-Object, Sort-Object, Format-Table, Export-Csv and ConvertTo-Json work on the rows directly.

The default view is the target, the index and the first two columns that are not in the table's INDEX clause; name the columns you want with Format-Table or Select-Object, or see them all with `Select-Object -Property *`. Each row is typed `Fathom.SnmpTableRow#<table>`, so Get-Member lists its columns.

Several targets piped in are read side by side, at most -ThrottleLimit at once; each row says which target it came from. Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
Get-SnmpTable -Target core-1 -Table ifTable
```

```Output
Target Index ifDescr ifType
------ ----- ------- ------
core-1 1     Gi1/0/1 ethernetCsmacd
core-1 2     Gi1/0/2 ethernetCsmacd
```

core-1's interface table in the default view: the target, the index, and the first two columns that are not the index.

### EXAMPLE 2

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Format-Table -Property Index, ifDescr, ifSpeed, ifOperStatus, ifInOctets, ifLastChange
```

```Output
Index ifDescr    ifSpeed ifOperStatus ifInOctets ifLastChange
----- -------    ------- ------------ ---------- ------------
1     Gi1/0/1 1000000000 up              5242880 00:00:00
2     Gi1/0/2 1000000000 down                  0 00:00:00
```

The columns you name, each as the value it means: the status by its label, the speed and the counter as numbers, ifLastChange as a TimeSpan.

### EXAMPLE 3

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Where-Object -Property ifOperStatus -EQ -Value up | Select-Object -ExpandProperty ifDescr
```

```Output
Gi1/0/1
```

The interfaces that are up, compared by the label rather than the number.

### EXAMPLE 4

```powershell
$rows = (Get-FathomContext).Environments | Get-SnmpTable -Table ifTable | Sort-Object -Property Target, { [int]$_.Index }
$rows | Format-Table -Property Target, Index, ifDescr, ifOperStatus, ifInOctets
($rows | Measure-Object -Property ifInOctets -Sum).Sum / 1MB
```

```Output
Target Index ifDescr  ifOperStatus ifInOctets
------ ----- -------  ------------ ----------
core-1 1     Gi1/0/1  up              5242880
core-1 2     Gi1/0/2  down                  0
core-2 1     Gi1/0/24 up              7340032
core-2 2     Gi1/0/23 up              1048576

13
```

Every target of the context's tree piped in, the rows sorted by target and by Index cast to `[int]`, and ifInOctets summed across both switches, 13 MB, because a counter cell is a number.

### EXAMPLE 5

```powershell
Get-SnmpTable -Target core-1 -Table ipNetToPhysicalTable | Format-List -Property Index, ipNetToPhysicalPhysAddress, ipNetToPhysicalType, ipNetToPhysicalState, ipNetToPhysicalLastUpdated
```

```Output
Index                      : 1.1.4.10.40.0.9
ipNetToPhysicalPhysAddress : 00:1A:2B:00:00:09
ipNetToPhysicalType        : dynamic
ipNetToPhysicalState       : reachable
ipNetToPhysicalLastUpdated : 00:00:00
```

core-1's one ARP entry, indexed by interface 1, address type 1 (ipv4), the address length and the four octets of 10.40.0.9; the MAC renders by its DISPLAY-HINT and the type and state by their labels.

### EXAMPLE 6

```powershell
Get-SnmpTable -Target core-1 -Table ifTable | Select-Object -Property Target, Index, ifDescr, ifOperStatus | ConvertTo-Csv
```

```Output
"Target","Index","ifDescr","ifOperStatus"
"core-1","1","Gi1/0/1","up"
"core-1","2","Gi1/0/2","down"
```

The rows leave the shell as rows; Export-Csv writes the same lines to a file.

## PARAMETERS

### -Target
The device: a target's name in the context (`core-1`), an address (`host`, `host:port`, `[::1]:161`), an SnmpTarget, a target node of the context's tree (`(Get-FathomContext).Environments` pipes in every one), a neighbour from Get-SnmpNeighbor (the target it names when the context has it, else its management address), or a piped row (Import-Csv, ConvertFrom-Json, `[pscustomobject]`) with a `Target`, `Address`, `ComputerName`, `HostName`, `IPAddress`, `Host` or `Name` column — a row with both a Name and an address column reads as that name. Names tab-complete, with the address and version as the tooltip.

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

### -Table
The table: its descriptor (`ifTable`, `IF-MIB::ifTable`) or its OID (`1.3.6.1.2.1.2.2`). Tab-completes from the context's MIB. A name the MIB defines as something other than a table — a scalar such as `sysName`, a row or a column — is refused with an error saying what it is, before anything is sent.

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

### -Community
The community string, for an address given inline (`public` when not given); beside a name in the context it overrides the configuration's community for this call.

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
How long one exchange may take: seconds (`5`), a number with a unit (`500ms`, `2s`, `1m`), or a timespan (`00:00:02`); 5 seconds when not given. Beside a name in the context it overrides the configuration's timeout for this call. `-TimeoutSeconds` is its alias, so older scripts still bind.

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
The protocol version for this call: `V1`, `V2c` or `V3`. v2c when not given for an address; beside a name it overrides the configuration. A `Version` column in piped rows binds to it.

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
For SNMPv3: the name of a user the context declares (`Set-FathomContext -Security`). Naming one implies `-Version V3`; passphrases never travel as parameters. An unknown name is an error that lists the users the context knows.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String
A target's name or address.

### Fathom.Snmp.SnmpTarget
A target.

### Fathom.ISnmpTargetNode
A target node of the context's tree.

### Fathom.SnmpNeighbor
A neighbour heard over LLDP, from Get-SnmpNeighbor.

### System.Management.Automation.PSObject
A row from Import-Csv, ConvertFrom-Json or `[pscustomobject]`; its Community, Timeout, Version and User columns bind to those parameters.

## OUTPUTS

### System.Management.Automation.PSObject
One per row of the table, typed `Fathom.SnmpTableRow` (and `Fathom.SnmpTableRow#ifTable`), with Target, Index, Table and a property per column.

## RELATED LINKS

[Invoke-SnmpWalk](Invoke-SnmpWalk.md)

[Get-SnmpMibNode](Get-SnmpMibNode.md)

[about_Fathom](about_Fathom.md)
