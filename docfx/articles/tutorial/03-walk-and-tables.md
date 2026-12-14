<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# 3. Walk a subtree and read a table

A walk is a stream of samples; a table is those samples shaped into rows by what the MIB says a row is.

## Prerequisites

[Step 2](02-read-by-name.md): `mib`, and `channel` to `core-1`, whose `ifTable` has two rows. The last two
sections also use `core` and `environment` from [step 4](04-the-environment.md).

## Walk

`WalkAsync` yields every object beneath a root as it arrives — GETBULK under the hood for v2c and v3 — so
a query over the walk is async LINQ.

<!-- snippet: tutorial-walk-and-tables-walk -->
```csharp
await foreach (SnmpVariableSample sample in channel.WalkAsync(mib.Reference("ifTable")))
    Console.WriteLine($"{sample.Object.Name} = {sample.Value}");

int up = await channel.WalkAsync(mib.Reference("ifOperStatus")).CountAsync(sample => sample.Value.As<int>() == 1);
Console.WriteLine($"interfaces up: {up}");
```

Output:

```text
ifIndex.1 = 1
ifIndex.2 = 2
ifDescr.1 = eth0
ifDescr.2 = eth1
ifOperStatus.1 = 1
ifOperStatus.2 = 1
ifInOctets.1 = 18161
ifInOctets.2 = 19161
interfaces up: 2
```

## A table is rows

The MIB says where the entry is, which arc names the column and which arcs are the index; shaping the
walk is a group-by. `TableAsync` does the walk and the shaping in one verb, on a channel as on any node of the
tree (`SnmpTable.Shape` is the shaping alone, for a walk you already hold).

<!-- snippet: tutorial-walk-and-tables-table -->
```csharp
SnmpTable table = await channel.TableAsync("ifTable", mib);           // the walk and the shaping, one verb
Console.WriteLine($"{table.Name}: {table.Count} rows; first ifDescr = {table[0]["ifDescr"].As<string>()}");
```

Output:

```text
ifTable: 2 rows; first ifDescr = eth0
```

## A row type binds itself

A record that says which table it is and how a row becomes it is a typed table. `IMibRowBound<T>` is the
whole contract.

<!-- snippet: tutorial-walk-and-tables-row-type -->
```csharp
internal sealed record Interface(int Index, string Description, uint InOctets, bool Up) : IMibRowBound<Interface>
{
    public static string Table => "ifTable";
    public static Interface Bind(SnmpRow row) => new(
        row.Get<int>("ifIndex"), row.Get<string>("ifDescr"), row.Get<uint>("ifInOctets"), row.Get<int>("ifOperStatus") is 1);
}
```

A node of the tree reads its table as those records:

<!-- snippet: tutorial-walk-and-tables-rows -->
```csharp
IReadOnlyList<Interface> interfaces = await core.TableAsync<Interface>();
foreach (Interface port in interfaces) Console.WriteLine($"{port.Description}: {port.InOctets} octets in, {(port.Up ? "up" : "down")}");
```

Output:

```text
eth0: 18161 octets in, up
eth1: 19161 octets in, up
```

`core` here is a node of the tree (`IFathomTargetNode`, from step 4); on a bare channel, shape the walk as
above.

## Snapshot and diff

`SnapshotAsync` walks a branch into an `SnmpVariableSet`; two sets diff.

<!-- snippet: tutorial-walk-and-tables-diff -->
```csharp
SnmpVariableSet before = await core.SnapshotAsync("system");
SnmpVariableSet other = await environment.Scopes["dc-a"]["core-2"].SnapshotAsync("system");
SnmpVariableDiff diff = before.Diff(other);
foreach (SnmpVariableDelta change in diff.Changed) Console.WriteLine(change);
```

## Next steps

[4. The environment](04-the-environment.md): three devices as one tree.
