# MIBs as types

**A module is a class the build fills.** Every object a MIB module defines is a C# member: a handle per
scalar, table and column that carries the OID, the CLR type its value reads as and its definition together; a
record per row and per group of scalars; an enum per enumerated INTEGER. Textual conventions resolve to the
BCL type each one means. The same record reads a device and serves as one.

The examples start from the [Setup block](../how-to/compose-a-request.md#prerequisites)'s `fathom`: `device` is a
channel or a target node, `core1` is the target node `fathom.Environments.Targets["core-1"]`, and `scope` and `site`
are scopes above it, such as `fathom.Environments["lab"]["dallas"]`.

## The standard modules ship typed

`Fathom.Mibs` holds SNMPv2-MIB, IF-MIB, IP-MIB, LLDP-MIB, BRIDGE-MIB, ENTITY-MIB and HOST-RESOURCES-MIB as
types, generated from the corpus the SDK ships. Nothing to declare, nothing to load — `using Fathom.Mibs;` and:

<!-- snippet: mibs-as-types-standard-modules -->
```csharp
string name = await device.GetAsync(SnmpV2Mib.SysName);                                   // MibScalar<string>
SnmpV2Mib.SystemGroup system = await device.GetAsync(SnmpV2Mib.System);                   // one GET, one record
IReadOnlyDictionary<int, IfMib.IfEntry> ports = await device.GetAsync(IfMib.IfTable);        // rows, keyed by ifIndex
IfMib.IfEntry port = await device.GetAsync(IfMib.IfEntry.Key(ifIndex: 3));                     // one row, by its INDEX
PhysicalAddress mac = await device.GetAsync(IfMib.IfPhysAddress, IfMib.IfEntry.Key(3));   // one cell

string? uplink = ports[3].IfDescr;                                                             // a row by its INDEX
var down = ports.Values.Where(p => p.IfOperStatus == IfMib.IfOperStatusValue.Down);            // LINQ over records

await foreach (SnmpRowSample<IfMib.IfEntry> tick in scope.Watch(IfMib.IfTable))
    Console.WriteLine($"{tick.Target} {tick.Row.IfDescr} {tick.Row.IfOperStatus}");
```

**A table is its rows by their INDEX.** A table handle carries the INDEX's type — `IfMib.IfTable` is a
`MibTable<IfEntry, int>` — so its read is an `IReadOnlyDictionary<int, IfMib.IfEntry>`, the same collection the
module's `Snapshot` holds for it, enumerated in index order. A table whose INDEX has no value-equal type (raw
octets) is a `MibTable<TRow>`, and its read is an `IReadOnlyList<TRow>` in index order, as its snapshot's is.

**A row is named by its INDEX, typed.** Every row record carries a `Key(...)` the generator writes from the
table's INDEX clause: its parameters are the index columns, named and typed as the MIB declares them, and it
encodes them into the row's arcs the way RFC 2578 §7.7 says — one arc for an integer, a length then the
octets for a variable string, the octets alone for a fixed-size one, nothing before an `IMPLIED` last entry.

<!-- snippet: mibs-as-types-row-keys -->
```csharp
Console.WriteLine(IfMib.IfEntry.Key(ifIndex: 3));                                                                // prints: 3
Console.WriteLine(IpMib.IpNetToPhysicalEntry.Key(3, IpMib.InetAddressType.Ipv4, IPAddress.Parse("10.0.0.1")));   // prints: 3.1.4.10.0.0.1
Console.WriteLine(BridgeMib.Dot1dTpFdbEntry.Key(PhysicalAddress.Parse("00-1A-2B-3C-4D-5E")));                    // prints: 0.26.43.60.77.94
```

The key knows its table, so `GetAsync(key)` needs nothing else, and a column of another table will not take
it: `GetAsync(IpMib.IpAddressIfIndex, IfMib.IfEntry.Key(3))` does not compile. Reading a row back
decodes the same arcs onto the record. `row.IpAddressAddr` is the `SnmpInetAddress` the INDEX carried: the octets
RFC 4001 defines, which read as an `IPAddress` (an IPv6 zone becomes its `ScopeId`), a `Zone` or a DNS `Host`, so
rows whose addresses differ only in zone are separate rows. An `IPAddress` converts to it implicitly, as the key
above shows.

`device` is a channel or a target, and the verbs answer one value, record, table or row. On a scope — an
environment, a site, the root — the same verbs answer **one per target**, keyed by the target's name:

<!-- snippet: mibs-as-types-scope-reads -->
```csharp
IReadOnlyDictionary<string, string> names = await fathom.Environments["lab"]["dallas"].GetAsync(SnmpV2Mib.SysName);
IReadOnlyDictionary<string, IReadOnlyDictionary<int, IfMib.IfEntry>> ports = await site.GetAsync(IfMib.IfTable);
```

A scope is read once, every target at once, and the answers are grouped by the target each came from —
never merged into one. A target that does not implement the object has no entry (`TryGetValue` says so);
an empty table is still an answer, so every target has one. `Watch` streams what the
config polls from every device beneath a scope, each row stamped with the device it came from; a channel or a
client used by itself says how often in the call, `channel.Watch(IfMib.IfTable, TimeSpan.FromMinutes(1))`.

## A module is an object

Every module also compiles to a `Snapshot`: every scalar a property, every table a dictionary keyed by the
typed INDEX its definition declares. One explicit read fills it — a GET for the scalars, a walk per table —
and from there it is plain C#, never a property that goes to the wire:

<!-- snippet: mibs-as-types-snapshot -->
```csharp
IfMib.Snapshot ifMib = await core1.GetAsync<IfMib.Snapshot>();

string? name = ifMib.IfTable[3].IfDescr;                        // ifTable keyed by ifIndex, an int
string? alias = ifMib.IfXTable[3].IfAlias;                      // ifXTable AUGMENTS ifEntry: the same key
IpMib.Snapshot ipMib = await core1.GetAsync<IpMib.Snapshot>();
var arp = ipMib.IpNetToPhysicalTable[(3, IpMib.InetAddressType.Ipv4, IPAddress.Parse("10.0.0.9"))];

IReadOnlyDictionary<string, IfMib.Snapshot> site = await fathom.Environments["lab"]["dallas"].GetAsync<IfMib.Snapshot>();
```

Across a scope it is one object per target, by name; a target that could not be read is left out
([Errors](errors.md)).

The key's type is the INDEX clause, resolved against the whole corpus: a table indexed by another table's
column (`ifRcvAddressTable` by `ifIndex`) and a row that AUGMENTS another take that column's type. A table whose
INDEX has no value-equal type (an LLDP management address, raw octets) is a list instead.

## Your own module: the file is enough

Put the `.mib` file in the project. The packages give every `.mib` file beneath it to the compiler. From a checkout, two items in your project file do it
([Install: compile your MIBs](../get-started/install.md#compile-your-mibs)).
Each module in them is a class: `ACME-FAN-MIB` is `Fathom.Mibs.AcmeFanMib`, beside the standard modules and under the name a runtime
import gives it, with its handles, its rows and their typed keys, its client and its `Snapshot`. The build reads the file
with the same parser the runtime uses, and places its objects through the anchors the shipped corpus knows
(`enterprises`, `mib-2`, `ciscoMgmt` …). The standard modules a vendor's folder carries for its imports are read and not
made twice: `Fathom.Mibs` has them.

Set `<EnableDefaultMibItems>false</EnableDefaultMibItems>` in a project whose `.mib` files are data, not code; the ones it
wants typed are then its own `<AdditionalFiles Include="Mibs/*.mib" />` items.

## A class of your own choosing

To give a module's class another name or namespace, or to type a module the shipped corpus has and no file does, declare
it. The build fills it, and makes no other class for that module:

<!-- snippet: mibs-as-types-any-module -->
```csharp
[MibModule("ACME-FAN-MIB")]
public static partial class AcmeFanMib;
```

The module is the unit, because it is the unit SMI defines and the unit a device reports implementing (`sysORTable`).

## A namespace of your own choosing

<!-- snippet: mibs-as-types-directory -->
```csharp
[assembly: MibModules(Namespace = "Acme.Mibs")]
```

puts every module the files hold there: `ACME-FAN-MIB` is `Acme.Mibs.AcmeFanMib`. `Include = "CISCO-*"` compiles some of
them. A module a class already declares with `[MibModule]` stays that class's. The INDEX, AUGMENTS, UNITS and
named numbers come from the module's own text, the same way a runtime import reads them.

What the parser cannot read, the build says, against the file and line: **FA2001** (a warning) for a definition it
skipped, such as a `TRAP-TYPE` with no `ENTERPRISE` or an OID assignment not written `::= { parent n }`, or for
definitions whose parent no file in the project defines (add the file that does), which are
then missing from the types; **FA2002** (an error)
for a `.mib` file that holds no module at all. The runtime import reports the same text's problems in the same words.

## A module is a client

As a gRPC service compiles to `Greeter.GreeterClient`, every module compiles to a client. `AcmeFanMib.Client` reads
the module's objects as methods — `GetAcmeFanChassisAsync()`, `GetAcmeFanTableAsync()`, `GetAcmeFanEntryAsync(tray, slot)`
with the INDEX as typed parameters, `GetSnapshotAsync()` — and names what arrives with the module itself, so nothing
is registered beside it. A target the config declares mints its client, as Azure's `BlobContainerClient` mints
a `BlobClient`:

<!-- snippet: mibs-as-types-client-tree -->
```csharp
AcmeFanMib.Client fan = fathom.Environments.Targets["fan-1"].GetClient<AcmeFanMib.Client>();   // over the target's own channel, lent
```

The client reads over the target's own channel — its settled reach, its policies, its environment's sockets — and
is a view over it: a client owns nothing and is not disposable, as a gRPC client is not, so the tree keeps the wire it
polls over. In a container, a client is injected by the
device's name, keyed, as Microsoft now advises for `HttpClient` too; SNMP is that case, since many devices implement
one module:

<!-- snippet: mibs-as-types-client-services -->
```csharp
services.AddSnmpClient<AcmeFanMib.Client>();                                  // any device the config declares, by its name
services.AddSnmpClient<AcmeFanMib.Client>("bench", "10.9.0.5")                // one declared here: Targets:bench
    .AddDecorator(channel => channel.AsReadOnly());
```

<!-- snippet: mibs-as-types-client-consumer -->
```csharp
public sealed class FanDashboard([FromKeyedServices("fan-1")] AcmeFanMib.Client fans)
{
    public async Task<uint?> SpeedAsync(int tray, int slot) => (await fans.GetAcmeFanEntryAsync(tray, slot)).AcmeFanSpeed;
}
```

A scope or an environment mints a client per device beneath it, by name. To ask every device one thing, read the scope
itself: it asks them all at once and answers once per target:

<!-- snippet: mibs-as-types-client-scope -->
```csharp
IFathomScope dallas = fathom.Environments["lab"]["dallas"];
IReadOnlyDictionary<string, AcmeFanMib.Client> fans = dallas.GetClients<AcmeFanMib.Client>();   // a client per target
IReadOnlyDictionary<string, IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry>> tables = await dallas.GetAsync(AcmeFanMib.AcmeFanTable);   // one read, one answer per target
```

With one device declared with its client, `AcmeFanMib.Client` is also injected by its type alone; with more, asking by type
is an error that says how to name one. For a name known only at run time, `factory.Create<AcmeFanMib.Client>(name)` on
`ISnmpChannelFactory` mints a client whose `Channel` is yours to dispose.

A name means one device: the target the config names `fan-1`, or the one `bench` declares in code (a file's
top-level `Targets: bench:` says the same). A name two
targets share is refused, and one none has says so. Registering the client teaches the container's MIB the module, so
the config, the plane and the shell name its objects too; the target's builder takes `AddDecorator` for that
device's channels only. Without a container or a tree, a client is built over any channel, which stays yours to
dispose:

<!-- snippet: mibs-as-types-client -->
```csharp
var fans = new AcmeFanMib.Client(channel);                                                       // a view over any channel; the channel stays yours to dispose
IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry> rows = await fans.GetAcmeFanTableAsync();   // keyed by (tray, slot)
AcmeFanMib.AcmeFanEntry fan = await fans.GetAcmeFanEntryAsync(2, 5);                             // one row, by its INDEX
await foreach (SnmpVariableSample sample in fans.WalkAsync(AcmeFanMib.AcmeFanTable))
    Console.WriteLine(sample);                                                                   // prints: acmeFanSpeed.2.5 = 4200
```

**What the module does not know.** A client reads as a channel does, and the rest of the channel is its `Channel` (a
SET, the target): an object no compiled module defines is read as any channel reads it, named as far as the MIB knows — the untyped call on the same
client, as `GetStringAsync` is on a typed `HttpClient`'s. Against a device that also answers a board revision under
ACME's arc:

<!-- snippet: mibs-as-types-client-unknown -->
```csharp
await foreach (SnmpVariableSample sample in fans.WalkAsync("1.3.6.1.4.1.99999.9"))
    Console.WriteLine(sample);                                                                   // prints: enterprises.99999.9.0 = rev-b
```

A table's typed rows hold the columns its module declares; a walk of the table on the same client
(`fans.WalkAsync(AcmeFanMib.AcmeFanTable)`) returns every cell the device answers, named as far as the MIB knows. An
untyped read that takes a name — `fans.GetTableAsync("acmeFanTable")`, `fans.GetVariablesAsync(["acmeFanChassis.0"])` — resolves it
with the MIB the client names with, its module included, as a read on a target resolves with the tree's.

## A module's groups are interfaces

RFC 2580 says what an implementation of a module is: each OBJECT-GROUP collects the objects an implementation answers
for, and each MODULE-COMPLIANCE names the groups it must have. The compiler reads these clauses in the same pass as
everything else, and each one becomes an interface on the module's class:

- A group is an interface whose members are the client's own reads of its objects. `IfMib.IIfGeneralInformationGroup`
  has `GetIfTableAsync()`, `GetIfNumberAsync()` and the others.
- A compliance is an interface that inherits the groups it mandates, so `IfMib.IIfCompliance3` is both
  `IIfGeneralInformationGroup` and `ILinkUpDownNotificationsGroup`.
- The module's `Client` implements all of them.

A device says what it implements when the tree identifies it: its `sysORTable` lists the module, the group, or a
compliance that mandates the group. Many devices leave that table empty, so a target node also learns from the reads
it already makes. Once an object a group collects has answered, the device implements that group, and once every object
group a compliance mandates has answered, it implements the compliance. Notification groups don't count here, because
they're sent rather than read. Either way the answer is already there, so asking is free:

<!-- snippet: mibs-as-types-conformance -->
```csharp
IFathomTargetNode core = fathom.Environments.Targets["core-1"];
bool compliant = core.Implements<IfMib.IIfCompliance3>();                         // what the device said when it was identified
if (core.TryAs(out IfMib.IIfGeneralInformationGroup? interfaces))                 // IF-MIB's client, as the group it implements
    return await interfaces.GetIfNumberAsync();
```

`TryAs` mints the client over the target's own channel, borrowed as `GetClient` does, and only when the device
implements the interface. A device that has not been identified, and has not answered anything yet, implements
nothing. The interface's
`[MibConformance]` attribute carries the group's name, OID, module and members, which `MibConformances.Of<T>()`
returns. The interface is enough on its own: a vendor's group or compliance is judged by its own module's nodes, so
the host's MIB does not have to be given the module first.

A policy selects by the same names in text: `When: Implements("ifCompliance3")` picks the devices that claimed the
compliance when they were identified, and `Implements("ifGeneralInformationGroup")` picks those that claimed the group
or a compliance that mandates it.

## A notification is a type

A `NOTIFICATION-TYPE` becomes a handle and a record: `IfMib.LinkDown` and `IfMib.LinkDownNotification`, whose properties
are the objects of its `OBJECTS` clause, another module's included. A version 1 `TRAP-TYPE` does too.

<!-- snippet: mibs-as-types-notification -->
```csharp
await sender.Trap(new IfMib.LinkDownNotification { IfIndex = 3, IfOperStatus = IfMib.IfOperStatusValue.Down }).SendAsync();

await foreach (SnmpNotificationSample<IfMib.LinkDownNotification> down in receiver.OfType(IfMib.LinkDown))
    Console.WriteLine($"port {down.Value.IfIndex} on {down.Received.Source}");
```

`notification.As(...)` is `null` for any other notification. An object the sender left out is `null`, and
`Index` says which row the columns are of. The whole path is in [Send and receive traps](../how-to/traps-and-informs.md).

## The module names what arrives

A typed read, write or watch needs no MIB: on the wire the OID is the object's name, and the handle carries the OID, the
type and the definition. A client names what arrives by itself. Text needs the names: a config that says
`Objects: [acmeFanTable]`, a channel asked by string, a shell. One line gives them every module the project was built
with. `Fathom.Mibs.CompiledMibs.All` is the list the build writes, the modules of the projects it references included.
One module joins a MIB the same way: `AcmeFanMib.Module` is the nodes the build placed, and `SnmpMib.With` folds them in
as it folds a module read from text.

<!-- snippet: mibs-as-types-compiled-names -->
```csharp
services.AddSnmpMib(mib => mib.With(CompiledMibs.All));                           // every module this project was built with
ISnmpChannel named = channel.WithMib(SnmpMib.Default.With(AcmeFanMib.Module));   // a walk of AcmeFanMib.AcmeFanTable reads acmeFanSpeed.2.5 = 4200
```

`channel` is any channel, one built by hand included, and `services` an `IServiceCollection`. No `.mib` file is
needed at run time. Composing is explicit, as registering a generated System.Text.Json serializer context is: a module joins
the MIB it is given to, and no other. Every channel a container hands out, injected ones included, names with its MIB. Its nodes carry every fact the module states except its DESCRIPTION; the
config's `Mibs:` is for a module nobody compiled, and adds its descriptions to one that was.
RFC 2580 compliance `OBJECT` refinements and `AGENT-CAPABILITIES` `VARIATION`s are exposed on `MibNode.Refinements`
for the built-in index and runtime-imported modules, and objects a device's listed capabilities mark `not-implemented`
surface in `SnmpDeviceIdentity.NotImplemented` (skipped automatically by polls, event 1037).

## What a handle is

| Handle | Says statically | In a plan it names |
| --- | --- | --- |
| `MibScalar<T>` | a GET; one value; one item | its instance (`sysName.0`) |
| `MibColumn<TRow, T>` | one cell per row; one item prototype | the whole column, walked |
| `MibTable<TRow, TKey>` | a walk; rows keyed by the typed INDEX; a discovery rule | its subtree |
| `MibTable<TRow>` | a walk; rows in index order, for an INDEX that cannot key a dictionary | its subtree |
| `MibGroup<TGroup>` | scalars read together | its subtree |

Every handle converts to an `SnmpObjectReference`, so it goes wherever a name went: a watch's objects, a
plan, `GetAsync([...])`. Every handle carries `Oid`, `Module`, `Syntax`, `Units` and `DisplayHint` from the
definition, so an exporter or a formatter needs no second lookup.

| SMI | C# |
| --- | --- |
| `INTEGER { up(1), down(2) }` | an `enum` — the object's own (`IfOperStatusValue`), or the convention's, shared by name (`RowStatus`) |
| `TruthValue` | `bool` |
| `DateAndTime` | `DateTimeOffset` |
| `MacAddress`, `PhysAddress` | `PhysicalAddress` |
| `InterfaceIndex` | `int` |
| `TimeTicks`, `TimeStamp`, `TimeInterval` | `TimeSpan` |
| `Counter32`, `Counter64`, `Gauge32` | `Counter32`, `Counter64`, `uint` |
| `IpAddress` | `IPAddress` |
| `OBJECT IDENTIFIER`, `AutonomousType` | `Oid` |
| `DisplayString`, `SnmpAdminString`, any convention with a text `DISPLAY-HINT` (`255a`, `255t`) | `string` |
| every other `OCTET STRING` | `byte[]`: nothing in the module says the octets are text, and a string could not give them back |

**Every column, scalar and notification object is nullable, because an agent may not answer it.** `null` means it was
not reported; a `0`, an `Off` or an empty text is what the device said. Only the parts of a row's INDEX are always
there: they are read from the row's own name.

A cell the agent answered with another type than its MIB declares (an INTEGER where the column is a `Counter32`) is
`null` too, and the row's `Unreadable` holds it by column name with what the agent sent. Reading that cell alone, or
in a group of scalars, throws `InvalidCastException`.

<!-- snippet: mibs-as-types-missing -->
```csharp
foreach (IfMib.IfEntry port in ports.Values)
    Console.WriteLine($"{port.IfIndex} {port.IfInOctets?.ToString() ?? "not reported"} {string.Join(", ", port.Unreadable.Keys)}");
```

An INDEX part that is an `OCTET STRING` is a `string` even where a column would be `byte[]`, so that the table stays a
dictionary by its INDEX.

## The record serves as the device

<!-- snippet: mibs-as-types-serve-records -->
```csharp
IfMib.IfEntry[] ports = [new() { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = "Gi1/0/1", IfOperStatus = IfMib.IfOperStatusValue.Up }];
await using ISnmpListener twin = SnmpVariableSet.From(ports).With(SnmpVariableSet.From(system)).Serve(community: "public");
```

Every row and group knows how to write itself back as varbinds, so a typed object is also an agent's state: a
simulator, a proxy, a twin of a device that was read. It serves the values it holds and nothing for a `null`, and octets
read are the octets served. (Two records with a `byte[]` column compare that column by reference, as C# compares arrays.)

## Compiled at run time

A vendor module given as text need not wait for a build. With `Fathom.Snmp.Mib.Runtime` registered
(`services.AddSnmpMibCompiler()`, and always in the PowerShell module), the MIB text the config's `Mibs:` names
is compiled by the same emitter into a signed assembly in the user's cache, and loaded into its own collectible assembly load
context; a host without the compiler loads what is already compiled there and current. A config names MIB
text, never an assembly: an instance runs only the MIB code it compiled itself. `MibTypes`, in the
container, is every module the host knows as a type — the built-in ones, then the machine's cache, then the
user's — by module name, with tables and groups by OID. The cache, its keys and what the loader checks are in the
[typed MIBs how-to](../how-to/typed-mibs.md#5a-compile-vendor-mib-text-into-types-at-run-time).

## In the shell

PowerShell hands back the same types. `Get-SnmpTable` emits a compiled table's records (`Fathom.Mibs.IfMib+IfEntry`)
and, with `-AsDictionary`, the one keyed dictionary `GetAsync` answers; `Get-SnmpValue -Object system` is the
`SnmpV2Mib+SystemGroup` record `GetAsync(SnmpV2Mib.System)` answers; `Get-SnmpModule` is
`GetAsync<TSnapshot>`, so `(Get-SnmpModule -Target core-1 -Module IF-MIB).IfTable[3].IfDescr` works. A
surface without generics finds a name's compiled shape in the host's `MibTypes` (every module known as a
type, by name; tables and groups by OID). The generic `SnmpRow` is the fallback only for a table no compiled
type exists for, and `Invoke-SnmpWalk` stays the raw explorer. See [Get-SnmpTable](../../powershell/Get-SnmpTable.md)
and [Get-SnmpModule](../../powershell/Get-SnmpModule.md).

## Next

- [Where a fact is said](../concepts/where-a-fact-is-said.md) — a device's identity and its neighbours as facts the tree selects on.
- [The config file](config-file.md#discover) — `Discover: lldp://seed` and `arp://seed`.
