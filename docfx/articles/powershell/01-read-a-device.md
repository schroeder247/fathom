<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 1. Read a device

`Get-SnmpValue` performs an SNMP GET. It takes one **object** or many and one **target**, and emits one
**sample** (`SnmpVariableSample`) per object read.

> [!WARNING]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided as is,
> without warranty; use it at your own risk. Run these steps against the lab, not a production device.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`.

## Read one object

```powershell
Get-SnmpValue -Target core-1 -Object sysName
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
```

`sysName` is a MIB name. A scalar has one instance, `.0`, so its name reads that instance. The screen shows the
scalar by its name, since its one instance says nothing, and the sample keeps the instance it read for a script
(`$sample.Object.Name` is `sysName.0`). A column is different: its name reads every row, and each row shows its
instance (`ifDescr.2`). The dotted OID reads the same object, and the sample names it by the MIB all the same:

```powershell
Get-SnmpValue -Target core-1 -Object 1.3.6.1.2.1.1.5
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
```

The default view shows `Target`, `Object` and `Value`. The sample carries more: `At`, when it was read,
and `Definition`, what the MIB says about the object:

```powershell
$sample = Get-SnmpValue -Target core-1 -Object sysName
$sample.At.GetType().Name
$sample.Definition | Format-List -Property Name, Module, Kind, Syntax, Access
```

```Output
DateTimeOffset

Name   : sysName
Module : SNMPv2-MIB,RFC1213-MIB
Kind   : Scalar
Syntax : OctetString
Access : ReadWrite
```

## Read several objects in one request

Pass a list. They travel in **one** GET, not one per name.

```powershell
Get-SnmpValue -Target core-1 -Object sysName, sysDescr, sysUpTime, sysContact, sysLocation
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysName                      core-1
core-1             sysDescr                     Fathom lab switch
core-1             sysUpTime                    3.04:05:06.00
core-1             sysContact                   noc@example.net
core-1             sysLocation                  dc-a, rack 4
```

Each scalar shows by its own name. Its sample keeps the name of the instance it read: `sysName.0`, and for
`sysUpTime.0`, `sysUpTimeInstance`, since DISMAN-EVENT-MIB defines a node with that name at exactly that OID and the MIB
names an object by the deepest node it knows. In a filter, `Object.Name == "sysUpTime"` names it all the same.

## The value is typed

`Value` is the value as you compute with it — a timespan for TimeTicks, a number for a counter or a gauge,
a label for an enumeration, text for a string — so arithmetic and comparison need no cast and no parsing:

```powershell
(Get-SnmpValue -Target core-1 -Object sysUpTime).Value.TotalDays
```

```Output
3.17020833333333
```

It compares as what it is, with the shell's own operators:

```powershell
Get-SnmpValue -Target core-1 -Object sysName, sysDescr | Where-Object -Property Value -Like -Value 'Fathom*'
Get-SnmpValue -Target core-1 -Object sysName, sysDescr | Where-Object -Property Value -EQ -Value 'core-1'
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysDescr                     Fathom lab switch
core-1             sysName                      core-1
```

The typed OID is on the object; `Select-Object` reaches it for a CSV:

```powershell
$oid = @{ Name = 'Oid'; Expression = { $_.Object.Oid.Text } }
Get-SnmpValue -Target core-1 -Object sysName, sysLocation | Select-Object -Property Object, $oid, Value | ConvertTo-Csv
```

```Output
"Object","Oid","Value"
"sysName.0","1.3.6.1.2.1.1.5.0","core-1"
"sysLocation.0","1.3.6.1.2.1.1.6.0","dc-a, rack 4"
```

## Read a column, or one row of it

A table's column has one instance per row, named by the row's index. The column's name reads every row, as a
walk of the column:

```powershell
Get-SnmpValue -Target core-1 -Object ifDescr
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             ifDescr.1                    Gi1/0/1
core-1             ifDescr.2                    Gi1/0/2
```

The name with a row's index reads that one instance, and instances travel in one GET like scalars:

```powershell
Get-SnmpValue -Target core-1 -Object ifDescr.2, ifOperStatus.2, ifInOctets.2, ifSpeed.2
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             ifDescr.2                    Gi1/0/2
core-1             ifOperStatus.2               down
core-1             ifInOctets.2                 0
core-1             ifSpeed.2                    1000000000
```

`ifOperStatus.2` reads as `down`: an enumerated INTEGER shows, and compares, by the label its MIB gives it —
`Where-Object -Property Value -EQ -Value 'down'` — and the number that travelled is `Raw` (`[int]$sample.Raw` is 2).

An object the agent does not hold is an answer, not a failure — the v2 exception comes back by name, its
`Value` is `$null`, and `Raw.IsException` is true:

```powershell
$sample = Get-SnmpValue -Target core-1 -Object snmpInPkts
$sample
$null -eq $sample.Value
$sample.Raw.IsException
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             snmpInPkts                   noSuchInstance
True
True
```

## A device the context does not name

An address works wherever a name does. A target is built on the spot: v2c, the community `public` and a
five-second timeout unless you say otherwise. Splat the settings when they repeat:

```powershell
$core2 = @{ Target = '127.0.0.1:1162'; Community = 'public'; Timeout = '2s' }
Get-SnmpValue @core2 -Object sysName, sysLocation
```

```Output
Target             Object                       Value
------             ------                       -----
127.0.0.1:1162    sysName                      core-2
127.0.0.1:1162    sysLocation                  dc-a, rack 5
```

The `Target` is the address, since nothing named it. A wrong community is answered with silence, as the
standard requires, so it looks exactly like the next section. Retries, the version and SNMPv3 are words of a
target in the context — [step 3](03-targets-and-sessions.md) and [step 5](05-snmpv3.md).

## A target that does not answer

Nothing listens on port 1. The call ends with a non-terminating error naming the target and the timeout; in a
script, `-ErrorAction Stop` with `try`/`catch` handles it, and the exception is the SDK's own.

```powershell
try { Get-SnmpValue -Target 127.0.0.1:1 -Object sysName -Timeout 1s -ErrorAction Stop }
catch { $_.Exception.GetType().Name; $_.Exception.Message }
```

```Output
SnmpUnreachableException
'127.0.0.1:1' did not answer within 3s (3 attempts of 1s)
```

To ask *which* of several devices answer, use `Test-SnmpTarget` ([step 11](11-compare-and-test.md)): a
device that does not answer is its answer, not its failure. The error rules every cmdlet shares are in
[about_Fathom](../../powershell/about_Fathom.md#errors).

## Next steps

- [2. Walk and read tables](02-walks-and-tables.md)
- Reference: [Get-SnmpValue](../../powershell/Get-SnmpValue.md)
- The same read in C#: [Compose a request](../how-to/compose-a-request.md)
