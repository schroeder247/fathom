<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Architecture

One idea, applied all the way down: **a tree of containers, every node answering the same two
interfaces.** Commands travel down the tree and are refined by each node; data travels up as the merge of
the children's streams. The things an SDK like this usually has to write — a scheduler, a merger, a policy
resolver, a fan-out manager — fall out of that shape instead. The source map is
`docs/ARCHITECTURE.md` in the repository; this page is the map of the design, with the type that holds
each part.

## The two interfaces

| Interface | Verbs | Who implements it |
| --- | --- | --- |
| `ISnmpQueryable` | `GetAsync(objects)`, `WalkAsync(root)` — a read now, at any depth | every node, every channel, a twin |
| `IFathomPollable` | `Observe(plan)` — a poll from now on, returning an `FathomMonitor` | every node |

`IFathomNode` is both, plus `Children`, `PollOverrides` and `Configuration` (the live section of the configuration the
node was composed from). The tiers are the same interface with a name for their place in the tree:

| Tier (`FathomTier`) | Type | Stamps on a sample |
| --- | --- | --- |
| Environment | `FathomEnvironment` (`IFathomEnvironment`): an address space, the `Mib`, `Observe` as a live merge; `FathomEnvironments` is the root over every environment, with `Reconcile`, `IdentifyAsync`, `ExploreAsync` | `Environment` |
| Scope | `FathomScope` (`IFathomScope`): a named group; `Where`, `this[name]`, `Scopes`, `Targets` | `Scope` |
| Target | `FathomTargetNode` (`IFathomTargetNode`): one device; `Target`, `Variables`, `Circuit` | `Target` |
| Branch | `SnmpVariableScope` (`ISnmpVariableScope`): a subtree a target watches; `Branch`, `Refine(plan)` | — |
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
(`ResilientSnmpExchange`, from `FathomResilience.For`): retransmit as the framework's retry (the same bytes,
the same request id, RFC 3413 §3), the breaker, the deadline, and the in-flight and rate limits shared per
target through one `FathomRateLimits`. The channel decodes once, on reception, with the MIB it was given, so
every decorator above it sees names.

A listener (`UdpSnmpListener`) and a receiver (`UdpSnmpNotificationReceiver`) sit on `SnmpSocketSet`: one
socket per address the host has when bound to the unspecified address, following `NetworkChange`, so a reply
leaves from the address the request arrived on. Every socket is prepared once (`SnmpSockets`).

## The configuration is one thing

`FathomConfiguration` is the graph; the fluent verbs, a file, a hashtable and the host's own
configuration all write it. `FathomEnvironmentComposition.Compose` walks it once into the tree, and again on
every change (`FathomEnvironments.Reconcile`): a target whose words did not change is the same node with its
poll untouched; one that changed or appeared is composed from its section; one that is gone is disposed. The
environment follows three sources through that one reconcile: the options monitor, `FathomDiscovery` (the
`Services:` section, hostnames, swept networks), and `SnmpMibSource` (the corpus and its directories).
Every node holds its own live section as `IFathomNode.Configuration`.

The graph has three layers under the root. `Environments` is the tree and answers *where a device is and
how it is reached*: an address space, its words cascading down until the nearest one wins, settled once by
`SnmpReach.Over`. `Watches` is the ask: a data collection rule, in force wherever it is assigned or its
`Where` selects, its own cadence winning. `Policies` is enforcement: a condition and an effect, defined at the
root and assigned in the path; `FathomPolicies.Compile` settles each once when the configuration is read,
`FathomPolicies.InForce` orders the ones in force at a node root first, and `FathomPolicies.Apply` runs them over
the device the tree just settled, so the nearest assignment speaks last. One walk
(`FathomEnvironmentComposition.Walk`) settles every device for the tree and for a listing alike, which is why the
two cannot disagree.

## The context is the root

`FathomContext` is an `IHost` over the configuration, and an `IConfiguration` of it: `Environments`, `Plane`,
`Channels`, `Receivers`, `Agents`, `Senders`, `Mib`, `Status`, `Services`. An application with its own host
calls `AddFathom()` instead and gets the same graph as keyed services. A PowerShell runspace has exactly one
context (`Set-FathomContext`), whose dynamic parameters are the configuration's keys.

## Above the environment

`FathomDataPlane` is the integration point: one live leaf per watch the configuration declares, shared by every
consumer — a `Where(string)` and `Select(string)` in Dynamic LINQ, `Log(logger, rules)`, `Windows(width)`,
`Serve(...)` as one twin per target. Agents are the same interfaces from the other side: `SnmpAgent` answers
from a variable set, `SnmpTwin` is a served set that follows a stream, `VacmAgent` and
`SnmpNetworkCommunities` are decorators over `ISnmpAgent`.

## Telemetry at every layer

The data is the stream. What the SDK knows about itself is state that composes like the tree:
`FathomPollStatus` from a poll, folded by every monitor, answered by the plane and the context. The exporters
get the BCL's shapes: the meter `Fathom.Snmp.Core`, the activity source `Fathom.Snmp.Core`, the health check `fathom`,
the log categories `Fathom.{Kind}.{path}`.

## Assemblies

| Assembly | Holds |
| --- | --- |
| `Fathom.Snmp.Asn` | BER, with `System.Formats.Asn1` as the tests' oracle |
| `Fathom.Snmp.Wire` | the messages, PDUs, values, targets, USM and the codec: what the RFCs say, no shape |
| `Fathom.Snmp.Core` | the tree, the wire's substrate, the configuration, discovery, the corpus, agents, notifications, telemetry; the standard modules as types (`Fathom.Mibs`) |
| `Fathom.Snmp.Mib.Generator` | the source generator that fills a `[MibModule("X")]` class from a `.mib` file |
| `Fathom.Snmp.Templates` | `ZabbixTemplateExporter`, `ZabbixTemplateImporter`, `PrometheusTemplateExporter` |
| `Fathom.Snmp.Analysis` | the `spikes` sink and `FathomAnomalies` over ML.NET (`AddFathomAnalysis`) |
| `Fathom.Snmp.Store` | the `store` sink over EF Core (`AddFathomStore`, `FathomSampleStore`) |
| `Fathom.Snmp.AspNetCore` | `MapFathom`: the configuration, the tree and the plane over HTTP |
| `Fathom.Snmp.Cli` | the `fathom` command |
| `Fathom.Snmp.PowerShell` | the module: `Set-FathomContext`, `Get-SnmpValue`, `Invoke-SnmpWalk`, `Get-SnmpTable`, `Test-SnmpTarget`, `Export-SnmpTemplate`, ... |
| `Fathom.Snmp.Configuration.Generator` | the source generator that folds every `[OptionsSection]` type into the graph |

## What falls out, and therefore must never be written

No scheduler, no merger, no policy resolver, no fan-out manager, no cache of the last value, no re-projection
after a configuration change. Each is a consequence of the tree; a hand-written one would be a second model of
the tree free to disagree with it. The full argument is
`docs/PHILOSOPHY-APPLIED.md`.
