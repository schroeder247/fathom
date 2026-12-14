<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# 2. Read by name

`1.3.6.1.2.1.1.5.0` is `sysName.0`. The MIB corpus turns names into OIDs on the way out and OIDs into names
on the way in, so a sample is legible and a request is readable.

## Prerequisites

[Step 1](01-read-one-value.md): `target` and `factory`.

## The corpus

`SnmpMib.Default` is the standard modules, embedded: SNMPv2-MIB, IF-MIB, and the rest of the base set. A
reference resolves a name to an object; `Describe` goes the other way.

<!-- snippet: tutorial-read-by-name-corpus -->
```csharp
SnmpMib mib = SnmpMib.Default;
SnmpObjectReference sysName = mib.Reference("sysName.0");
Console.WriteLine(sysName.Oid);
Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")));
```

Output:

```text
1.3.6.1.2.1.1.5.0
ifInOctets.3
```

## Read by name

A channel the factory minted carries the container's corpus, so `ReadAsync` takes names and every sample
comes back described.

<!-- snippet: tutorial-read-by-name-read -->
```csharp
await using ISnmpChannel channel = factory.Create(target);
SnmpVariableSet system = await channel.ReadAsync(["sysName", "sysUpTime"]);
Console.WriteLine($"{system.Get<string>("sysName")} up {system.Get<TimeSpan>("sysUpTime")}");
```

Output:

```text
core-1 up 00:20:34.56
```

A name means every instance it names: a scalar's is its one instance, so `sysName` reads `sysName.0`, and a column's
or a table's is every row. The set is looked up by the same names — a scalar's finds its one instance; a column's
rows are named by their index, `ifDescr.2` — and `Get<T>` converts by the SMI type: `TimeTicks` to `TimeSpan`,
counters to `uint`/`ulong`, `OCTET STRING` to `string` or `byte[]`, `OBJECT IDENTIFIER` to `Oid`.

## A vendor module

The configuration's `Mibs` section names directories, files or globs; the corpus imports every module in them
and, by default, follows the directories: a module written into one is imported after the files settle and
the tree composes over the new names.

# [C#](#tab/csharp)

<!-- snippet: tutorial-read-by-name-vendor-module -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithMibs(mibs => mibs.Directories.Add("/etc/fathom/mibs/cisco/**"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-read-by-name-vendor-module -->
```yaml
Fathom:
  Mibs:
    Directories:
      - /etc/fathom/mibs/cisco/**
    Follow: true          # the default: a module dropped in reaches the running tree
    Settle: 00:00:02      # how long the files must be quiet first
```

---

In a container, `services.AddMibDirectory("/etc/fathom/mibs")` writes the same word. The LibreNMS corpus,
4,835 vendor modules, imports whole (`MibCorpusTests`).

## Next steps

[3. Walk a subtree and read a table](03-walk-and-tables.md).
