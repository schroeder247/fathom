One idea, applied all the way down: **a tree of containers, every node answering the same two
interfaces.** Commands travel down the tree and are refined by each node; data travels up as the merge of
the children's streams. The things an SDK like this usually has to write — a scheduler, a merger, a policy
resolver, a fan-out manager — fall out of that shape instead. The file-by-file source map is
[`docs/ARCHITECTURE.md`](https://github.com/schroeder247/fathom/blob/main/docs/ARCHITECTURE.md); this page is the map of the design, with the type
that holds each part. The docs teach the same model from the reader's side: [The model](https://schroeder247.github.io/fathom/articles/concepts/model.html)
and [Components](https://schroeder247.github.io/fathom/articles/concepts/components.html).

## The two interfaces

| Interface | Verbs | Who implements it |
| --- | --- | --- |
| `ISnmpQueryable` | `GetAsync(objects)`, `WalkAsync(root)` — a read now, at any depth | every node, every channel, a twin |
| `IFathomPollable` | `Watch(plan)` — a poll from now on, returning an `FathomMonitor` | every node |

`IFathomNode` is both, plus `Children`, `PollOverrides` and `Configuration` (the live section of the config the
node was composed from). The tiers are the same interface with a name for their place in the tree:

| Tier (`FathomTier`) | Type | Stamps on a sample |
| --- | --- | --- |
| Environment | `FathomEnvironment` (`IFathomEnvironment`): an address space, the `Mib`, `Watch` as a live merge; `FathomEnvironments` is the root over every environment, with `Reconcile`, `IdentifyAsync`, `ExploreAsync` | `Environment` |
| Scope | `FathomScope` (`IFathomScope`): a named group; `Where`, `this[name]`, `Scopes`, `Targets` | `Scope` |
| Target | `FathomTargetNode` (`IFathomTargetNode`): one device; `Target`, `Variables`, `Circuit` | `Target` |
| Branch | `SnmpVariableScope` (`ISnmpVariableScope`): a subtree a target pulls, with its cadence words; `Branch`, `Refine(plan)` | — |
| Channel | `ISnmpChannel` (`SnmpChannel`, `V3SnmpChannel`): the wire, `GetAsync`/`WalkAsync`/`SetAsync` | — |

## Commands travel down

A plan (`FathomPollPlan`: objects, `Interval`, `Stagger`, `Offset`) enters at the level you call.
Each node applies its own word (`plan.With(PollOverrides)`), hands each child its slot of the stagger
(`Offset`), and the branch refines the objects to what it covers. A target batches the branches due at one
cadence into one PDU per tick. There is no resolver holding a precedence table: the tree is the precedence
for reach, a watch's own cadence wins over the tree's, and a policy enforces over both.

## Data travels up

A node's stream is the merge of its children's (`FathomMonitor.Merge`), a `System.Threading.Channels`
channel per reader, each tier stamping only its own field on the way up (`StampedBy`). The depth you call at
is the blast radius: `environment.GetAsync(...)` reads every target; `environment.Targets["core-1"].GetAsync(...)`
reads one. A monitor is `IAsyncEnumerable<SnmpVariableSample>`, and so is the plane over it.

## The scheduler lives at every level

There is no scheduler. A poll (`FathomPoll`, internal) is a `PeriodicTimer` on the container's `TimeProvider`
at the refined interval, after the refined offset, reading the node's source each tick and writing the latest
sample per object (`FathomMonitor.Current` is true with no reader) and every reader's channel. Polling begins
with the host, never with the first consumer; a reader attaching later sees what arrives after it attached.

## The wire

`UdpSnmpExchange` is one socket set per container, dual-mode IPv6, demultiplexed by request id and source
address, bounded by `Exchange:InFlight`. Between it and a channel sits the target's resilience
(`ResilientSnmpExchange`, from `FathomResilience.For`): retransmit as the framework's retry (same PDU `request-id` —
same encoded bytes at v1/v2c, fresh outer `msgID` on built-in v3 retries per RFC 3412 §6.2), the breaker, the deadline, and the in-flight and rate limits shared per
target through one `FathomRateLimits`. The channel decodes once, on reception, with the MIB it was given, so
every decorator above it sees names.

A listener (`UdpSnmpListener`) and a receiver (`UdpSnmpNotificationReceiver`) sit on `SnmpSocketSet`: one
socket per address the host has when bound to the unspecified address, following `NetworkChange`, so a reply
leaves from the address the request arrived on. Every socket is prepared once (`SnmpSockets`).

## The config is one thing

`FathomConfig` is the graph; the fluent verbs, a file, a hashtable and the host's own
config all write it. `FathomEnvironmentComposition.Compose` walks it once into the tree, and again on
every change (`FathomEnvironments.Reconcile`): a target whose words did not change is the same node with its
poll untouched; one that changed or appeared is composed from its section; one that is gone is disposed. The
environment follows three sources through that one reconcile: the options monitor, `FathomDiscovery` (the
`Services:` section, hostnames, swept networks), and `SnmpMibSource` (the corpus and its directories).
Every node holds its own live section as `IFathomNode.Configuration`.

The graph has three layers under the root. `Environments` is the tree and answers *where a device is and
how it is reached*: an address space, its words cascading down until the nearest one wins, settled once by
`SnmpReach.Over`, and its `Variables` say what every device beneath pulls, adding up level by level
(`FathomPull.Settle`). `Watches` are subscriptions: named views of the one plane, narrowed by `Where`, feeding the
sinks they name; they poll nothing. `Policies` is enforcement: a condition and an effect, defined at the
root and assigned in the path; `FathomPolicies.Compile` settles each once when the config is read,
`FathomPolicies.InForce` orders the ones in force at a node root first, and `FathomPolicies.Apply` runs them over
the device the tree just settled, so the nearest assignment speaks last. One walk
(`FathomSettlement.Walk`, in the hosting layer) settles every device for the tree, the channel factory and a listing
alike, which is why they cannot disagree; the tree hands it what to make of each level.

## The host is the root

`FathomHost` is an `IHost` over the config, and an `IConfiguration` of it: `Environments`, `Plane`,
`Channels`, `Receivers`, `Agents`, `Senders`, `Mib`, `Status`, `Services`. An application with its own host
calls `AddFathom()` instead and gets the same graph as keyed services. A PowerShell runspace has exactly one host (`Get-FathomConfig` / `Set-FathomConfig`), edited in place by the noun
cmdlets (`Add-SnmpTarget`, `Set-FathomScope`, …) or by key path (`$config['key:path']`).

## Above the environment

`FathomDataPlane` is the integration point: one live leaf per watch the config declares, shared by every
consumer — a `Where(string)` and `Select(string)` in Dynamic LINQ, `Log(logger, rules)`, `Windows(width)`,
`Serve(...)` as one twin per target. Agents are the same interfaces from the other side: `SnmpAgent` answers
from a variable set, `SnmpTwin` is a served set that follows a stream, `VacmAgent` and
`SnmpNetworkCommunities` are decorators over `ISnmpAgent`.

## Telemetry at every layer

The data is the stream. What the SDK knows about itself is state that composes like the tree:
`FathomPollStatus` from a poll, folded by every monitor, answered by the plane and the host. The exporters
get the BCL's shapes: a meter and an activity source per package, named after it (`Fathom.Snmp.*`), the health check `fathom`,
the log categories `Fathom.{Kind}.{path}`.

## The layers

The tree sits on three layers that know nothing of it, as the typed `HttpClient` sits on one `SocketsHttpHandler`:

```mermaid
flowchart TB
    E["Fathom.Snmp.Environment: FathomHost, AddFathom, the tree, the plane, watches, policies, sinks"]
    H["Fathom.Snmp.Hosting: AddSnmp, the one configuration graph, keyed channels and clients"]
    C["Fathom.Snmp.Core: SnmpEngine, channels, decorators, the MIB, module clients, agents, notifications"]
    W["Fathom.Snmp.Wire: OIDs, values, varbinds, PDUs, targets, USM, the codecs"]
    A["Fathom.Snmp.Asn: zero-copy BER reader, writer, and length arithmetic"]
    E --> H --> C --> W --> A
```

| Layer | What it owns | Entry point |
| --- | --- | --- |
| Wire | values, no sockets | `SnmpTarget`, `Varbind` |
| Core | one `SnmpEngine` per process (sockets, engine ID, v3 peers, a pipeline per target); channels and module clients are cheap views of it | `new SnmpEngine().CreateChannel(target)` |
| Hosting | the config graph, composed into a keyed channel and client per declared device | `services.AddSnmp(...).AddClient<T>()` |
| Environment | the tree and everything that watches through it | `services.AddFathom(...)`, `FathomHost` |

Each assembly references only those below it, and `DesignConformanceTests.Each_layer_references_nothing_above_it`
holds that.

## Assemblies

| Assembly | Holds |
| --- | --- |
| `Fathom.Snmp.Asn` | BER, with `System.Formats.Asn1` as the tests' oracle |
| `Fathom.Snmp.Wire` | the messages, PDUs, values, targets, USM, TSM and the codecs: what the RFCs say, no shape |
| `Fathom.Snmp.Core` | the SNMP parts: `SnmpEngine`, the wire's substrate (UDP, TCP, TLS), channels and decorators, the corpus and the standard modules as types (`Fathom.Mibs`), module clients, agents, notifications |
| `Fathom.Snmp.Hosting` | `AddSnmp`: the config graph and its one settling walk, the channel factory, keyed channels and clients, discovery, hosted agents and receivers |
| `Fathom.Snmp.Environment` | `AddFathom` and `FathomHost`: the tree, monitors, the data plane, watches, policies, sinks, telemetry |
| `Fathom.Snmp.Configuration` | every source a config is read from: `AddYamlFile`, `AddFathomConfig` |
| `Fathom.Snmp.Configuration.Generator` | the source generator that folds every options section into the graph |
| `Fathom.Snmp.Mib.Generator` | the source generator that makes each `.mib` file in a project a C# class |
| `Fathom.Snmp.Mib.Runtime` | compiles MIB modules into typed, signed assemblies at run time (`Import-SnmpMib`) |
| `Fathom.Snmp.Templates` | `ZabbixTemplateExporter`, `ZabbixTemplateImporter`, `PrometheusTemplateExporter` |
| `Fathom.Snmp.Compute` | mergeable aggregates over a series (moments, correlation), vectorized with `TensorPrimitives` |
| `Fathom.Snmp.Analysis` | the `spikes` sink and `FathomAnomalies` over ML.NET (`AddFathomAnalysis`) |
| `Fathom.Snmp.Store` | the `store` sink over EF Core (`AddFathomStore`, `FathomSampleStore`) |
| `Fathom.Snmp.Secrets.AzureKeyVault` | the `azure-key-vault` secret store kind (`AddFathomAzureKeyVault`) |
| `Fathom.Snmp.Secrets.HashiCorpVault` | the `hashicorp-vault` secret store kind (`AddFathomHashiCorpVault`) |
| `Fathom.Snmp.Secrets.Aws` | the `aws-secrets-manager` secret store kind (`AddFathomAwsSecretsManager`) |
| `Fathom.Snmp.Secrets.System` | the operating system's secret store kinds: `dpapi`, `keychain`, `secret-service` (`AddFathomSystemSecrets`) |
| `Fathom.Snmp.AspNetCore` | `MapFathom`: the config, the tree and the plane over HTTP |
| `Fathom.Snmp.AgentX` | AgentX (RFC 2741): a master for snmpd's subagents, and a subagent of another master |
| `Fathom.Snmp.Dtls` | SNMP over DTLS (RFC 6353 §5), on BouncyCastle, kept out of the core |
| `Fathom.Snmp.Cli` | the `fathom` command |
| `Fathom.Snmp.PowerShell` | the module: `Set-FathomConfig`, `Get-SnmpValue`, `Invoke-SnmpWalk`, `Get-SnmpTable`, `Test-SnmpTarget`, `Export-SnmpTemplate`, ... |

## What falls out, and therefore must never be written

No scheduler, no merger, no policy resolver, no fan-out manager, no cache of the last value, no re-projection
after a config change. Each is a consequence of the tree; a hand-written one would be a second model of
the tree free to disagree with it.

## See also

[[Design Conventions]] · [[Roadmap]]
