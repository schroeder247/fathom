---
external help file: Fathom.Snmp.PowerShell.dll-Help.xml
Module Name: Fathom.Snmp
online version: https://schroeder247.github.io/fathom/powershell/Get-SnmpValue.html
schema: 2.0.0
---
<!-- examples: run against samples/Lab by DocumentationExampleTests -->

# Get-SnmpValue

## SYNOPSIS

Read one or more objects from a device in one GET, by MIB name or by OID — or their successors, in one GETNEXT or one GETBULK.

## SYNTAX

```
Get-SnmpValue [-Target] <Object> [-Object] <String[]> [-Next] [-NonRepeaters <Int32>] [-MaxRepetitions <Int32>] [-AsList]
 [-ThrottleLimit <Int32>] [-Community <String>] [-Timeout <TimeSpan>] [-Retries <Int32>] [-Version <SnmpVersion>] [-User <String>]
 [-Config <FathomHost>] [<CommonParameters>]
```

## DESCRIPTION

Get-SnmpValue reads every object -Object names and emits one SnmpVariableSample per instance it read. A name means every instance it names: a scalar's name its one instance (`sysName` reads `sysName.0`) and an instance itself (`IF-MIB::ifInOctets.3`), all of them in one GetRequest — several objects cost one round trip, not one each; a column's name (`ifDescr`) every row, walked after the GET; a table's name (`ifTable`) the table, as the rows Get-SnmpTable gives. A name resolves against the config's MIB when the cmdlet runs, a dotted OID works anywhere a name does, and names tab-complete.

Each sample is the SDK's own: Object (the name and OID), Value, At (when it was read), Definition (the MIB node), and Target (the name of the target it came from). In the shell, Value is the value you compare and compute with, by the rule a Get-SnmpTable cell follows: a counter or a gauge is a number, TimeTicks a timespan, an enumeration its label (`up`), an OID its name (`hrStorageRam`), and an OCTET STRING what its textual convention's DISPLAY-HINT makes of it (a MAC as `00:1A:2B:…`, a DateAndTime as `2026-9-14,13:30:0.0,+2:0`). So `Where-Object Value -gt 1000`, `Where-Object Value -eq 'up'`, `Sort-Object Value`, `Measure-Object Value -Sum` and `$_.Value * 8` do what they say, with no cast. Text is the value as the screen and the CLI show it. Raw is the value as the agent sent it, typed, for a script that asks: `$_.Raw.Type`, `$_.Raw.As[long]()`. A v2 exception in the reply (noSuchObject, noSuchInstance) is not a failure: its Value is `$null`, its Text names it, and `$_.Raw.IsException` is true.

A name that is a group of scalars the config knows as a type — `system`, or any group of a module the SDK ships typed or Import-SnmpMib compiled — reads as that group's compiled record instead of samples: `Get-SnmpValue -Object system` is one GET of the group's scalars bound to `Fathom.Mibs.SnmpV2Mib+SystemGroup`, the object C#'s `GetAsync(SnmpV2Mib.System)` returns, each scalar a typed property, with the Target it came from. Other names in the same call are read as samples, as before. -AsList gives a group and a table as samples too, each object on its own.

With -Next the read is one GetNextRequest, `snmpgetnext`: each object's lexicographic successor, whether or not the object itself exists. With -NonRepeaters or -MaxRepetitions it is one GetBulkRequest, `snmpbulkget -Cn -Cr`: the first -NonRepeaters objects are answered once and each of the rest up to -MaxRepetitions times, row by row; v1 has no GETBULK and refuses it. These are parameters of the read rather than cmdlets of their own because each is one read of the same objects, differing only in which instances answer.

Several targets piped in are read side by side, at most -ThrottleLimit at once, and each sample says which target it came from. Which target a call addresses, and the lab the examples below run against, are written once in about_Fathom.

## EXAMPLES

### EXAMPLE 1

```powershell
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
```

One object from core-1, a target the lab's config names, printed in the sample's default view of Target, Object and Value.

### EXAMPLE 2

```powershell
Get-SnmpValue -Target core-1 -Object sysName, sysDescr, sysUpTime, sysContact, sysLocation
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             sysDescr.0                   Fathom lab switch
core-1             sysUpTimeInstance            3.04:05:06.00
core-1             sysContact.0                 noc@example.net
core-1             sysLocation.0                dc-a, rack 4
```

Five objects in one GET; `sysUpTime` reads `sysUpTime.0`, which prints as `sysUpTimeInstance` because DISMAN-EVENT-MIB defines a node at exactly that OID and the MIB names an object by the deepest node it knows.

### EXAMPLE 3

```powershell
$uptime = Get-SnmpValue -Target core-1 -Object sysUpTime
$uptime.Value.TotalHours
$octets = Get-SnmpValue -Target core-1 -Object ifInOctets.1
$octets.Value / 1MB
$location = Get-SnmpValue -Target core-1 -Object sysLocation
$location.Value.Split(', ')[1]
```

```Output
76.085
5
rack 4
```

Each Value is already the type it reads as: TimeTicks a timespan, a Counter32 a number, an OCTET STRING text.

### EXAMPLE 4

```powershell
(Get-FathomConfig).Environments | Get-SnmpValue -Object sysName, sysLocation | Sort-Object -Property Target -Stable
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-1             sysLocation.0                dc-a, rack 4
core-2             sysName.0                    core-2
core-2             sysLocation.0                dc-a, rack 5
```

Every target of the config's tree piped in and read side by side, sorted by the Target each sample carries.

### EXAMPLE 5

```powershell
Get-SnmpValue -Target core-1 -Object sysName | Format-List
```

```Output
Object : sysName.0
Oid    : 1.3.6.1.2.1.1.5.0
Value  : core-1
Type   : OctetString
At     : 12/23/2026 14:22:13 +00:00
Target : core-1
Scope  :
Syntax : DisplayString
```

One sample as a list: its OID, its SMI type, when it was read and the textual convention its definition names; Scope is empty because Get-SnmpValue stamps a sample with its Target only.

### EXAMPLE 6

```powershell
Get-SnmpValue -Target 127.0.0.1:1162 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
127.0.0.1:1162    sysName.0                    core-2
```

An address given inline is read with a target built on the spot (v2c, community public), and the sample's Target is the address.

### EXAMPLE 7

```powershell
$missing = Get-SnmpValue -Target core-1 -Object ifDescr.9
$missing
$null -eq $missing.Value
$missing.Raw.IsException
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             ifDescr.9                    noSuchInstance
True
True
```

An instance the agent does not hold is a value, `noSuchInstance`, not an error, and `IsException` says so.

### EXAMPLE 8

```powershell
try { Get-SnmpValue -Target 127.0.0.1:1 -Object sysName -Timeout 1 -ErrorAction Stop }
catch { $_.Exception.Message }
```

```Output
'127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

Nothing listens on port 1, so with `-ErrorAction Stop` the read throws, and the message names the address and the timeout.

### EXAMPLE 9

```powershell
$hosts = @'
Name,Address
core-1,127.0.0.1:1161
dark-1,127.0.0.1:1
'@ | ConvertFrom-Csv
$hosts | Get-SnmpValue -Object sysName -Timeout 1 -ErrorAction SilentlyContinue -ErrorVariable failed
$failed | ForEach-Object { '{0}: {1}' -f $_.TargetObject, $_.Exception.Message }
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
dark-1: '127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

A spreadsheet of hosts (`Import-Csv hosts.csv` reads the same rows from a file): each row is read by its Address and named by its Name, and the dark host is one error naming it while core-1 answers.

### EXAMPLE 10

```powershell
Get-SnmpValue -Target core-1 -Object sysDescr.0, ifDescr -Next
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysObjectID.0                linux
core-1             ifDescr.1                    Gi1/0/1
```

One GETNEXT: the successor of `sysDescr.0`, and the first instance of the `ifDescr` column, as `snmpgetnext` prints them.

### EXAMPLE 11

```powershell
Get-SnmpValue -Target core-1 -Object sysUpTime, ifDescr, ifOperStatus -NonRepeaters 1 -MaxRepetitions 2
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysUpTimeInstance            3.04:05:06.00
core-1             ifDescr.1                    Gi1/0/1
core-1             ifOperStatus.1               up
core-1             ifDescr.2                    Gi1/0/2
core-1             ifOperStatus.2               down
```

One GETBULK: `sysUpTime` once, then two rows of `ifDescr` and `ifOperStatus` interleaved, as `snmpbulkget -Cn1 -Cr2` prints them.

### EXAMPLE 12

```powershell
Get-SnmpValue -Target core-1 -Object system | Format-List -Property Target, SysName, SysDescr, SysUpTime, SysContact
```

```Output
Target     : core-1
SysName    : core-1
SysDescr   : Fathom lab switch
SysUpTime  : 3.04:05:06
SysContact : noc@example.net
```

The system group read as its compiled record: one GET, every scalar a typed property — sysUpTime a TimeSpan.

### EXAMPLE 13
```powershell
Get-SnmpValue -Target lab/dc-a -Object sysName | Sort-Object -Property Target
Get-SnmpValue -Target '*-2' -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName.0                    core-1
core-2             sysName.0                    core-2
core-2             sysName.0                    core-2
```

Several devices by one word: every target beneath a scope, then the ones whose names match a wildcard.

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

### -Object
What to read: `sysDescr` (its one instance), `ifDescr` (every row), `IF-MIB::ifInOctets.3`, a dotted OID, or a group of scalars the config knows as a type (`system`), which reads as its compiled record; several travel in one PDU, as many as fit 1472 bytes, and more are asked in further PDUs and come back in the order given. Names tab-complete from the config's MIB.

```yaml
Type: String[]
Parameter Sets: (All)
Aliases: Oid

Required: True
Position: 1
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Next
Read each object's successor with one GETNEXT, as `snmpgetnext` does, rather than the object with a GET. Not together with -NonRepeaters or -MaxRepetitions.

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

### -NonRepeaters
GETBULK's non-repeaters (`snmpbulkget -Cn`): how many of the leading objects are answered once. Giving it, or -MaxRepetitions, makes the read one GETBULK; 0 when not given.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 0
Accept pipeline input: False
Accept wildcard characters: False
```

### -MaxRepetitions
GETBULK's max-repetitions (`snmpbulkget -Cr`): how many successors each remaining object is answered with. Giving it, or -NonRepeaters, makes the read one GETBULK; 10 when not given, as Net-SNMP's.

```yaml
Type: Int32
Parameter Sets: (All)
Aliases:

Required: False
Position: Named
Default value: 10
Accept pipeline input: False
Accept wildcard characters: False
```

### -AsList
For a table or a group of scalars, each object on its own, a sample with its OID and type, rather than the rows or the record.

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
One per object read.

## RELATED LINKS

[Invoke-SnmpWalk](Invoke-SnmpWalk.md)

[Get-SnmpTable](Get-SnmpTable.md)

[Set-SnmpValue](Set-SnmpValue.md)

[about_Fathom](about_Fathom.md)
