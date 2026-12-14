<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 2. Walk and read tables

A GET reads objects you name. A **walk** reads every object beneath a subtree, and a **table** read shapes
a walk into rows by what the MIB says the table is.

> [!WARNING]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided as is,
> without warranty; use it at your own risk. Run these steps against the lab, not a production device.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`.

## Walk a subtree

```powershell
Invoke-SnmpWalk -Target core-2 -Subtree system
```

```Output
Target             Object                       Value
------             ------                       -----
core-2             sysDescr.0                   Fathom lab switch
core-2             sysObjectID.0                linux
core-2             sysUpTimeInstance            3.04:05:06.00
core-2             sysContact.0                 noc@example.net
core-2             sysName.0                    core-2
core-2             sysLocation.0                dc-a, rack 5
core-2             sysServices.0                0
core-2             sysORLastChange.0            00:00:00.00
core-2             sysORID.1                    ifMIB
core-2             sysORID.2                    lldpMIB
core-2             sysORID.3                    ipMIB
core-2             sysORDescr.1                 IF-MIB
core-2             sysORDescr.2                 LLDP-MIB
core-2             sysORDescr.3                 IP-MIB
core-2             sysORUpTime.1                00:00:00.00
core-2             sysORUpTime.2                00:00:00.00
core-2             sysORUpTime.3                00:00:00.00
```

One sample per object, in OID order, the same shape `Get-SnmpValue` emits. The `sysOR` rows at the end are
the agent's own list of the MIB modules it implements. `-Subtree` is a MIB name or a
dotted OID; `1.3.6.1.2.1` (mib-2) when not given.

On a v2c or v3 target the walk is GETBULK — up to twenty-five successors per round trip — and on a v1
target it is one GETNEXT per object; you never choose. It ends at the first object outside the subtree, or
at `endOfMibView`.

## Filter, group, stop early

Every sample carries its object's name and the MIB's definition of it, so the shell's own verbs do the rest:

```powershell
Invoke-SnmpWalk -Target core-2 -Subtree ifTable | Where-Object -FilterScript { $_.Definition.Name -eq 'ifInOctets' }
```

```Output
Target             Object                       Value
------             ------                       -----
core-2             ifInOctets.1                 7340032
core-2             ifInOctets.2                 1048576
```

```powershell
Invoke-SnmpWalk -Target core-2 -Subtree ifTable | Group-Object -Property { $_.Definition.Name } | Format-Table -Property Name, Count
```

```Output
Name              Count
----              -----
ifAdminStatus         2
ifDescr               2
ifIndex               2
ifInDiscards          2
ifInErrors            2
ifInNUcastPkts        2
ifInOctets            2
ifInUcastPkts         2
ifInUnknownProtos     2
ifLastChange          2
ifMtu                 2
ifOperStatus          2
ifOutDiscards         2
ifOutErrors           2
ifOutNUcastPkts       2
ifOutOctets           2
ifOutQLen             2
ifOutUcastPkts        2
ifSpeed               2
ifType                2
```

Which columns the device answers — all twenty of `ifTable` — and how many rows. A walk is a stream, so `Select-Object -First` stops
it at the device once it has what it needs:

```powershell
Invoke-SnmpWalk -Target core-2 -Subtree interfaces | Select-Object -First 3
```

```Output
Target             Object                       Value
------             ------                       -----
core-2             ifIndex.1                    1
core-2             ifIndex.2                    2
core-2             ifDescr.1                    Gi1/0/24
```

## Read a table as rows

`Get-SnmpTable` walks the table and shapes the result by the MIB. `ifTable` is a table the SDK ships compiled,
so each **row** is its compiled record — `Fathom.Mibs.IfMib+IfEntry`, the same object C#'s `TableAsync`
returns — with a property per column, typed as the MIB declares it, its INDEX column (`IfIndex`) among them,
and the `Target` it came from. The default view is the target, the INDEX and the first two columns after it:

```powershell
Get-SnmpTable -Target core-2 -Table ifTable
```

```Output
Target IfIndex IfDescr          IfType
------ ------- -------          ------
core-2       1 Gi1/0/24 EthernetCsmacd
core-2       2 Gi1/0/23 EthernetCsmacd
```

Name the columns you want, and each cell is its type: an enumerated INTEGER an enum (`Up`, and `-eq up`
matches it), a counter a `Counter32` that sorts as a number, a TimeTicks a TimeSpan. Property names are
case-insensitive, so `ifOperStatus` names `IfOperStatus`. A table no compiled type exists for comes back as
the SDK's generic `Fathom.SnmpRow`, with a property per column the same way.

```powershell
Get-SnmpTable -Target core-2 -Table ifTable | Format-Table -Property IfIndex, ifDescr, ifSpeed, ifOperStatus, ifInOctets
```

```Output
IfIndex IfDescr     IfSpeed IfOperStatus IfInOctets
------- -------     ------- ------------ ----------
      1 Gi1/0/24 1000000000           Up 7340032
      2 Gi1/0/23 1000000000           Up 1048576
```

Then the questions are one filter each — which ports are up, and which has received the most:

```powershell
$ports = Get-SnmpTable -Target core-2 -Table ifTable
$ports | Where-Object -Property ifOperStatus -EQ -Value up | Select-Object -ExpandProperty ifDescr
$ports | Sort-Object -Property ifInOctets -Descending | Select-Object -First 1 -Property ifDescr, ifInOctets
```

```Output
Gi1/0/24
Gi1/0/23

IfDescr  IfInOctets
-------  ----------
Gi1/0/24 7340032
```

The context's tree pipes into a table read too, and every row says which device it came from:

```powershell
(Get-FathomContext).Environments | Get-SnmpTable -Table ifTable | Sort-Object -Property Target, IfIndex | Format-Table -Property Target, ifDescr, ifOperStatus
```

```Output
Target IfDescr  IfOperStatus
------ -------  ------------
core-1 Gi1/0/1            Up
core-1 Gi1/0/2          Down
core-2 Gi1/0/24           Up
core-2 Gi1/0/23           Up
```

A compiled row has every column its module defines — `Select-Object -Property *` shows them — and a column
the device did not answer holds its type's default (`$null` for text). `Get-SnmpMibNode -Subtree ifEntry` lists every
column the MIB defines ([step 7](07-explore-the-mib.md)).

To index rows rather than stream them, `-AsDictionary` hands back the table as one object, its rows keyed by
their typed INDEX, and `Get-SnmpModule` reads a whole module into one object the same way:

```powershell
(Get-SnmpTable -Target core-2 -Table ifTable -AsDictionary)[2].IfDescr
(Get-SnmpModule -Target core-2 -Module IF-MIB).IfTable[1].IfDescr
```

```Output
Gi1/0/23
Gi1/0/24
```
To save rows as CSV, see the
[cookbook](cookbook.md#10-save-a-table-as-csv).

## Walk or table?

A walk streams one sample per object and composes with `Where-Object` and `Select-Object -First`; it is the
verb for "what is beneath this" and for one column across all rows. A table read waits for the whole table
and gives you rows; it is the verb for "every column of each row" and for anything you will index by row.
Both are one walk on the wire.

## Next steps

- [3. Targets and the context](03-targets-and-sessions.md)
- Reference: [Invoke-SnmpWalk](../../powershell/Invoke-SnmpWalk.md) · [Get-SnmpTable](../../powershell/Get-SnmpTable.md)
- The same in C#: [Walk and read tables](../how-to/walk-and-tables.md)
