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
SnmpVariableSet system = await channel.ReadAsync(["sysName.0", "sysUpTime.0"]);
Console.WriteLine($"{system.Get<string>("sysName.0")} up {system.Get<TimeSpan>("sysUpTime.0")}");
```

Output:

```text
core-1 up 00:20:34.5600000
```

`Get<T>` converts by the SMI type: `TimeTicks` to `TimeSpan`, counters to `uint`/`ulong`, `OCTET STRING`
to `string` or `byte[]`, `OBJECT IDENTIFIER` to `Oid`.

## A vendor module

The configuration's `Mibs` section names directories, files or globs; the corpus imports every module in them
and, by default, follows the directories: a module written into one is imported after the files settle and
the tree composes over the new names.

<!-- snippet: tutorial-read-by-name-vendor-module -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithMibs(mibs => mibs.Directories.Add("/etc/fathom/mibs/cisco/**"));
```

```yaml
Fathom:
  Mibs:
    Directories:
      - /etc/fathom/mibs/cisco/**
    Follow: true          # the default: a module dropped in reaches the running tree
    Settle: 00:00:02      # how long the files must be quiet first
```

In a container, `services.AddMibDirectory("/etc/fathom/mibs")` writes the same word. The LibreNMS corpus,
4,835 vendor modules, imports whole (`MibCorpusTests`).

## Next steps

[3. Walk a subtree and read a table](03-walk-and-tables.md).
