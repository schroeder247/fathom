# Fathom — the source map

What each file is, and why it exists: this page says where the shape lives.

```
Fathom.Snmp.Asn                     BER, zero-copy over spans
Fathom.Snmp.Wire                    the SNMP model: OIDs, values, PDUs, codecs (v1/v2c and v3), targets, USM
Fathom.Snmp.Core                    the SNMP parts: the engine, channels, MIBs, agent and notification applications, resilience
Fathom.Snmp.Hosting                 what a process that talks to devices stands on: the options graph, its one walk, AddSnmp, keyed clients
Fathom.Snmp.Environment             the behaviour on top: the tree, the plane, watches, policies, sinks, AddFathom
Fathom.Snmp.Configuration.Generator [OptionsSection] types -> the graph's enum; FA1001/FA1002 (build-time only)
Fathom.Snmp.Mib.Generator           .mib modules -> typed row records + enums (build-time only; shares SmiParser; ships inside Fathom.Snmp.Core)

Fathom.Snmp.Configuration           every source a configuration file is read from: YAML (JSON-compliant), and the one stack every face reads a file with
Fathom.Snmp.Templates               export what a device implements: Zabbix, Prometheus
Fathom.Snmp.Store                   history as a pipeline stage (EF Core)
Fathom.Snmp.Analysis                spikes and change points over the plane (ML.NET), and the `spikes` sink
Fathom.Snmp.AgentX                  AgentX master and subagent (RFC 2741) and AGENTX-MIB (RFC 2742)
Fathom.Snmp.Compute                 aggregates over sample streams
Fathom.Snmp.Dtls                    SNMPv3 over DTLS 1.2 (RFC 6353 §5, RFC 6347) on BouncyCastle
Fathom.Snmp.Mib.Runtime             runtime .mib compiler and collectible assembly loader
Fathom.Snmp.Secrets.AzureKeyVault   the `azure-key-vault` secret store kind, over Microsoft's configuration provider
Fathom.Snmp.Secrets.HashiCorpVault  the `hashicorp-vault` secret store kind, over VaultSharp and the KV version 2 engine
Fathom.Snmp.Secrets.Aws             the `aws-secrets-manager` secret store kind, over Amazon's SDK
Fathom.Snmp.Secrets.System          the `dpapi`, `keychain` and `secret-service` kinds, over DPAPI, macOS's Security framework and libsecret, and writing them
Fathom.Snmp.AspNetCore              `MapFathom()`: the control plane and the data plane as minimal API endpoints
Fathom.Snmp.PowerShell              the shell surface — the cmdlets, over the session's one config (a FathomHost: a host over a configuration manager)
Fathom.Snmp.Cli                     the `fathom` command line: task-named commands (get, walk, table, set, …) that mirror the cmdlets
```

The projects below the gap are tiers *over* the SDK, not parts of it: each is a thing you do **with** Fathom,
and keeping them separate is what keeps a YAML serializer, EF Core and the PowerShell contract out of the
core's dependency graph.

Dependencies point one way: `Environment -> Hosting -> Core -> Wire -> Asn`. Nothing points back.

## Fathom.Snmp.Asn — the encoding

| File | What it is |
|---|---|
| `Asn.cs` | Tags, classes, the identifier octet. The vocabulary of X.690. |
| `BerReader.cs` | A forward reader over `ReadOnlySpan<byte>`. Allocates nothing; a value is a slice of the datagram. |
| `BerWriter.cs` | The writer, over `IBufferWriter<byte>`. |
| `BerLength.cs` | How long a thing will be once encoded — so a PDU is sized before it is written, not grown while it is. |

## Fathom.Snmp.Wire — the protocol

| File | What it is |
|---|---|
| `Snmp.cs` | `Oid` (arcs, vectorized compare, `StartsWith`/`Suffix`/`Concat`), `SnmpValue`, `Varbind`, `Pdu`, `SnmpMessage`, `SmiType`. |
| `Smi.cs` | The SMI numeric types (`Integer32`, `Gauge32`, `Counter32/64`, `TimeTicks`), each `IParsable`/`ISpanFormattable`. |
| `Codec.cs` | `ISnmpCodec` and `BerSnmpCodec` — message ⇄ bytes, plus the request-id peek the receive loop uses. |
| `Target.cs` | `SnmpTarget`, `FathomStreamPolicy`, `UsmUser`. What is being asked, and how. |
| `SecretProtection.cs` | `ProtectedSecret` — sealed at construction, renders as `***`, plaintext only behind `Reveal()`. |
| `FathomSecrets.cs`, `UsmCrypto.cs` | USM keys, localization, auth/priv. |
| `SnmpException.cs` | The exception family every caller filters on: `SnmpUnreachableException`, `SnmpOverloadedException`, `SnmpErrorException`, `SnmpProtocolException`. |
| `SnmpText.cs`, `DisplayHint.cs` | RFC 2579 DISPLAY-HINT rendering. |
| `SnmpAddress.cs`, `TrapV1Translation.cs`, `SnmpNotificationPreamble.cs` | Endpoint description, and RFC 3584 v1→v2c trap translation (the preamble OIDs are internal; their public name is `Fathom.SnmpNotifications`). |

## Fathom.Snmp.Core, Hosting and Environment — the parts, the graph and the tree

Three assemblies, one namespace (`Fathom`), fenced by `DesignConformanceTests.Each_layer_references_nothing_above_it`:
`Fathom.Snmp.Core` holds the SNMP parts (channels, engine, MIBs, agent and notification applications, resilience);
`Fathom.Snmp.Hosting` is what a process that talks to devices stands on (the options graph and its one settling walk, the
channel factory, keyed channels and clients, `AddSnmp`); `Fathom.Snmp.Environment` is the behaviour (the tree, the plane,
watches, sinks, `AddFathom`). An assembly references none above its own, so a part cannot name the graph and the graph
cannot name the tree. The source map below lists all three; a `Hosting/` path is under `src/Fathom.Snmp.Hosting/`.

### The shape

| File | What it is |
|---|---|
| `Composite.cs` | `ISnmpQueryable`, `IFathomPollable`, `IFathomNode`. **The whole architecture is these three.** Every tier answers them identically. |
| `Model.cs` | `SnmpObjectReference` (OID-first, name as label; coverage measured in **arcs**), `SnmpVariableSample`, `FathomTier`. |
| `FathomPollPlan.cs` | The plan travelling down, and `FathomPollOverrides` (`Interval`, `Stagger` — the wire words are the channel's, settled once by `SnmpReach`). `With` **is** the tree's precedence; `IntervalFixed` is the watch's own cadence, which the tree does not override; `Enforce` is a policy's, over both. |
| `FathomMonitor.cs` | The monitor coming up. `Empty` is the identity, `Merge` is associative and flattening; a container's monitor *is* the merge of its children's. |
| `FathomContainer.cs` | Any interior node. Every method is refine → delegate → merge; `Slot` divides a stagger width among children. |
| `SnmpVariableScope.cs` | A branch of the OID tree with its own policy. Filtering is **subset**, not match-or-bail. |

### The wire beneath it

| File | What it is |
|---|---|
| `ISnmpChannel.cs` | `ISnmpChannel` (a channel is an `ISnmpQueryable` like every tier above it) and `ISnmpExchange` — the protocol boundary, where one PDU becomes one round trip. |
| `SnmpChannel.cs` | Encode, exchange, yield each varbind as a sample. Owns protocol decisions only: which PDU a verb becomes, the three ways a walk ends, and that an error status is the agent's answer rather than a transport failure. |
| `UdpSnmpExchange.cs` | **One socket set, many conversations.** Correlated by request id *and* source address; the in-flight bound is a `ConcurrencyLimiter` that refuses as `SnmpOverloadedException`; ephemeral binds never share a port. |
| `FathomPoll.cs` | **A node polling on its own heartbeat** — internal, started by a node inside `Watch`: a `PeriodicTimer` after the plan's offset, one read per tick (never overlapping), `.Current` kept by the poll, a `DropOldest` buffer per reader. No scheduler outside the tree. |

### The scope — the composite as a collection

| File | What it is |
|---|---|
| `Composite.cs` (tiers) | `IFathomScope : IFathomNode, IReadOnlyList<IFathomTargetNode>`, `IFathomTargetNode` (with `Variables`, a `SnmpVariableScopeCollection` indexed by what a branch covers), `ISnmpVariableScope`, `IFathomEnvironment` — the structural contracts beside the behavioural pair, top to leaf. |
| `FathomTierDecorators.cs` | `FathomDecoratedScope` and its target and environment faces — one node decoration applied to a scope and to everything navigated to beneath it; what `Logged`/`WithNames` return for a tier. |
| `FathomDataPlane.cs` | **The integration point.** `FathomDataPlane` over one observation (the `watches` section's, registered by `AddFathom`; or any node's, or several merged): the stream every consumer shares, `Current`, `Windows`, `Where(string)` (a Dynamic LINQ predicate, parsed once here for every presentation layer), `Leaves`, `Readers`; disposing ends the poll. |
| `SnmpVariableSampleStreams.cs` | `Paced(clock)` — a replay at its recorded gaps, on an injected clock. `Windows(width)` over any sample stream — cut by the samples' own `At`, one window of lateness tolerated, delivered when the stream has moved a window past. No Ix, no Rx, no timer. |
| `SnmpVariableSampleBatch.cs` | target × oid × one window: `Start`/`End`, `Targets`, `Latest`, `For(target)` → `SnmpVariableSet` (so `Diff` compares windows), `Subtree`. |
| `FathomConfigExtensions.cs` | The config, written in C#: a property-based root (`Environments`, `Watches`, `Policies`, …), `Add(name, configure)` on a section, nouns that descend (`Scope`, `Target`, `Variable`), verbs that are their keys prefixed `With` (`WithInterval`, `WithTimeout`, `WithCommunity`…), `Assign`/`Exempt`/`Watch` for assignments, `Where` for a condition. |
| `FathomHost.cs` | **The absolute root: the access point.** `From(options | section | dictionary)`: the config realised in a container of its own — `Environments` (the tree), `Environment(name)`, `Plane`, `Channels`, `Receivers`, `Agents`, `Senders`, `Mib`, `ToDictionary()`. |
| `Hosting/FathomLogKind.cs`, `Hosting/FathomPredicates.cs`, `FathomLogTap.cs` | `FathomLogKind` (the category grammar `Fathom.{Kind}.{path}`), `FathomLogRule` (a predicate, a level, a message; `Parse` from text) and `FathomPredicates` (text to predicate, once, for the plane, the policies and the rules); `FathomLogTap` (rules as a sink). |
| `FathomLoggingFilters.cs` | The config's `Logging` blocks as `LoggerFilterRule`s on the categories under each node's path — `IConfigureOptions<LoggerFilterOptions>`, registered by `AddFathom`. |
| `SnmpTwin.cs` | **A sink that answers as a device would.** `IFathomSampleSink` + `ISnmpChannel`: the latest sample per object; `GetAsync`/`WalkAsync`/`SetAsync` over that state; `From(set)` seeds a captured device. The proxy, the simulator and an in-tree replay are three feeds of it. |
| `SnmpServedTwins.cs` | A stream served: one twin per target, bound on first mention, fed while the stream runs; `EndPoints[name]`. What `Serve` on a stream or the plane returns. |
| `FathomSinks.cs` | `WriteAsync(sink, stream)` — push a whole stream into any sink. |
| `MibChannel.cs` | **The MIB at the channel.** `WithMib(mib)` — names in, names and definitions out; the factory's innermost decoration on every channel, so a sample is deserialized once, on reception. `Deserialized(mib)` is the same for one sample. |
| `FathomEnvironment.cs` | `FathomEnvironment : FathomScope` — one address space, stamping `Environment`; and `FathomEnvironments : FathomScope`, **the root**: every environment as one scope, what `Build` returns and DI hands out (also as `FathomScope`, `IFathomNode`, `ISnmpQueryable`), the one node that follows the config (`Reconcile`), routes each watch to the targets it is in force at (`Watch(plan, admits)`), and owns the substrate `Build` created. |
| `FathomScope.cs` | `FathomScope : IReadOnlyList<IFathomTargetNode>` — enumerable, `env["core-1"]`, `env.Scopes["dc-a"]`, and `Where` returning a scope so every verb survives narrowing. `Where` **prunes** rather than flattening, keeping the stamps and the intermediate policy, and shares the nodes so narrowing never doubles a poll rate. `FathomTargetNode` is the tier that owns one channel for all its variables. |
| `SnmpVariableSet.cs` | A device's variables at one instant: a dictionary by OID or by name, narrowed by `Subtree`, compared by `Diff`. Immutable — a snapshot that can be edited is not one. |
| `SnmpSnapshot.cs` | `GetSubtreeAsync` / `GetVariablesAsync` — extensions on the *interface*: a set on a channel or a target, one set per target on a scope (the scope's merged walk grouped by the target stamp). |

### Names

| File | What it is |
|---|---|
| `Mib.cs` | `MibNode` — the RFC 2578/2580 data model. |
| `SmiVocabulary.cs` | What an SMI declaration says (`MibNodeKind`, `SmiAccess`, `SmiNamedNumber`) and what went wrong reading one (`SmiDiagnostic`). Free of the runtime model, because `Fathom.Snmp.Mib.Generator` compiles it too. |
| `SnmpMib.cs` | Name → position and position → name. A **sorted array plus a `FrozenDictionary`**, not a trie: one ordering answers exact lookup, longest-prefix, and subtree. |
| `MibNavigation.cs` | `MibSubtree` (the OID axis as a collection: enumerate, index, children, narrow) and `MibModule` (provider → module → node). |
| `MibIndex.cs` | The TSV corpus reader — the fast path. Over 7,000 standard nodes ship embedded. |
| `SmiParser.cs`, `SmiImporter.cs`, `MibImportResult.cs` | Real `.mib` parsing, so a vendor module is a file you drop next to the deployment. Anchors resolve against the corpus. The parser is compiled into the generator as well, so the same module reads the same way at build time. |
| `SnmpNaming.cs` | `WithNames` — resolving a bare string on the way down, so `env.GetAsync("sysDescr.0")` is not an empty OID. |
| `Hosting/MibServiceCollectionExtensions.cs` | `AddSnmpMib`, `AddMibDirectory`, `AddMibModuleFile`, `AddMibModule` — each writing the one graph. |
| `SnmpTable.cs` | `SnmpRow`, `SnmpTable`, `IMibRowBound<TRow>`, `GetTableAsync` / `GetTableAsync<TRow>` — a walk shaped into rows by the MIB. |
| `V3SnmpChannel.cs`, `V3Notifications.cs` | SNMPv3: engine discovery, authentication, privacy, resync, and the USM engine cache. |

### Configuration and DI

| File | What it is |
|---|---|
| `OptionsSection.cs` | `[OptionsSection(key, cardinality, Order)]` — **the one declaration** a configurable component makes. |
| `Hosting/FathomConfig.cs` | The graph: the root's sections, plus `FathomEnvironmentOptions`, `SnmpMibOptions`, `FathomScopeOptions`, `SnmpTargetOptions`, `SnmpChannelOptions`, `SnmpVariableOptions`, `FathomWatchOptions` (policies in `FathomPolicy.cs`, sinks in `FathomSinkOptions.cs`). |
| `Hosting/FathomSettlement.cs` | **The one walk.** Every row settled — reach cascaded, policies applied, identity checked, pulls decided — and handed to whatever the caller makes of it: the factory's declared target, a listing, the validator, the tree. Builds no node. |
| `FathomEnvironmentComposition.cs` | Graph → tree, over the settlement's walk. Switches over the generated section enum with **no discard arm**, so a new section is `CS8509` until an arm names what composes it. |
| `Hosting/FathomConfig.Binding.cs`, `FathomEnvironments.Build.cs` | `Bind` / `Declared` / `Settled`, `Build` (the tree, so it sits above), and the pivot: `ToDictionary`, `ToJson`, `ToConfiguration(IDictionary)`, `Bind(IDictionary)`. **No key is written here** — section names are property names, bound by the framework's source-generated binder. |
| `Hosting/FathomOptionsValidation.cs` | The recursive graph validator. Written, not generated: scopes nest, and `[OptionsValidator]` refuses a circular type reference. Reports the path — `Fathom:Environments:lab:Scopes:dc-a:Scopes:rack-3:Targets`. |
| `Hosting/SnmpServiceCollectionExtensions.cs` | `AddSnmp` and the `AddSnmp*` verbs (`AddSnmpTarget`, `AddSnmpClient`, `AddSnmpAgent`, `AddSnmpNotificationReceiver`, `AddSnmpNotificationSender`, `AddSnmpChannelDecorator`): the devices, without the tree. |
| `FathomServiceCollectionExtensions.cs` | `AddFathom`: `AddSnmp` plus the tree, the plane, the sinks, the health check and the tree's hosted half. |
| `Hosting/SnmpChannelFactory.cs` | `ISnmpChannelFactory` — several of everything in one container, minted per call over the one shared exchange. |
| `ISnmpWritable.cs` | `SetAsync(bindings)`: the write every level has, beside `ISnmpQueryable`'s reads. |
| `SnmpChannelDecorators.cs` | `SnmpChannelDecorator` (the `DelegatingHandler` shape), `AsReadOnly`, `WithinSubtree`, `SnmpRefusedException`. |
| `FathomLogging.cs` | One decorator, applied at any depth — the payoff of uniform containment. Source-generated `LoggerMessage`; never drains the stream it counts. |

## Tests

| Project | What it holds |
|---|---|
| `Fathom.Snmp.AgentX.Tests` | AgentX wire codec, master/subagent dispatch, `AGENTX-MIB` and staged SET transactions. |
| `Fathom.Snmp.Analysis.Tests` | Spike and change-point detection sink tests. |
| `Fathom.Snmp.Asn.Tests` | BER round trips, OID root packing. |
| `Fathom.Snmp.AspNetCore.Tests` | `MapFathom()` HTTP endpoints, redaction, and auth behavior. |
| `Fathom.Snmp.Cli.Tests` | CLI verbs (`get`, `walk`, `table`, `set`, `trap`, `probe`, `describe`, `resolve`, `identify`, `watch`, `template`, `compare`, `record`, `serve`, `config`, `secret`, `mib`, `completion`), output formats, exit codes. |
| `Fathom.Snmp.Compute.Tests` | Aggregates over sample streams. |
| `Fathom.Snmp.Configuration.Generator.Tests` | Options-graph source generator and FA1001/FA1002 analyzers. |
| `Fathom.Snmp.Configuration.Tests` | YAML reader, layering, and strict config binding. |
| `Fathom.Snmp.Dtls.Tests` | DTLS 1.2 loopback sessions, cookie exchange, certificate mapping, notifications. |
| `Fathom.Snmp.Integration.Tests` | In-process contract tests and an opt-in lab with Net-SNMP 5.9.x, AgentX in both directions, Zabbix 7.4, Prometheus `snmp_exporter` and Vault. |
| `Fathom.Snmp.Mib.Runtime.Tests` | Runtime MIB compilation, signing, caching, and collectible loading. |
| `Fathom.Snmp.Wire.Tests` | Message round trips, secrets, RFC 3414 USM vectors, the v3 codec, credential stores. |
| `Fathom.Snmp.Templates.Tests` | Zabbix and Prometheus documents, parsed back and asserted. |
| `Fathom.Snmp.Secrets.AzureKeyVault.Tests` | The `azure-key-vault` store over the vault's REST protocol: what is fetched, what a refusal says. |
| `Fathom.Snmp.Secrets.HashiCorpVault.Tests` | The `hashicorp-vault` store over Vault's HTTP API: fields, mount, namespace, sign-in. The lab repeats it against a real Vault. |
| `Fathom.Snmp.Secrets.Aws.Tests` | The `aws-secrets-manager` store over the service's own protocol: keys, prefix, region, what a refusal says. |
| `Fathom.Snmp.Secrets.System.Tests` | The operating system's store, the real one of whichever system runs them: saving, reading, listing, removing, and what another user or program could try. |
| `Fathom.Snmp.Store.Tests` | Every SMI type round-tripping through SQLite, retention, cancellation. |
| `Fathom.Snmp.PowerShell.Tests` | The cmdlets in a real runspace — the host's keys as parameters, layering, completion, the tree piping into a read, runspace isolation, `-WhatIf`. |
| `Fathom.Snmp.Core.Tests` | `CompositionTests` (the algebra), `VariableScopeTests`, `PollingTests`, `ClockProbeTests` (the fake clock's own behaviour, pinned), `ChannelTests`, `UdpExchangeTests`, `MibTests`, `LoggingTests`, `ConfigurationTests`, `CoverageCompletionTests`. |
