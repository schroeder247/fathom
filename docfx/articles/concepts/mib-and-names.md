<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# The MIB and names

SNMP speaks in OIDs; people speak in names. The corpus of names is `SnmpMib`, and this page explains what it
is, where it comes from, how a name becomes an OID and an OID gets its name back, and the one rule that
makes names automatic: the MIB decorates every channel innermost, so a sample is named the moment it is
received.

## Where this sits

```mermaid
flowchart LR
    F["MIB files (SMIv1/v2)"] -->|SmiImporter.Import| N["MibNode[]"]
    N -->|SnmpMib.With| M["SnmpMib"]
    D["Mibs: section"] -->|SnmpMibSource| M
    M -->|WithMib, innermost| C["ISnmpChannel"]
    M -->|Reference / TryResolve| R["SnmpObjectReference"]
    C -->|Object.Name · Definition| S["SnmpVariableSample"]
```

## What `SnmpMib` is

`SnmpMib` is an immutable, ordered collection of `MibNode`, one per object the corpus knows:

| Member | Answers |
| --- | --- |
| `SnmpMib.Default` | the embedded index of the standard modules (SNMPv2-MIB, IF-MIB, IP-MIB, RMON, OSPF and about a hundred more), generated into `Resources/mib-index.tsv`; enough for every example in these pages |
| `SnmpMib.Empty` | no names at all; OIDs only |
| `With(nodes)` | a new corpus with these nodes added; the original is untouched |
| `TryResolve(name, out oid)` | a name, `name.index`, or dotted OID text to an OID |
| `Reference(name)` | the same, as an `SnmpObjectReference` carrying both |
| `Find(name)`, `Find(oid)` | the `MibNode` itself, or the nearest ancestor for an OID |
| `Describe(oid)` | the name back: `ifInOctets.3`, or the longest known prefix plus the rest |
| `Subtree(root)` | a `MibSubtree`: the nodes under one root, walkable as children |
| `Modules` | the `MibModule` per source module, each with its `Identity` node |
| `WellKnownRoots` | `iso`, `org`, `dod`, `internet`, `mgmt`, `mib-2`, `enterprises`: the anchors every import needs |

A `MibNode` carries `Name`, `Oid`, `Module`, `Kind` (`Node`, `Scalar`, `Table`, `Row`, `Column`, `Notification`), `Syntax`,
`Access`, `DisplayHint`, `Units` and `Description`. It is what a sample's `Definition` points at.

## Where a corpus comes from

Four sources, all producing `MibNode` values that `With` folds into the corpus:

1. **Embedded.** `SnmpMib.Default` needs no file.
2. **Imported in code.** `SmiImporter.Import(sources)` parses SMIv1 and SMIv2 text and returns a
   `MibImportResult`: the nodes and every `SmiDiagnostic` the parser raised. `MibDirectoryLoader.Load(directory)`
   does the same for a folder, resolving imports between its files.
3. **Declared in the configuration.** The `Mibs:` section (`WithMibs(m => m.Directories.Add("/usr/share/snmp/mibs"))`,
   or `AddMibDirectory`, `AddMibModuleFile`, `AddMibModule` in DI) is read by `SnmpMibSource`, which holds the
   `Current` corpus and, when `Follow` is on, watches the directories and publishes a new generation when a
   file changes. The environment's `Mib` and every channel the factory mints follow it.
4. **Compiled.** A `[MibModule]` class's `Module` is the nodes the build placed, so `SnmpMib.Default.With(AcmeFanMib.Module)`
   names that module's objects with no file at run time, and its generated client (`AcmeFanMib.Client`, minted by a
   target with `GetClient<T>()` or injected after `AddSnmpClient<T>()`) does so for its own channel and the container's MIB
   ([MIBs as types](../reference/mibs-as-types.md#a-module-is-a-client)).

An import that fails does not throw by default; the diagnostics are logged as events 20xx
([Diagnostics](../reference/diagnostics.md)) and the nodes that did parse are kept. A caller who wants an
import to be all-or-nothing calls `MibImportResult.ThrowOnProblems()`, which raises `SmiImportException`
carrying the same diagnostics.

## The null-default rule

Every place a corpus is optional defaults to `SnmpMib.Default`, never to no names: the channel factory decorates
with `mib ?? SnmpMib.Default`, `SnmpVariableSet.From(varbinds, mib)` and `SnmpTable.Shape(mib, ...)` take the
corpus they are given, and a node built by hand without one inherits its parent's. The consequence is that
names are always available for the standard MIBs, and `SnmpMib.Empty` is a choice, not an accident.

## `SnmpObjectReference`: name or OID, one currency

Every verb that takes "an object" takes `SnmpObjectReference`. A string converts implicitly, and so does an
`Oid`, so `channel.GetAsync(["sysName.0"])` and `channel.GetAsync([Oid.Parse("1.3.6.1.2.1.1.5.0")])` are the
same call. A reference has a `Name`, an `Oid` and `IsResolved`; one made from a string is resolved when the
corpus that receives it knows the name, and a name the corpus does not know fails at the first read with
`SnmpUnknownObjectException` naming it. Names are resolved where the corpus is: at the channel for a read,
at the scope for a poll plan, so a plan written as names reaches the wire as OIDs once.

## Names versus instances

`sysName` is an object; `sysName.0` is its one instance. `ifInOctets` is a column; `ifInOctets.3` is the
instance for interface 3. A GET needs an instance; a walk needs an object. The corpus knows the difference:
`Reference("ifInOctets")` resolves to the column's OID, and `Describe` of a received OID appends the index
after the longest known name, so a walk of `ifTable` yields `ifDescr.1`, `ifDescr.2`, and a value's
`Definition` is the column's node for every row.

## How an OID gets its name back

A sample is named on reception, inside `WithMib`, before any other decorator sees it. That is why the MIB
sits innermost: a logger above it logs names, a subtree guard compares positions the corpus resolved, and a
consumer never calls `Describe` by hand. A channel built without `WithMib` yields samples whose `Object.Name`
is the OID text and whose `Definition` is null; everything still works, only unnamed.

`SnmpVariableSet` keeps the corpus it was built with, so `set.Get<string>("sysName")` resolves through the
same names the samples carry, and a `SnmpTable` shaped by a corpus knows its columns by name.

## Next

- [The model](model.md): the reference, the sample, the set.
- [Typed MIBs](../how-to/typed-mibs.md): generated row types over a corpus.
