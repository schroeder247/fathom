<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# The model

Everything the SDK reads, polls, serves or stores is one function: **a value is `f(target, oid, time)`**.
The three axes are the three things a sample carries, and every type on this page is a slice of that
function along one of them. The words are the type's own; the identifiers here exist in `Fathom.Snmp.Wire` and
`Fathom.Snmp.Core`.

## The three axes

| Axis | Type | Meaning |
| --- | --- | --- |
| target | `SnmpTarget` | where and how to reach one device: `EndPoint`, `Version`, `Community` or `User`, `Timeout`, `Retries`, `Breaker`, `Deadline`, `InFlight`, `Rate`. A record: the same words are the same target |
| object | `Oid`, `SnmpObjectReference`, `MibNode` | which object: the dotted name (`Oid.Parse("1.3.6.1.2.1.1.5.0")`), a reference by name or OID that resolves against the corpus, the corpus's definition of it |
| time | `DateTimeOffset At` on a sample; a plan's `Interval` | when it was read, and how often to read it again |

## The values

| Type | Where | Meaning |
| --- | --- | --- |
| `Oid` | `Fathom.Snmp` | an object's dotted name; `Parse`, `Arcs`, `Suffix`, ordering |
| `SnmpValue` | `Fathom.Snmp` | one SMI-typed value: `Integer`, `OctetString`, `Counter32`, `Gauge32`, `TimeTicks`, `Counter64`, `IpAddress`, `ObjectIdentifier`, `Opaque`, the exceptions (`noSuchObject`, `noSuchInstance`, `endOfMibView`); `Type` is the `SmiType`; `As<T>()` converts, `ToInt64()`, `ToUInt64()` |
| `Varbind` | `Fathom.Snmp` | the wire pair, (`Oid`, `SnmpValue`): what a PDU carries |
| `Pdu`, `SnmpMessage` | `Fathom.Snmp` | one request or reply (`Type`, a `PduType`; `RequestId`, `ErrorStatus`, `ErrorIndex`, `Varbinds`) and its envelope (`Version`, `Community`) |

<!-- snippet: model-values -->
```csharp
Oid oid = Oid.Parse("1.3.6.1.2.1.1.3.0");
SnmpValue value = SnmpValue.TimeTicks(4200);
var varbind = new Varbind(oid, value);
Console.WriteLine(value.As<TimeSpan>());     // prints: 00:00:42
```

## A reference

`SnmpObjectReference` is the one currency every verb takes for "which object": a name (`"sysName"`), an
OID, or both once resolved (`Oid`, `IsResolved`). Strings and `Oid`s convert implicitly, a `MibNode` converts
too, and `mib.Reference("ifInOctets.3")` resolves one. A channel resolves what it is asked against the corpus
it was given, so a reference by name is answered by name.

## A sample

`SnmpVariableSample(Object, Value, At)` is one measurement of one object at one moment. On the way up the
tree each tier stamps its own field — `Target`, `Scope`, `Environment` — and the channel that decoded it sets
`Definition` (the `MibNode`) when the corpus knew the object. A read, a poll tick, a trap and a PowerShell
read all emit samples; a stream is `IAsyncEnumerable<SnmpVariableSample>`.

## A set, a table, a diff

| Type | Meaning | Made by |
| --- | --- | --- |
| `SnmpVariableSet` | one device's variables at one moment, keyed by `Oid`, named by its `Mib`, stamped with its `Target`; `Get<T>(name)`, `TryGet<T>`, `Subtree(branch)`, `Diff(later)`, `ToNameDictionary()` | `channel.ReadAsync(names)`, `SnapshotAsync(branch)`, `SnmpVariableSet.From(varbinds)` |
| `SnmpVariableEntry` | one variable in a set: `Oid`, `Name`, `Value` | enumerating a set by name |
| `SnmpVariableSetCollection` | one wide read: a set per target beneath the scope, `this[target]`, `TryGetValue`, `One` | `SnapshotAsync` / `ReadAsync` on a scope |
| `SnmpTable`, `SnmpRow` | a conceptual table (RFC 2578 §7.1.12): rows by `Index`, columns by name; `As<TRow>()` for a generated row type | `SnmpTable.Shape(mib, "ifTable", walk)`, `TableAsync` |
| `SnmpVariableDiff`, `SnmpVariableDelta` | what changed between two sets | `set.Diff(later)` |
| `SnmpVariableSampleBatch` | what arrived in one window: `Start`, `Width`, `Targets`, `For(target)`, `Subtree(branch)` | `samples.Windows(width)` |

With `channel` and `mib` from the Setup block of [Compose a request](../how-to/compose-a-request.md#prerequisites):

<!-- snippet: model-set-and-table -->
```csharp
SnmpVariableSet read = await channel.ReadAsync(["sysName", "sysUpTime"]);
Console.WriteLine(read.Get<string>("sysName"));                 // prints: core-1
SnmpTable table = await channel.TableAsync("ifTable", mib);
Console.WriteLine(table[0].Get<string>("ifDescr"));                // prints: eth0
```

## A plan

`FathomPollPlan(Objects, Interval)` with `Stagger`, `Offset` and `IntervalFixed` is **what** to poll, as
data, before anything runs it. It travels down the tree and each node refines it (`With(overrides)`); a
configuration's `Watches` section is one; `ZabbixTemplateExporter.Export(plan, mib)` exports one.

## The corpus

`SnmpMib` is the loaded MIB modules: names to OIDs and back (`TryResolve`, `Reference`, `Find`, `Describe`),
`Subtree(root)`, `Modules[name]`; `SnmpMib.Default` is the embedded standard set. See
[The MIB and names](mib-and-names.md).

## The tree

`IFathomNode` is every node: `GetAsync` and `WalkAsync` now, `Observe(plan)` from now on, `Children`,
`Configuration`. `IFathomScope` adds names (`this[name]`, `Where`, `Scopes`, `Targets`); `IFathomTargetNode` adds the
`Target` and its `Variables`; `IFathomEnvironment` is the root with its `Mib`. See
[Composition](composition.md) and [Components](components.md).

## Next

- [Components](components.md): every type alone, and the verb that lifts it onto the next.
- [Streams and queries](streams-and-queries.md): what a stream is and how it is read.
