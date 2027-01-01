# 4. Walk a subtree and read a table

A walk is a stream of samples; a table is those samples shaped into rows by what the MIB says a row is.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines, then [step 2](02-the-environment.md#the-config)'s
config and host blocks, which make `fathom` and `environment`. This step reads `core-1`, whose `ifTable`
has two rows:

<!-- snippet: tutorial-walk-and-tables-start -->
```csharp
IFathomTargetNode core = environment.Targets["core-1"];
```

## Walk

`WalkAsync` yields every object beneath a root as it arrives — GETBULK under the hood for v2c and v3 — so
a query over the walk is async LINQ.

<!-- snippet: tutorial-walk-and-tables-walk -->
```csharp
await foreach (SnmpVariableSample sample in core.WalkAsync("ifTable"))
    Console.WriteLine($"{sample.Object.Name} = {sample.Value}");

int up = await core.WalkAsync("ifOperStatus").CountAsync(sample => sample.Value == 1);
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

The same walk on `environment` walks every device beneath it, each sample stamped with the target it came from.

## A table is rows

The MIB says where the entry is, which arc names the column and which arcs are the index; shaping the walk is a
group-by. `GetTableAsync` does the walk and the shaping in one verb:

<!-- snippet: tutorial-walk-and-tables-table -->
```csharp
SnmpTable table = await core.GetTableAsync("ifTable");                   // the walk and the shaping, one verb
Console.WriteLine($"{table.Name}: {table.Count} rows; first ifDescr = {table[0]["ifDescr"].As<string>()}");
```

Output:

```text
ifTable: 2 rows; first ifDescr = eth0
```

## A typed table

The standard tables ship as types, so a row comes back as a record, keyed by its index, every column typed —
`ifOperStatus` as its enumeration, not a number:

<!-- snippet: tutorial-walk-and-tables-typed -->
```csharp
IReadOnlyDictionary<int, IfMib.IfEntry> interfaces = await core.GetAsync(IfMib.IfTable);
foreach ((int index, IfMib.IfEntry entry) in interfaces)
    Console.WriteLine($"{index}: {entry.IfDescr} is {entry.IfOperStatus}, {entry.IfInOctets} octets in");
```

Output:

```text
1: eth0 is Up, 18161 octets in
2: eth1 is Up, 19161 octets in
```

A column the device did not answer is `null`, never `0`, so a missing counter cannot pass for an idle port. Notice the
indexing difference: `SnmpTable` (`table[0]`) is positional (`0`-based), whereas the typed dictionary is keyed by the
row's `ifIndex`. These are positive identifiers and can have gaps.

## Your own row type

For a table no module types, or when you want a small domain projection of a wide table (such as a computed `bool Up`
property) instead of compiling the vendor MIB, write the record yourself: one that says which table it is
and how a row becomes it is a typed table. `IMibRowBound<T>` is the whole contract. The record goes at the end of
`Program.cs`, after every statement:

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
IReadOnlyList<Interface> ports = await core.GetTableAsync<Interface>();
foreach (Interface port in ports) Console.WriteLine($"{port.Description}: {port.InOctets} octets in, {(port.Up ? "up" : "down")}");
```

Output:

```text
eth0: 18161 octets in, up
eth1: 19161 octets in, up
```

## Capture a subtree and diff

`GetSubtreeAsync` walks a branch into an `SnmpVariableSet`; two sets diff.

<!-- snippet: tutorial-walk-and-tables-diff -->
```csharp
SnmpVariableSet before = await core.GetSubtreeAsync("system");
SnmpVariableSet other = await environment.Scopes["dc-a"]["core-2"].GetSubtreeAsync("system");
SnmpVariableDiff diff = before.Diff(other);
foreach (SnmpVariableDelta change in diff.Changed) Console.WriteLine(change);
```

Output:

```text
sysDescr.0: lab switch core-1 → lab switch core-2
sysName.0: core-1 → core-2
```

## Next steps

[5. Watch the environment](05-watch.md): the same tree, polled on a plan.
