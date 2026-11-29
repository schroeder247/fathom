# Fathom — the source map

What each file is, and why it exists: this page says where the shape lives.

```
Fathom.Asn                     BER, zero-copy over spans
Fathom.Wire                    the SNMP model: OIDs, values, PDUs, codecs (v1/v2c and v3), targets, USM
Fathom.Core                    the composite, the MIB, both ends of the wire, and the DI surface
Fathom.Configuration.Generator [OptionsSection] types -> the graph's enum; FA1001/FA1002 (build-time only)
Fathom.Mib.Generator           .mib modules -> typed row records + enums (build-time only; shares SmiParser)

Fathom.Templates               export what a device implements: Zabbix, Prometheus
Fathom.Store                   history as a pipeline stage (EF Core)
Fathom.Analysis                spikes and change points over the plane (ML.NET), and the `spikes` sink
Fathom.AspNetCore              `MapFathom()`: the control plane and the data plane as minimal API endpoints
Fathom.PowerShell              the shell surface — twenty-nine cmdlets and the `Fathom:` drive over the context (the session's root: a host over a configuration manager)
Fathom.Cli                     the `fathom` command line: task-named commands (get, walk, table, set, …) that mirror the cmdlets
```

The projects below the gap are tiers *over* the SDK, not parts of it: each is a thing you do **with** Fathom,
and keeping them separate is what keeps a YAML serializer, EF Core and the PowerShell contract out of the
core's dependency graph.

Dependencies point one way: `Core -> Wire -> Asn`. Nothing points back.

## Fathom.Asn — the encoding

| File | What it is |
|---|---|
| `Asn.cs` | Tags, classes, the identifier octet. The vocabulary of X.690. |
| `BerReader.cs` | A forward reader over `ReadOnlySpan<byte>`. Allocates nothing; a value is a slice of the datagram. |
| `BerWriter.cs` | The writer, over `IBufferWriter<byte>`. |
| `BerLength.cs` | How long a thing will be once encoded — so a PDU is sized before it is written, not grown while it is. |

## Fathom.Wire — the protocol

| File | What it is |
|---|---|
| `Snmp.cs` | `Oid` (arcs, vectorized compare, `StartsWith`/`Suffix`/`Concat`), `SnmpValue`, `Varbind`, `Pdu`, `SnmpMessage`, `SmiType`. |
| `Smi.cs` | The SMI numeric types (`Integer32`, `Gauge32`, `Counter32/64`, `TimeTicks`), each `IParsable`/`ISpanFormattable`. |
| `Codec.cs` | `ISnmpCodec` and `BerSnmpCodec` — message ⇄ bytes, plus the request-id peek the receive loop uses. |
| `Target.cs` | `SnmpTarget`, `SnmpStreamPolicy`, `UsmUser`. What is being asked, and how. |
| `SecretProtection.cs` | `ProtectedSecret` — sealed at construction, renders as `***`, plaintext only behind `Reveal()`. |
| `SnmpSecrets.cs`, `UsmCrypto.cs` | USM keys, localization, auth/priv. |
| `SnmpException.cs` | The exception family every caller filters on: `SnmpUnreachableException`, `SnmpOverloadedException`, `SnmpErrorException`, `SnmpProtocolException`. |
| `SnmpText.cs`, `DisplayHint.cs` | RFC 2579 DISPLAY-HINT rendering. |
| `SnmpAddress.cs`, `TrapV1Translation.cs`, `SnmpNotificationPreamble.cs` | Endpoint description, and RFC 3584 v1→v2c trap translation (the preamble OIDs are internal; their public name is `Fathom.SnmpNotifications`). |

## Fathom.Core — the tree

### The shape

| File | What it is |
|---|---|
| `Composite.cs` | `ISnmpQueryable`, `ISnmpPollable`, `ISnmpNode`. **The whole architecture is these three.** Every tier answers them identically. |
| `Model.cs` | `SnmpObjectReference` (OID-first, name as label; coverage measured in **arcs**), `SnmpVariableSample`, `SnmpTier`. |
| `SnmpPollPlan.cs` | The plan travelling down, and `SnmpPollOverrides` (`Interval`, `Stagger` — the wire words are the channel's, settled once by `SnmpReach`). `With` **is** the tree's precedence; `IntervalFixed` is the watch's own cadence, which the tree does not override; `Enforce` is a policy's, over both. |
| `SnmpMonitor.cs` | The monitor coming up. `Empty` is the identity, `Merge` is associative and flattening; a container's monitor *is* the merge of its children's. |
| `SnmpContainer.cs` | Any interior node. Every method is refine → delegate → merge; `Slot` divides a stagger width among children. |
| `SnmpVariableScope.cs` | A branch of the OID tree with its own policy. Filtering is **subset**, not match-or-bail. |

### The wire beneath it

| File | What it is |
|---|---|
| `ISnmpChannel.cs` | `ISnmpChannel` (a channel is an `ISnmpQueryable` like every tier above it) and `ISnmpExchange` — the protocol boundary, where one PDU becomes one round trip. |
| `SnmpChannel.cs` | Encode, exchange, yield each varbind as a sample. Owns protocol decisions only: which PDU a verb becomes, the three ways a walk ends, and that an error status is the agent's answer rather than a transport failure. |
| `UdpSnmpExchange.cs` | **One socket set, many conversations.** Correlated by request id *and* source address; the in-flight bound is a `ConcurrencyLimiter` that refuses as `SnmpOverloadedException`; ephemeral binds never share a port. |
| `SnmpPoll.cs` | **A node polling on its own heartbeat** — internal, started by a node inside `Observe`: a `PeriodicTimer` after the plan's offset, one read per tick (never overlapping), `.Current` kept by the poll, a `DropOldest` buffer per reader. No scheduler outside the tree. |

### The scope — the composite as a collection

| File | What it is |
|---|---|
| `Composite.cs` (tiers) | `ISnmpScope : ISnmpNode, IReadOnlyList<ISnmpTargetNode>`, `ISnmpTargetNode` (with `Variables`, a `SnmpVariableScopeCollection` indexed by what a branch covers), `ISnmpVariableScope`, `ISnmpEnvironment` — the structural contracts beside the behavioural pair, top to leaf. |
| `SnmpTierDecorators.cs` | `SnmpDecoratedScope` and its target and environment faces — one node decoration applied to a scope and to everything navigated to beneath it; what `Logged`/`WithNames` return for a tier. |
| `SnmpDataPlane.cs` | **The integration point.** `SnmpDataPlane` over one observation (the `watches` section's, registered by `AddSnmp`; or any node's, or several merged): the stream every consumer shares, `Current`, `Windows`, `Where(string)` (a Dynamic LINQ predicate, parsed once here for every presentation layer), `Leaves`, `Readers`; disposing ends the poll. |
| `SnmpVariableSampleStreams.cs` | `Paced(clock)` — a replay at its recorded gaps, on an injected clock. `Windows(width)` over any sample stream — cut by the samples' own `At`, one window of lateness tolerated, delivered when the stream has moved a window past. No Ix, no Rx, no timer. |
| `SnmpVariableSampleBatch.cs` | target × oid × one window: `Start`/`End`, `Targets`, `Latest`, `For(target)` → `SnmpVariableSet` (so `Diff` compares windows), `Subtree`. |
| `FathomConfigurationExtensions.cs` | The configuration, written in C#: a property-based root (`Environments`, `Watches`, `Policies`, …), `Add(name, configure)` on a section, nouns that descend (`Scope`, `Target`, `Variable`), verbs that are their keys prefixed `With` (`WithInterval`, `WithTimeout`, `WithCommunity`…), `Assign`/`Exempt`/`Watch` for assignments, `Where` for a condition. |
| `FathomContext.cs` | **The absolute root: the access point.** `From(options | section | dictionary)`: the configuration realised in a container of its own — `Environments` (the tree), `Environment(name)`, `Plane`, `Channels`, `Receivers`, `Agents`, `Senders`, `Mib`, `ToDictionary()`. |
| `SnmpLogPolicy.cs` | `SnmpLogKind` (the category grammar `Fathom.{Kind}.{path}`), `SnmpLogRule` (a predicate, a level, a message; `Parse` from text), `SnmpLogTap` (rules as a sink), `SnmpPredicates` (text to predicate, once, for the plane and the rules). |
| `SnmpLoggingFilters.cs` | The configuration's `Logging` blocks as `LoggerFilterRule`s on the categories under each node's path — `IConfigureOptions<LoggerFilterOptions>`, registered by `AddSnmp`. |
| `SnmpTwin.cs` | **A sink that answers as a device would.** `ISnmpSampleSink` + `ISnmpChannel`: the latest sample per object; `GetAsync`/`WalkAsync`/`SetAsync` over that state; `From(set)` seeds a captured device. The proxy, the simulator and an in-tree replay are three feeds of it. |
| `SnmpServedTwins.cs` | A stream served: one twin per target, bound on first mention, fed while the stream runs; `EndPoints[name]`. What `Serve` on a stream or the plane returns. |
| `SnmpSinks.cs` | `WriteAsync(sink, stream)` — push a whole stream into any sink. |
| `MibChannel.cs` | **The MIB at the channel.** `WithMib(mib)` — names in, names and definitions out; the factory's innermost decoration on every channel, so a sample is deserialized once, on reception. `Deserialized(mib)` is the same for one sample. |
| `SnmpEnvironment.cs` | `SnmpEnvironment : SnmpScope` — one address space, stamping `Environment`; and `SnmpEnvironments : SnmpScope`, **the root**: every environment as one scope, what `Build` returns and DI hands out (also as `SnmpScope`, `ISnmpNode`, `ISnmpQueryable`), the one node that follows the configuration (`Reconcile`), routes each watch to the targets it is in force at (`Observe(plan, admits)`), and owns the substrate `Build` created. |
| `SnmpScope.cs` | `SnmpScope : IReadOnlyList<ISnmpTargetNode>` — enumerable, `env["core-1"]`, `env.Scopes["dc-a"]`, and `Where` returning a scope so every verb survives narrowing. `Where` **prunes** rather than flattening, keeping the stamps and the intermediate policy, and shares the nodes so narrowing never doubles a poll rate. `SnmpTargetNode` is the tier that owns one channel for all its variables. |
| `SnmpVariableSet.cs` | A device's variables at one instant: a dictionary by OID or by name, narrowed by `Subtree`, compared by `Diff`. Immutable — a snapshot that can be edited is not one. |
| `SnmpSnapshot.cs` | `SnapshotAsync` / `ReadAsync` — extensions on the *interface*: a set on a channel or a target, one set per target on a scope (the scope's merged walk grouped by the target stamp). |

### Names

| File | What it is |
|---|---|
| `Mib.cs` | `MibNode` — the RFC 2578/2580 data model. |
| `SmiVocabulary.cs` | What an SMI declaration says (`MibNodeKind`, `SmiAccess`, `SmiNamedNumber`) and what went wrong reading one (`SmiDiagnostic`). Free of the runtime model, because `Fathom.Mib.Generator` compiles it too. |
| `SnmpMib.cs` | Name → position and position → name. A **sorted array plus a `FrozenDictionary`**, not a trie: one ordering answers exact lookup, longest-prefix, and subtree. |
| `MibNavigation.cs` | `MibSubtree` (the OID axis as a collection: enumerate, index, children, narrow) and `MibModule` (provider → module → node). |
| `MibIndex.cs` | The TSV corpus reader — the fast path. 7036 standard nodes ship embedded. |
| `SmiParser.cs`, `SmiImporter.cs`, `MibImportResult.cs` | Real `.mib` parsing, so a vendor module is a file you drop next to the deployment. Anchors resolve against the corpus. The parser is compiled into the generator as well, so the same module reads the same way at build time. |
| `SnmpNaming.cs` | `WithNames` — resolving a bare string on the way down, so `env.GetAsync("sysDescr.0")` is not an empty OID. |
| `MibServiceCollectionExtensions.cs` | `AddSnmpMib`, `AddMibDirectory`, `AddMibModuleFile`, `AddMibModule` — each writing the one graph. |
| `SnmpTable.cs` | `SnmpRow`, `SnmpTable`, `IMibRowBound<TRow>`, `TableAsync` / `TableAsync<TRow>` — a walk shaped into rows by the MIB. |
| `V3SnmpChannel.cs`, `V3Notifications.cs` | SNMPv3: engine discovery, authentication, privacy, resync, and the USM engine cache. |

### Configuration and DI

| File | What it is |
|---|---|
| `OptionsSection.cs` | `[OptionsSection(key, cardinality, Order)]` — **the one declaration** a configurable component makes. |
| `FathomConfiguration.cs` | The graph: the root's sections, plus `SnmpEnvironmentOptions`, `SnmpMibOptions`, `SnmpScopeOptions`, `SnmpTargetOptions`, `SnmpChannelOptions`, `SnmpVariableOptions`, `SnmpChannelProfileOptions`, `SnmpWatchOptions` (policies in `SnmpPolicy.cs`, sinks in `SnmpSinkOptions.cs`). |
| `SnmpEnvironmentComposition.cs` | Graph → tree. Switches over the generated section enum with **no discard arm**, so a new section is `CS8509` until an arm names what composes it. |
| `FathomConfiguration.Binding.cs` | `Bind` / `Build` / `Targets`, and the pivot: `ToDictionary`, `ToJson`, `ToConfiguration(IDictionary)`, `Bind(IDictionary)`. **No key is written here** — section names are property names, bound by the framework's source-generated binder. |
| `SnmpOptionsValidation.cs` | The recursive graph validator. Written, not generated: scopes nest, and `[OptionsValidator]` refuses a circular type reference. Reports the path — `Fathom:Environments:lab:Scopes:dc-a:Scopes:rack-3:Targets`. |
| `ServiceCollectionExtensions.cs` | `AddSnmp`, `AddSnmpAgent`, `AddSnmpNotificationSender`, `AddSnmpChannelDecorator`. |
| `SnmpChannelFactory.cs` | `ISnmpChannelFactory` — several of everything in one container, minted per call over the one shared exchange. |
| `SnmpChannelDecorators.cs` | `SnmpChannelDecorator` (the `DelegatingHandler` shape), `AsReadOnly`, `WithinSubtree`, `SnmpRefusedException`. |
| `SnmpLogging.cs` | One decorator, applied at any depth — the payoff of uniform containment. Source-generated `LoggerMessage`; never drains the stream it counts. |

## Tests

| Project | What it holds |
|---|---|
| `Fathom.Asn.Tests` | BER round trips, OID root packing. |
| `Fathom.Wire.Tests` | Message round trips, secrets, RFC 3414 USM vectors, the v3 codec, credential stores. |
| `Fathom.Templates.Tests` | Zabbix and Prometheus documents, parsed back and asserted. |
| `Fathom.Store.Tests` | Every SMI type round-tripping through SQLite, retention, cancellation. |
| `Fathom.PowerShell.Tests` | The cmdlets in a real runspace — the context's keys as parameters, layering, completion, the tree piping into a read, runspace isolation, `-WhatIf`. |
| `Fathom.Core.Tests` | `CompositionTests` (the algebra), `VariableScopeTests`, `PollingTests`, `ClockProbeTests` (the fake clock's own behaviour, pinned), `ChannelTests`, `UdpExchangeTests`, `MibTests`, `LoggingTests`, `ConfigurationTests`, `CoverageCompletionTests`. |
