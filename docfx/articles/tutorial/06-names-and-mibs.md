# 6. Names and MIBs

Every read so far used names: `sysName`, `ifTable`. They come from the MIB, the corpus of modules every context
carries as `context.Mib`. It turns names into OIDs on the way out and OIDs into names on the way in, so a request is
readable and a sample is legible. This step looks at it directly, and adds your vendor's modules to it.

## Prerequisites

[Step 5](05-configure-from-a-file.md). The page's code needs `using Fathom;` and `using Fathom.Snmp;`.

## The corpus

`SnmpMib.Default` is the standard modules, embedded: SNMPv2-MIB, IF-MIB, and the rest of the base set; a context
with no `Mibs` section carries exactly this. A reference resolves a name to an object; `Describe` goes the other way.

<!-- snippet: tutorial-names-and-mibs-corpus -->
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

A name means every instance it names: a scalar's is its one instance, so `sysName` reads `sysName.0`, and a column's
or a table's is every row. A set is looked up by the same names — a scalar's finds its one instance; a column's rows
are named by their index, `ifDescr.2` — and `Get<T>` converts by the SMI type: `TimeTicks` to `TimeSpan`, counters to
`uint`/`ulong`, `OCTET STRING` to `string` or `byte[]`, `OBJECT IDENTIFIER` to `Oid`.

## A vendor module

The configuration's `Mibs` section names directories, files or globs; the corpus imports every module in them
and, by default, follows the directories: a module written into one is imported after the files settle and
the tree composes over the new names.

# [C#](#tab/csharp)

<!-- snippet: tutorial-names-and-mibs-vendor-module -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .WithMibs(mibs => mibs.Directories.Add("/etc/fathom/mibs/cisco/**"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-names-and-mibs-vendor-module -->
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
4,835 vendor modules, imports whole (`MibCorpusTests`). To compile a vendor module into C# types like `IfMib`, see
[Use and author typed MIBs](../how-to/typed-mibs.md).

## Next steps

[7. Serve and proxy](07-serve-and-proxy.md): the other side of the same engine.
