# 3. Your MIBs

Every read so far used names: `sysName`, `ifTable`. They come from the MIB, the corpus of modules every host
carries as `fathom.Mib`. It turns names into OIDs on the way out and OIDs into names on the way in. The standard
modules are already in it; this step adds your vendor's MIB in the config, reads its objects by name, and
then compiles the same MIB into C# types.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines, whose devices also answer one vendor object, `acmeFanSpeed`
from ACME-FAN-MIB. Copy that module into your project, as you would your vendor's:

```bash
mkdir Mibs
cp ../fathom/samples/Snippets/Mibs/ACME-FAN-MIB.mib Mibs/
```

## The names you already have

`SnmpMib.Default` holds the standard modules, embedded: SNMPv2-MIB, IF-MIB and the rest of the base set. A host
with no `Mibs` section carries exactly this. `Reference` resolves a name to an object, and `Describe` goes the
other way.

<!-- snippet: tutorial-your-mibs-corpus -->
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

A name means every instance it names. A scalar's name is its one instance, so `sysName` reads `sysName.0`; a
column's or a table's name is every row. `Get<T>` converts by the SMI type: `TimeTicks` to `TimeSpan`, counters to
`uint`/`ulong`, `OCTET STRING` to `string` or `byte[]`, `OBJECT IDENTIFIER` to `Oid`.

## Configure your vendor's MIB

The config's `Mibs` section names the MIB text: `Modules` for files, `Directories` for folders or globs. It
sits beside the environments, and the host imports it when it starts:

# [C#](#tab/csharp)

<!-- snippet: tutorial-your-mibs-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .WithMibs(mibs => mibs.Modules.Add("Mibs/ACME-FAN-MIB.mib"))
    .Environment("lab", lab => lab.WithCommunity("public").Target("core-1", "127.0.0.1:17161"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-your-mibs-configuration -->
```yaml
Fathom:
  Mibs:
    Modules:
      - Mibs/ACME-FAN-MIB.mib    # or Directories: [ /etc/fathom/mibs/** ], every module in them
  Environments:
    lab:
      Community: public
      Targets:
        core-1:
          Address: 127.0.0.1:17161
```

---

## Read it by name

The vendor's names now work everywhere the standard ones do:

<!-- snippet: tutorial-your-mibs-read-by-name -->
```csharp
await using FathomHost fathom = FathomHost.From(config);
IFathomTargetNode core = fathom.Environments.Targets["core-1"];

Console.WriteLine(fathom.Mib.Reference("acmeFanSpeed").Oid);
await foreach (SnmpVariableSample fan in core.WalkAsync("acmeFanSpeed"))
    Console.WriteLine($"{fan.Object.Name} = {fan.Value}");
```

Output:

```text
1.3.6.1.4.1.99999.7.2.1.3
acmeFanSpeed.1.1 = 4200
acmeFanSpeed.1.2 = 3900
```

A directory is followed by default: a module dropped into it is imported once the files settle (`Settle`,
two seconds), and the running tree composes over the new names (`Follow: false` turns that off). A module that
imports one the folder lacks still loads, with a warning in the log naming what is missing. In a container,
`services.AddMibDirectory("/etc/fathom/mibs")` says the same thing in code.

## Compile it into C# types

| Mode | How | Best when |
| --- | --- | --- |
| **By name (`Mibs:`)** | Load `.mib` text into `fathom.Mib` at startup | Ad-hoc queries, dynamic vendor folders, PowerShell/CLI |
| **Build-time types (`Fathom.Snmp.Mib.Generator`)** | Roslyn source generator compiles `AdditionalFiles` into `Fathom.Mibs.*` | C# apps wanting compile-time safety and IntelliSense |
| **Run-time types (`AddSnmpMibCompiler`)** | Compiles and caches signed assemblies at startup | Config-driven services loading vendor MIBs without rebuilding |

Names are strings. Compiled, the same MIB becomes C#: a table is a dictionary of records keyed by its INDEX, a
column is a typed property, and an enumeration is an `enum`. The standard modules already ship this way in
`Fathom.Mibs` (`IfMib`, `SnmpV2Mib`, and others); your vendor's MIB gets the same treatment in one of two ways.

**At build time.** The generator reads the project's `.mib` files during the build and makes each module a class:
`ACME-FAN-MIB` is `Fathom.Mibs.AcmeFanMib`, and a typo in your code is a compile error. The `Fathom.Snmp` packages bring it;
a project that references a checkout adds these lines to its project file
([Install: compile your MIBs](../get-started/install.md#compile-your-mibs)):

```xml
<ItemGroup>
  <ProjectReference Include="../fathom/src/Fathom.Snmp.Mib.Generator/Fathom.Snmp.Mib.Generator.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
  <AdditionalFiles Include="Mibs/*.mib" />
</ItemGroup>
```

Then read through the types. The compiled module carries its own names, so this read works with or without the
`Mibs` section. Compiled RFC 2580 groups and compliances also become interfaces your target checks with
`Implements<T>()` and `TryAs<T>(out ...)` — see
[Use and author typed MIBs](../how-to/typed-mibs.md#3-compile-your-own-module):

<!-- snippet: tutorial-your-mibs-typed -->
```csharp
IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry> fans = await core.GetAsync(AcmeFanMib.AcmeFanTable);   // keyed by (tray, slot)
foreach (((int tray, int slot), AcmeFanMib.AcmeFanEntry fan) in fans)
    Console.WriteLine($"tray {tray}, slot {slot}: {fan.AcmeFanSpeed} rpm");
```

Output:

```text
tray 1, slot 1: 4200 rpm
tray 1, slot 2: 3900 rpm
```

`AcmeFanMib.Client` comes with it: the module's objects as methods, minted by a target with
`core.GetClient<AcmeFanMib.Client>()`.

**At run time.** With no build step, reference `Fathom.Snmp.Mib.Runtime` and register its compiler. Every MIB
the config names is then compiled into an automatically signed assembly (using a per-cache key — no manual certificate
setup needed) when the host starts, cached, and reused on later runs when current.

```bash
dotnet add reference ../fathom/src/Fathom.Snmp.Mib.Runtime/Fathom.Snmp.Mib.Runtime.csproj
```

<!-- snippet: tutorial-your-mibs-compile-at-run-time -->
```csharp
await using FathomHost compiled = FathomHost.From(config, services => services.AddSnmpMibCompiler());
```

The same compile runs from the command line as `fathom mib import ./vendor-mibs`, and from PowerShell as
`Import-SnmpMib`. [Use and author typed MIBs](../how-to/typed-mibs.md) covers diagnostics, the cache and signing;
[MIBs as types](../reference/mibs-as-types.md) is the full shape of a compiled module.

## Next steps

[4. Walk a subtree and read a table](04-walk-and-tables.md): the same nodes, walked and read as tables.
