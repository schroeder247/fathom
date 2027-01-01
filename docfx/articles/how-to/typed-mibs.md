# Use and author typed MIBs

`SnmpMib` is the corpus: every name, its OID, its syntax and its place in the tree, with the standard RFC
modules embedded so names work at once. Typed rows are C# records bound to a table, written by a source
generator or by hand. This page is both, and how a vendor module joins the corpus.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `fathom`, `core`, `mib`.

- **Minimum:** `SnmpMib.Default` — the corpus, the generated types and a hand-written binding all work with
  no device and no container.
- **Fits into:** `GetTableAsync<TRow>` on any `ISnmpQueryable`, the config's `Mibs:` section, and the
  corpus following its files (§6).

## 1. Explore the corpus

<!-- snippet: typed-mibs-explore-corpus -->
```csharp
MibNode node = mib.Find("ifInOctets")!;
Console.WriteLine($"{node.Name} {node.Oid} {node.Kind} {node.Syntax} {node.Access} ({node.Module})");
Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")));
Console.WriteLine(mib.Subtree("system"));
Console.WriteLine(mib.Modules["IF-MIB"]);
```

Output:

```text
ifInOctets 1.3.6.1.2.1.2.2.1.10 Column Counter32 ReadOnly (IF-MIB,RFC1213-MIB)
ifInOctets.3
system (16 object(s))
IF-MIB (91 node(s))
```

`Find` takes a name or an OID; `Describe` names an instance, index and all; `Reference(name)` is the
`SnmpObjectReference` every verb takes; `TryResolve` is the non-throwing name to OID. A `MibSubtree` and a
`MibModule` are both collections of `MibNode`, indexed by name, so `mib.Subtree("ifTable")["ifDescr"]`
and `mib.Modules["IF-MIB"]["ifDescr"]` are the same node.

## 2. The standard modules are already types

`Fathom.Mibs` ships SNMPv2-MIB, IF-MIB, IP-MIB, LLDP-MIB, BRIDGE-MIB, ENTITY-MIB and HOST-RESOURCES-MIB as
types: `IfMib.IfTable`, `IfMib.IfEntry`, `SnmpV2Mib.System`. Any other module joins them when its `.mib` file is in
your project. See [MIBs as types](../reference/mibs-as-types.md).

## 2a. Use the compiled types

ASN.1 describes classes and data, so a conceptual table already is a record and an enumerated column
already is an `enum` — written in another language. The source generator reads a MIB module at build time
and says the same thing in C#. `ifTable` is `IfMib.IfTable`, its rows are `IfMib.IfEntry`, and the enum is
`IfMib.IfOperStatusValue`, all in `Fathom.Mibs`:

<!-- snippet: typed-mibs-compiled-types -->
```csharp
IReadOnlyDictionary<int, IfMib.IfEntry> rows = await core.GetAsync(IfMib.IfTable);   // keyed by ifIndex
foreach (IfMib.IfEntry row in rows.Values)
    Console.WriteLine($"{row.IfDescr}: {row.IfInOctets} octets in, {row.IfOperStatus}");
```

Output:

```text
eth0: 18161 octets in, Up
eth1: 19161 octets in, Down
```

`row.IfInOctets` is a `Counter32` because IF-MIB says so; a typo is a build error, and renaming a column is
a refactor.

## 3. Compile your own module

Put the MIB in the project. There is no descriptor to write and none to keep in step, because the module is
the declaration: the generator reads it with `SmiParser`, the same parser the corpus uses at run time
(§5), so a module and its types cannot disagree.

The packages bring the generator and give it every `.mib` file in the project. From a checkout, two items in your project file do it
([Install: compile your MIBs](../get-started/install.md#compile-your-mibs)).

A convention another `.mib` file in the folder defines, and one the module imports from SNMPv2-TC (`RowStatus`,
`StorageType`), type the column as the wire carries it, as the run-time compiler does.

`Mibs/MY-APP-MIB.mib`, exactly as the vendor ships it:

```text
MY-APP-MIB DEFINITIONS ::= BEGIN

IMPORTS
    OBJECT-TYPE, Integer32, Gauge32, enterprises FROM SNMPv2-SMI
    DisplayString                                FROM SNMPv2-TC;

myApp OBJECT IDENTIFIER ::= { enterprises 9999 }

myQueueTable OBJECT-TYPE
    SYNTAX      SEQUENCE OF MyQueueEntry
    MAX-ACCESS  not-accessible
    STATUS      current
    ::= { myApp 10 }

myQueueEntry OBJECT-TYPE
    SYNTAX      MyQueueEntry
    MAX-ACCESS  not-accessible
    STATUS      current
    INDEX       { myQueueIndex }
    ::= { myQueueTable 1 }

MyQueueEntry ::= SEQUENCE {
    myQueueIndex  Integer32,
    myQueueName   DisplayString,
    myQueueDepth  Gauge32,
    myQueueState  INTEGER
}

myQueueIndex OBJECT-TYPE
    SYNTAX      Integer32 (1..2147483647)
    MAX-ACCESS  not-accessible
    STATUS      current
    ::= { myQueueEntry 1 }

myQueueName OBJECT-TYPE
    SYNTAX      DisplayString (SIZE (0..64))
    MAX-ACCESS  read-only
    STATUS      current
    ::= { myQueueEntry 2 }

myQueueDepth OBJECT-TYPE
    SYNTAX      Gauge32
    MAX-ACCESS  read-only
    STATUS      current
    ::= { myQueueEntry 3 }

myQueueState OBJECT-TYPE
    SYNTAX      INTEGER { idle(1), busy(2) }
    MAX-ACCESS  read-only
    STATUS      current
    ::= { myQueueEntry 4 }

END
```

A vendor often puts the parent of its modules in a file of its own (`VENDOR-SMI`). Put that file in the folder too: without it
the build warns (FA2001) that the parent is not defined, and the objects beneath it are missing from the class.

What comes out: `Fathom.Mibs.MyAppMib`, with `MyAppMib.MyQueueTable`
and its row `MyAppMib.MyQueueEntry`; a `[MibTable("myQueueTable")] public partial record MyQueueRow;` you declare
is filled with the properties `MyQueueName` (`string`), `MyQueueDepth` (`uint`) and `MyQueueState` (the nested
`enum MyQueueStateValue { Idle = 1, Busy = 2 }`) and implements `IMibRowBound<MyQueueRow>`. Columns are named
properties, never positional parameters, and every one is nullable: a column a device did not report is `null`, never `0`. Syntax maps to `Counter32`, `Counter64`,
`TimeSpan` (TimeTicks), `uint` (Gauge32, Unsigned32), `IPAddress`, `Oid`, `byte[]` (Opaque, and an OCTET STRING nothing
calls text), `string` (DisplayString, SnmpAdminString, a convention with a text DISPLAY-HINT) and `int` (INTEGER); an enumerated INTEGER becomes an `enum` named
after the column plus `Value`, and BITS a `[Flags]` enum of the same name whose member *n* is bit *n*, so
`row.Capabilities?.HasFlag(CapabilitiesValue.Router)` reads one bit.

Three things worth knowing:

- **`[MibTable]` fills tables only.** A generated scalar model would need a shape of its own to bind against,
  and that is what a variable set already is; `[MibModule]` also emits `MibScalar<T>` and `MibGroup<T>` handles.
- **`[MibTable]` resolves no imports.** A table's shape is local — the row names the table, each column names the
  row — so `[MibTable]` alone compiles without the standard corpus; full module compilation (`[MibModule]` and `.mib`
  files) resolves `IMPORTS` from sibling files and `SNMPv2-TC`, warning (`FA2001`) if a parent module such as
  `VENDOR-SMI` is missing.
- **The module is also a client.** `MyAppMib.Client` reads the module's objects as methods
  (`GetMyQueueTableAsync()`) and names what arrives with the module, with no `.mib` file at run time; a target in the
  tree mints it (`GetClient<MyAppMib.Client>()`), and `services.AddSnmpClient<MyAppMib.Client>()` injects it by the
  device's name. `Mibs:` (§5) is for a module nobody compiled. See [MIBs as types](../reference/mibs-as-types.md#a-module-is-a-client).
- **RFC 2580 conformance interfaces and refinements.** Generated `OBJECT-GROUP`, `NOTIFICATION-GROUP`, and
  `MODULE-COMPLIANCE` definitions become interfaces that a module client implements. A target's `sysORTable` claims
  populate `SnmpDeviceIdentity.Conformance`, letting code check `Implements<T>()` and `TryAs<T>(out ...)` (or inspect
  `MibConformances.Of<T>()`). Refinements and `VARIATION`s from the built-in index and runtime-imported modules are
  exposed on `MibNode.Refinements`; objects a device's listed capabilities mark `not-implemented` appear in
  `SnmpDeviceIdentity.NotImplemented` and are omitted automatically from polls (event 1037).

## 4. Write a bound type by hand

The generator is a convenience, not the contract. A bound row is `IMibRowBound<TRow>`: which table, and how
a shaped row becomes one of these.

<!-- snippet: typed-mibs-bound-type -->
```csharp
public sealed record Uplink(string Name, ulong InOctets) : IMibRowBound<Uplink>
{
    public static string Table => "ifTable";

    public static Uplink Bind(SnmpRow row) => new(row.Get<string>("ifDescr"), row.Get<ulong>("ifInOctets"));
}
```

`GetTableAsync<TRow>` reads the table the type names and binds every row:

<!-- snippet: typed-mibs-bound-type-read -->
```csharp
IReadOnlyList<Uplink> uplinks = await core.GetTableAsync<Uplink>();
SnmpTable shaped = await core.GetTableAsync("ifTable");            // the same rows, untyped
```

`SnmpTable.Shape(mib, "ifTable", walk)` shapes samples you already hold, so a stored walk binds the same
way — see [Walk a subtree and read tables](walk-and-tables.md#4-read-typed-rows).

## 5. Import vendor MIB text

A module nobody compiled arrives as text, a file or a directory, and joins the corpus through the config:

# [C#](#tab/csharp)

<!-- snippet: typed-mibs-import-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .WithMibs(mibs =>
    {
        mibs.Directories.Add("/etc/fathom/mibs");
        mibs.Modules.Add("/etc/fathom/mibs/ACME-FANS-MIB.mib");
        mibs.Follow = true;
    });
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: typed-mibs-import-configuration -->
```yaml
Fathom:
  Mibs:
    Directories:
      - /etc/fathom/mibs
    Modules:
      - /etc/fathom/mibs/ACME-FANS-MIB.mib
    Follow: true
```

---

or through the container's corpus, in code:

<!-- snippet: typed-mibs-import-services -->
```csharp
IServiceCollection services = new ServiceCollection();
services.AddSnmpMib(mib => mib.With(MibDirectoryLoader.Load("/etc/fathom/mibs", mib)));   // or AddMibDirectory / AddMibModuleFile / AddMibModule
```

Without a container, `SmiImporter.Import` and `MibDirectoryLoader.LoadWithDiagnostics` return a
`MibImportResult`: the resolved nodes, and `Diagnostics` with `ErrorCount`, `WarningCount` and `HasErrors`.
Import does not throw by default, because a real vendor corpus produces a handful of warnings and still
works; `ThrowOnProblems()` is the strict form for CI. A problem the parser found in the text carries the `Line` it
is on. A missing anchor is said once, with how many definitions beneath it were left out, rather than once for each.

<!-- snippet: typed-mibs-import-diagnostics -->
```csharp
MibImportResult result = MibDirectoryLoader.LoadWithDiagnostics("./vendor-mibs", SnmpMib.Default);
foreach (SmiDiagnostic diagnostic in result.Diagnostics) Console.WriteLine(diagnostic);
SnmpMib extended = SnmpMib.Default.With(result);
```

Output, for a folder whose ACME-FANS-MIB types an object by a convention from a module the folder lacks:

```text
Warning: ACME-FANS-MIB: acmeFanState: SYNTAX 'AcmeFanState' is neither a base type of RFC 2578 §7.1 nor a TEXTUAL-CONVENTION this import defines, so the object has no type: import the module that defines it
```

## 5a. Compile vendor MIB text into types, at run time

The same emitter the build runs is in `Fathom.Snmp.Mib.Runtime`: register it and the config's MIB text is compiled
into types when the host starts, cached, and loaded like a built-in module — `MibTypes` (in the container) then
knows the module, and the PowerShell module's `Get-SnmpTable`, `Get-SnmpModule` and group reads hand its types back.
The config names the MIB text:

# [C#](#tab/csharp)

<!-- snippet: typed-mibs-compile-configuration -->
```csharp
FathomConfig config = new FathomConfig()
    .WithMibs(mibs => mibs.Modules.Add("/etc/fathom/mibs/ACME-FANS-MIB.mib"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: typed-mibs-compile-configuration -->
```yaml
Fathom:
  Mibs:
    Modules: [ /etc/fathom/mibs/ACME-FANS-MIB.mib ]
```

---

and the host over it, with the compiler registered:

<!-- snippet: typed-mibs-compile-at-run-time -->
```csharp
await using FathomHost fathom = FathomHost.From(config, services => services.AddSnmpMibCompiler());
MibTypes types = fathom.Services.GetRequiredService<MibTypes>();
MibModuleTypes fans = types["ACME-FANS-MIB"];          // the class Fathom.Mibs.AcmeFansMib, its tables and its Snapshot
```

`IMibAssemblyCompiler.Compile(path, scope, progress)` is the same compile on demand, reporting its stages — parse,
generate, compile, sign — through `IProgress<MibCompileProgress>`; `Import-SnmpMib` is it, with a progress bar, and
`fathom mib import` is it from the [command line](cli.md#compile-vendor-mibs-into-types).

**What a MIB imports.** A vendor's MIBs come as a set: the objects hang under the vendor's SMI module and are typed by
its TC module. A module the SDK ships, or the base SMI, needs nothing; any other module named in `IMPORTS` is looked
for among the files beside the one being compiled (a host passes every file its `Mibs` names instead), read, and
followed for its own imports. Only the file's own modules become classes; a column typed by a convention from
another file becomes that convention's enum. Every file a module was taken from is hashed into the manifest, so
editing it recompiles the module too. When definitions hang under a module no file defines, the compile fails
naming the module and where it looked.

**The cache.** One entry per MIB file: `Fathom.Mibs.<MODULE>.dll`, `manifest.json` (the modules, the SHA-256 of each
source file and of the assembly, the Fathom and emitter versions) and `manifest.sig`. A changed source, another
Fathom or another emitter makes the entry stale: it is compiled again, never loaded. A later process, or a hosted
service reading the same config — with or without the compiler — loads a current entry in milliseconds.

| Scope | Where | Private key |
| --- | --- | --- |
| `CurrentUser` | `~/.local/share/fathom-snmp/mibs` (Linux), `~/Library/Application Support/fathom-snmp/mibs` (macOS), `%LOCALAPPDATA%\fathom-snmp\mibs` (Windows) | protected by ASP.NET Core Data Protection: DPAPI on Windows; on macOS and Linux the key ring is a file in the cache readable by the user only, so the protection there is the file's permissions |
| `AllUsers` | `/var/lib/fathom-snmp/mibs` (Linux), `/Library/Application Support/Fathom SNMP/mibs` (macOS), `%ProgramData%\Fathom SNMP\mibs` (Windows) | a file readable by its owner only (root, or Administrators); writing needs elevation |

`FATHOM_MIBS_HOME` moves both under one root (`current-user`, `all-users`), for a service account or a test.
Precedence is built in < AllUsers < CurrentUser, and each replacement is logged (event 2015).

**The cost.** `Fathom.Snmp.Mib.Runtime` carries Roslyn (about 9 MB; inside PowerShell 7.6 it binds to the copy PowerShell
ships). The first compile in a process pays Roslyn's start-up, a second or two; each module after that is a fraction
of a second. Loading a cached assembly needs no Roslyn at all, so a host that only loads — `Fathom.Snmp.Core` alone —
does not carry it.

### Security

What the loader does, every time: it finds an entry only from a MIB file the config names — a
config never names an assembly, and no folder is scanned for DLLs; it verifies the manifest's ECDSA P-256 signature under
the scope's public key (`signing.pub`, world-readable); it recomputes the assembly's SHA-256 and every source's,
and loads the bytes it hashed, so a file swapped after the check is never the one run. Any mismatch is refused,
logged (event 2012), and recompiled where it can be. Before signing, the compiler audits the assembly's metadata:
only the runtime, `Fathom.Snmp.Core` and `Fathom.Snmp.Wire` may be referenced, and nothing in `System.IO`, sockets, HTTP,
reflection by name or emit, the loader, a process or native code. The loader asks the same of the bytes it is about
to load, so a correctly signed assembly that reaches for any of them is refused too. MIB text is data: every string from a module is written as
a C# literal by Roslyn's formatter and every name checked by Roslyn as an identifier, so a hostile module at worst
fails to compile.

The key is trusted only when nobody but you or the machine's administrators could have put it there. That is asked of
the key and of every folder above it, since whoever can replace a folder replaces the key in it; under
`FATHOM_MIBS_HOME`, up to that root. On Windows each must be owned by Administrators, SYSTEM or TrustedInstaller, and by
you for your own cache, and nobody else may write or replace it. This matters because any user may create files in
ProgramData, where the machine's cache lives. Elsewhere none may be writable by every user, and for the machine's cache
not by a group either, nor be a link. A key that fails this signs nothing: every entry under it is refused (event 2012,
and `fathom mib verify` says why), and the compiler neither reads it nor makes one beside it. Correct the permissions it
names, or remove the cache and compile again. A manifest also belongs to the one MIB file whose entry it is in, so an
entry copied over another's is refused.

This protects against a planted, swapped or tampered DLL, against a planted key, and against anyone who can write the
cache without the scope's private key. The machine's cache trusts what its administrators wrote: that is the line,
by decision, and there is no trust anchor beyond it. It cannot protect against code already running as the same user: that code
can use the user's key exactly as Fathom does.

### Only what was compiled here runs

An instance — you on this machine, or this machine for all its users — runs only the MIB code it compiled itself.
The signing key is made on the first compile, never leaves its cache, and there is no setting that names another:
an assembly compiled anywhere else (another machine, another account, a CI job) is refused, and the refusal
(event 2012) says what to do instead: name its `.mib` file. A config has no word for an assembly at all.

So what you ship to many hosts is the MIB text, which is data. Each host compiles it for itself the first time it
starts — a new container or a replaced machine does the same, with no step of yours — and keeps the result until the
text changes. A host that must not carry the compiler takes its MIBs at build time instead
([step 3](#3-compile-your-own-module)): those types are part of your own application, and no cache or key is involved.

### Following changes

`MibTypes` follows the section as the name corpus does (`MibTypesSource`): a module added to a running host, a MIB
file edited under `Follow`, or a change to `Compile` composes the set again — compiling what
became stale — and swaps it in whole (event 2016). The previous set's load contexts unload once nothing holds their
types; a value already read keeps working. A set that cannot be composed leaves the working one in place (event 2017).

### net-snmp's directories

`Mibs: NetSnmpDirectories: true` adds the folders net-snmp's tools search — `MIBDIRS` when set (a leading `+` adds to
the defaults), else `~/.snmp/mibs`, `/usr/local/share/snmp/mibs` and `/usr/share/snmp/mibs` — to the corpus and to
what is compiled. Their text is only read and compiled by Fathom into its own signed cache; nothing in them is loaded.

## 6. Follow the files

With `Follow: true` the hosted corpus follows its directories and modules, imports again when a file
changes (event 1013), and the tree composes over the new names without a restart; an import that fails
leaves the corpus as it was (event 1014). `SnmpMibSource.Generation` counts the imports.

## Next steps

- [Walk a subtree and read tables](walk-and-tables.md)
- [The MIB and names](../concepts/mib-and-names.md)
- [PowerShell: Explore the MIB](../powershell/07-explore-the-mib.md)
