<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Walk a subtree and read tables

A walk streams a subtree; a table is that walk shaped into rows by the MIB; a typed row is the same row as
a C# record. All three are one channel and one verb each.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `channel`, `mib`, `factory`
and `context`.

- **Minimum:** one `ISnmpChannel` — every read on this page works on a lone channel.
- **Fits into:** the same verbs on a target node, a scope and the environment, and the poll that reads the
  same objects on a cadence — see [How watching works](../concepts/watching.md).

## 1. Walk a subtree

`WalkAsync` is an `IAsyncEnumerable<SnmpVariableSample>`: the first cell arrives before the last is asked
for, and a `break` stops asking. It uses GETBULK at v2c and above and GETNEXT at v1, and stops at the
subtree's boundary.

<!-- snippet: walk-and-tables-walk -->
```csharp
await foreach (SnmpVariableSample cell in channel.WalkAsync(mib.Reference("ifTable")))
    Console.WriteLine($"{cell.Object.Name} = {cell.Value}");
```

Output:

```text
ifIndex.1 = 1
ifIndex.2 = 2
ifDescr.1 = eth0
ifDescr.2 = eth1
ifOperStatus.1 = 1
ifOperStatus.2 = 2
ifInOctets.1 = 18161
ifInOctets.2 = 19161
```

## 2. Filter the walk with LINQ

The walk is a stream, so a question about it is async LINQ — nothing is buffered that you did not ask for:

<!-- snippet: walk-and-tables-filter -->
```csharp
int up = await channel.WalkAsync(mib.Reference("ifOperStatus")).CountAsync(cell => cell.Value.As<int>() == 1);
```

## 3. Shape the walk into a table

`TableAsync` walks the table and hands back an `SnmpTable`: rows in index order, each an `SnmpRow` keyed by
column name.

<!-- snippet: walk-and-tables-table -->
```csharp
SnmpTable table = await channel.TableAsync("ifTable");

Console.WriteLine($"{table.Name}: {table.Count} rows");
foreach (SnmpRow row in table)
    Console.WriteLine($"{row["ifDescr"].As<string>()}: {row["ifInOctets"].As<uint>()} octets in");
```

Output:

```text
ifTable: 2 rows
eth0: 18161 octets in
eth1: 19161 octets in
```

`table[Oid.Parse("2")]` is the row with index 2; `SnmpTable.Shape(mib, "ifTable", walk)` shapes a walk you
already hold, which is how a stored walk becomes a table again.

## 4. Read typed rows

A row type that implements `IMibRowBound<TRow>` names its table and binds itself:

<!-- snippet: walk-and-tables-row-type -->
```csharp
private sealed record Interface(int Index, string Description, uint InOctets, bool Up) : IMibRowBound<Interface>
{
    public static string Table => "ifTable";

    public static Interface Bind(SnmpRow row) => new(
        row.Get<int>("ifIndex"),
        row.Get<string>("ifDescr"),
        row.Get<uint>("ifInOctets"),
        row.Get<int>("ifOperStatus") is 1);
}
```

and `TableAsync<TRow>` returns it:

<!-- snippet: walk-and-tables-typed-rows -->
```csharp
IReadOnlyList<Interface> interfaces = await channel.TableAsync<Interface>();
foreach (Interface iface in interfaces)
    Console.WriteLine($"{iface.Description}: {iface.InOctets} octets in, {(iface.Up ? "up" : "down")}");
```

Output:

```text
eth0: 18161 octets in, up
eth1: 19161 octets in, down
```

The MIB source generator writes such records for you from the MIB module itself — see
[Use and author typed MIBs](typed-mibs.md).

## 5. Walk every target at once

The same verb on the environment fans out over every target and stamps each sample with its target and
scope, so one `GroupBy` is the per-device view:

<!-- snippet: walk-and-tables-every-target -->
```csharp
await foreach (var device in context.Environments.WalkAsync("ifTable").GroupBy(cell => cell.Target))
    Console.WriteLine($"{device.Key}: {device.Count()} cells");
```

## Next steps

- [Use and author typed MIBs](typed-mibs.md)
- [Compose a request](compose-a-request.md)
- [Cookbook](../cookbook.md), recipes 6 to 9
