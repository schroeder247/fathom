<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Fathom Server — a design proposal

*2026-11-29. A proposal, not a description: nothing here is built yet beyond the first pieces of `Fathom.Snmp.Compute` (§8).
It is drawn from six research passes — the current state of Zabbix, LibreNMS, Checkmk, OpenNMS, PRTG and the Prometheus
stack; long-term time-series storage from .NET; distributed evaluation, rules, ASP.NET Core, Blazor and PowerShell
hosting; the in-process primitives of .NET 10; the compute tier, MPI included; and high availability with Orleans 10 —
and from a spike of the in-process console. The sources are listed at the end; a claim the research could not confirm
against current documentation, or an estimate, is marked †. Checked again on 2026-11-30 against each vendor's current
documentation, source and package feed, and corrected where it was wrong (§18); then reviewed the same day by an
independent architecture critique, whose findings were checked against the SDK's own code and records before they were
taken. Where the proposal contradicted itself, PHILOSOPHY-APPLIED or the SDK as built, it now says what holds; what the
review left for the maintainer to decide is in §17; §19 lists what the review changed.*

## 1. What it is, and the rules it follows

A monitoring server — polling at scale, problems and notifications, long-term history, analytics, an API, an operator
UI — built **from the SDK, not beside it**, and the same program whether it runs on one machine or forty. The server is
a host: `Program.cs` composes the same `AddFathom` graph the SDK's own samples compose, adds a handful of packages that
each own one concern, and maps the result onto HTTP, Blazor and PowerShell. Nothing the server does is a second
implementation of something the SDK does.

The rule of `PHILOSOPHY-APPLIED.md` is the server's rule too, one level up:

- **The SDK's shapes are the server's shapes.** A target is a node of the tree; history is a sink; a rule is a
  predicate over the stream; a problem is state folded from it; an aggregate is a value that adds; the UI and the shell
  read the same `IAsyncEnumerable`.
- **The BCL and Microsoft's packages first, at their fastest.** `TensorPrimitives` for the aggregates' kernels,
  channels for fan-out, Orleans for distribution, EF Core and Npgsql for storage, Microsoft.Extensions.
  Resilience for retries, ASP.NET Core minimal APIs and OpenAPI, Blazor and Fluent UI, the PowerShell SDK, Aspire for
  composition. A hand-roll needs the reason at the site, as everywhere else.
- **One code path from one node to a cluster.** A single machine is a cluster of one: the same grains, the same
  providers, the same `Program.cs`; only configuration says how many there are (§10). That claim covers what the
  cluster shares. What lives in one process -- the tree, the data plane, a console's context -- is one node's, and
  every path that crosses nodes (configuration, live views, browsing the estate) is designed in §11, not assumed.
- **Keys are durable; identities are not.** The SDK's identity of a device is its environment, address and credential
  (PHILOSOPHY-APPLIED §5.9aa), so rotating an SNMPv3 key makes a new device. Nothing durable is keyed by it: a target
  has a stable id from the inventory, a series a durable id from the store, and the tenant is in every key (§6, §9).
- **Operations and calculation are different kinds of work.** Orleans owns *operational* work — which node polls a
  target, where its state lives, what survives a failure. *Calculation* runs where its data is — on the node that
  polls it, in the target's grain, in the store, or fanned out — behind one evaluation API (§8).
- **`Snmp` names what SNMP defines; `Fathom` names the rest.** A target, a value, a varbind, a poll on the wire and a
  trap keep the `Snmp` prefix; the server's own concepts — compute, rules, problems, alerts, the cluster — are
  `Fathom*`, and none of them is called a *notification*, which in SNMP is a trap or an inform (RFC 3416).
- **One configuration, every source.** The server reads the same `Fathom` section the SDK does (CONVENTIONS §2b): its
  own words are sections of the same graph, so one `fathom.yaml` configures a node, SDK and server together, and every
  key layers from the sources .NET layers — a file, the container's environment (`Fathom__Silo__Role=collector`), a
  mounted secret, the command line — with the framework's precedence. Libraries it hosts keep their own sections
  (`Orleans:`, `ConnectionStrings:`).
- **Every face is the same components, and the shell runs inside.** The Blazor page and the REST endpoint resolve the
  same interfaces from the same container, and the CLI is a client of that API; a PowerShell console on the server is a
  runspace in the server's own process, acting on its live tree, plane, problems and configuration — not a REST facade
  over copies (§13).

## 2. Where Fathom stands against the products

### What Fathom already does better

1. **The wire.** One dual-stack socket set for every target, replies matched by request id *and* source address, the
   branches due together sent in one PDU, GETBULK by default, a token bucket and an in-flight limit per target.
   LibreNMS shells out to net-snmp by default (an in-process PHP backend arrived, opt-in, in 26.11); Checkmk Community
   runs net-snmp commands, though its commercial editions poll in-process ("Inline"); Zabbix runs only its `get[]` and
   `walk[]` items asynchronously -- plain OID items stay synchronous, still in 8.0. One caution on the dual-stack
   socket: macOS hands an IPv6 socket an ephemeral port without checking IPv4 sockets, so the exchange's port could
   collide with an agent's and lose its replies; on macOS the IPv4 allocator now chooses it (`SnmpSockets.BindEphemeral`).
2. **MIB-native types.** SMI parsed at run time (LibreNMS's corpus imports -- some 4,900 files, 4,835 modules when
   counted; `MibCorpusTests` asserts only that over 20,000 nodes load, and skips without the corpus), generated row
   types and enums, and
   counter rates that tell a wrap from a reboot by `sysUpTime` and `ifCounterDiscontinuityTime` — which Prometheus's
   `rate()` cannot, treating every decrease as a reset.
3. **Live hierarchical configuration.** A changed policy, cadence or target recomposes only the nodes it touches,
   without restarting a reader, and every setting says where its value came from. LibreNMS's dispatcher applies its
   settings only on a service restart, and OpenNMS's Enlinkd restarts its daemon to take a change.
4. **An embeddable stream.** One poll serves any number of consumers; a twin answers SNMP for a fragile agent; recorded
   history replays as a simulated agent; the poller emits its own metrics and traces.
5. **A migration path.** Templates derived from a walk import into a real Zabbix 7.4 and into Prometheus (the lab
   tests both), so a Fathom server can run beside the NMS it replaces. Zabbix 8.0 LTS shipped on 2026-11-05; the lab
   has not yet been run against it.

### What a credible NMS server still needs

| # | Gap | What the leaders do | The Fathom answer |
| --- | --- | --- | --- |
| 1 | **A stateful problem engine** | open, acknowledge, resolve; hysteresis and `for` periods (Zabbix recovery expressions, PromQL `for`); `nodata()`/`absent()` | a typed rule record -- a selector bound once per series, a typed condition, a keyed state machine on `TimeProvider` -- and silence as a state, timed in the core (§7) |
| 2 | **Suppression** | dependencies, maintenance, inhibition (Zabbix, LibreNMS, Alertmanager) | maintenance as a policy whose effect suppresses problems while collection goes on, with a schedule and an audit trail; parents from a stored, last-known-good topology oriented from the poller, or a manual parent as a policy (§7) |
| 3 | **Notification routing** | escalation steps, duty schedules, grouping, many channels | `IFathomAlertChannel` over `IHttpClientFactory` with the standard resilience handler (`Microsoft.Extensions.Http.Resilience`); Alertmanager's v2 API as the first channel, which brings grouping and silences. Its HA is not free: a sender posts every alert to every instance, never through a load balancer, and re-sends a firing alert until it resolves -- which the problem engine does (§7) |
| 4 | **Long-term history with rollups** | Zabbix trends on TimescaleDB, RRD consolidation, Thanos/Mimir downsampling | a TimescaleDB sink (§6); never a TSDB of our own |
| 5 | **A system of record for targets** | hosts in a database the UI edits, with an audit trail | an EF Core inventory that feeds targets through the SDK's discovery seam, not as configuration rows: the SDK's scale page measured 15.1 s to bind and 16.6 s to reconcile 20,000 targets held as rows, against 6 ms and 1.4 s discovered. The configuration keeps watches, policies, rules and per-target overrides; every write is persisted and audited |
| 6 | **Discovery to onboarding** | discovery actions link templates and groups (Zabbix); auto-add from xDP/OSPF/ARP (LibreNMS) | identification (`sysObjectID`, `sysORTable`) feeds `When` policies; found targets are written through gap 5; duplicates merge by chassis id or engine id |
| 7 | **Distributed pollers** | proxy groups that rebalance (Zabbix 7), poller groups, OpenNMS Minions | Orleans (§9): a grain per target, placed on a poller in the target's site |
| 8 | **Server HA** | active/standby (Zabbix 6+), clustered Alertmanager | the same Orleans cluster over replicated Postgres: no single server process to fail, and Postgres the spine, whose HA is the cluster's (§9, §10) |
| 9 | **An operator UI** | dashboards, graphs, maps | Blazor for the operator's work (§12); Grafana over the history store for ad-hoc dashboards |
| 10 | **Topology maps and weathermaps** | LLDP/CDP inventory built in (Checkmk 2.5, maps from its NVDCT tool), several map kinds (LibreNMS) | the LLDP/FDB/ARP links as a graph; a weathermap is that graph with `FathomAnalysis`'s rates on its edges |
| 11 | **Event management** | syslog beside traps, correlation (Checkmk Event Console, OpenNMS, Zabbix 8 CEP) | an RFC 5424 syslog listener (RFC 3164 best effort) on the existing socket layer; a trap's severity and text from its `NOTIFICATION-TYPE`; deduplication by reduction key. Events are a stream and a table of their own beside the samples' -- a syslog line is not a sample |
| 12 | **Target semantics and availability** | vendor OS definitions, template libraries | profiles seeded from HOST-RESOURCES-MIB, ENTITY-SENSOR-MIB and the generated rows; ICMP through the BCL's `Ping`. Importing LibreNMS's YAML definitions raises a GPLv3/MPL-2.0 question † |
| 13 | **Tenancy, RBAC, SSO** | roles and host groups, LDAP/SAML, MFA | OIDC; resource-based authorization where the resource is a tree node and an environment is the tenant; an audit log over every write |

Later, and smaller: configuration backup (integrate Oxidized rather than rewrite it), and 95th-percentile billing
(exact, in the store — §6).

## 3. The assemblies

### Today

```mermaid
graph BT
  Asn[Fathom.Snmp.Asn<br/>BER over spans]
  Wire[Fathom.Snmp.Wire<br/>OIDs, values, PDUs, codecs, USM]
  Core[Fathom.Snmp.Core<br/>composite, MIB, both ends, DI — 112 files]
  Store[Fathom.Snmp.Store<br/>EF Core samples]
  Templates[Fathom.Snmp.Templates<br/>Zabbix, Prometheus]
  Analysis[Fathom.Snmp.Analysis<br/>ML.NET anomalies]
  Ldap[Fathom.Snmp.Ldap]
  AspNet[Fathom.Snmp.AspNetCore<br/>MapFathom]
  MibRt[Fathom.Snmp.Mib.Runtime<br/>Roslyn MIB compiler]
  PS[Fathom.Snmp.PowerShell]
  Cli[Fathom.Snmp.Cli]
  Wire --> Asn
  Core --> Wire
  Store --> Core
  Templates --> Core
  Analysis --> Core
  Ldap --> Core
  AspNet --> Core
  MibRt --> Core
  PS --> Core
  PS --> Templates
  PS --> MibRt
  Cli --> Core
  Cli --> Templates
  Cli --> MibRt
```

`Fathom.Snmp.Core` holds 112 of the 187 library files. It is one composite, and splitting it by folder would only move the
seams; but two of its parts are already self-contained and would be cleaner as their own assemblies before a server
depends on them: **the MIB tier** (`SnmpMib`, `MibIndex`, the SMI importer, typed handles — `Fathom.Mib`) and **the
agent side** (`SnmpAgent`, `UdpSnmpListener`, VACM, twins — `Fathom.Agent`). Neither split is required for the
server; both make its dependency graph say what it uses. The `Fathom.Snmp.Wire`/`Fathom.Snmp` namespace mismatch the
Vocabulary audit raised (§7.3 of `PHILOSOPHY-APPLIED.md`) should be settled first, since it decides every `using` the
new assemblies write.

### Proposed

```mermaid
graph BT
  Core[Fathom.Snmp.Core and below]
  Compute[Fathom.Snmp.Compute<br/>mergeable aggregates — built: moments, correlation]
  Rules[Fathom.Rules<br/>rule record, state machine, problems, staleness]
  Alerts[Fathom.Alerts<br/>Alertmanager by restated state, one fallback channel]
  Tsdb[Fathom.Store.Timescale<br/>durable series ids, Npgsql COPY, spill, rollups]
  Inventory[Fathom.Inventory<br/>EF Core system of record, discovery source, audit]
  Syslog[Fathom.Syslog<br/>RFC 5424, the event stream and table]
  ClusterAbs[Fathom.Cluster.Abstractions<br/>grain interfaces]
  Cluster[Fathom.Cluster<br/>grains, site placement, reconciler, surrogates — Orleans]
  AspNet[Fathom.Snmp.AspNetCore<br/>the SDK's MapFathom: configuration, tree, SSE]
  ServerApi[Fathom.Server.AspNetCore<br/>problems, rules, alerts: API groups, OpenAPI, policies]
  Components[Fathom.Components<br/>Razor class library, Fluent UI]
  PSHost[Fathom.PowerShell.Hosting<br/>publishes the live context, named pipe, consoles]
  Server[Fathom.Server<br/>the host: silo + web + shell]
  AppHost[Fathom.AppHost<br/>Aspire, dev and deploy]
  PS[Fathom.Snmp.PowerShell<br/>the module: its own context, or the server's]
  Compute --> Core
  Rules --> Compute
  Alerts --> Rules
  Tsdb --> Compute
  Inventory --> Core
  Syslog --> Core
  ClusterAbs --> Compute
  Cluster --> ClusterAbs
  Cluster --> Rules
  AspNet --> Core
  ServerApi --> AspNet
  ServerApi --> Rules
  Components --> ServerApi
  PSHost --> PS
  PS --> Core
  Server --> Cluster
  Server --> Components
  Server --> Alerts
  Server --> Tsdb
  Server --> Inventory
  Server --> Syslog
  Server --> PSHost
  AppHost -.-> Server
```

Each package knows one foreign thing: only `Fathom.Cluster` references Orleans, only `Fathom.Store.Timescale`
references Npgsql, only the web projects reference ASP.NET Core, only `Fathom.PowerShell.Hosting` references the
PowerShell SDK — and it references the module itself, because the server hosts the very cmdlets a workstation runs.
`Fathom.Snmp.Compute` and `Fathom.Rules` reference none of them, so evaluation runs in-process, in the shell, in tests and
inside a grain alike. Aspire's service defaults belong to `Fathom.Server` alone — a library never calls them. The
server's own endpoints live in `Fathom.Server.AspNetCore`, so an SDK host that maps `MapFathom` never carries the rules
engine; the server packages build in a solution and CI lane of their own, so their container-backed tests never hold up
the SDK's.

**One seam leaks unless it is designed: serialization.** Every type that crosses a grain call or sits in grain storage
needs an Orleans serializer -- `[GenerateSerializer]` and `[Id]`s, or a surrogate -- and the grain interfaces in
`Fathom.Cluster.Abstractions` need Orleans' abstractions and code generator. So the queries, aggregates and rule state
that cross are given **surrogates in `Fathom.Cluster`** (a `[GenerateSerializer]` struct and an `IConverter` marked
`[RegisterConverter]`, Orleans' documented route for a type it does not own), and `Fathom.Snmp.Compute` and `Fathom.Rules`
stay free of Orleans attributes. Each surrogate has a version-tolerance test: state written by the last release reads
in this one.

## 4. The running shape

```mermaid
flowchart LR
  subgraph Silo["Each node: one process, one Orleans silo"]
    G["target grains<br/>keyed by the stable target id"] -->|activate: attach| S["each target's own poll<br/>its PeriodicTimer, its PDUs, one socket set"]
    S --> P["data plane<br/>samples, and each tick's outcome"]
    P --> E["the evaluator: a plane reader<br/>per-target state"]
    E --> F["state machine<br/>For / Clear / DependsOn / stale"]
    F --> Pr[(problem state<br/>grain storage + problem_events)]
    Traps[traps, informs, syslog] --> EV[event stream]
    EV --> F
  end
  P -->|lossless reader, spill| T[(TimescaleDB<br/>series, raw, 5m, 1h, 1d)]
  EV --> T
  P -.->|best effort, counted drops| O[OTLP → Grafana / Prometheus]
  Pr --> N[Fathom.Alerts<br/>restated to Alertmanager]
  T --> C[compute: in the store,<br/>or fanned out — §8]
  T --> API[minimal APIs<br/>OpenAPI 3.1, SSE]
  Pr --> API
  API --> B[Blazor operator UI]
  SH["PowerShell attached<br/>in the node's process"] -->|the same instances| P
  SH --> Pr
  SH -->|Set-FathomContext| G
```

Orleans decides **who** polls a target and where its problem state lives; the SDK keeps deciding **how** it is polled. A
grain's activation attaches its target to the node's tree, where it polls on its own `PeriodicTimer` over the node's one
UDP substrate -- the branches due together in one PDU to that agent, only what is due; there is no scheduler
(PHILOSOPHY-APPLIED §5.9a) -- and its deactivation detaches it. Everything done with the data is above the plane
(PHILOSOPHY-APPLIED §5.9e), the evaluator included: it is one reader of the stream like any sink, and a target's
evaluation state is its own, written only by its own poll's samples (§5). Traps, informs and syslog lines are events,
not samples: they have a stream and a table of their own, and rules read both.

## 5. The engine inside one node

The network is not the limit: a million series polled each minute is about 16,700 varbinds a second, which packed into
PDUs is a few thousand datagrams — well within one socket †. Two things limit a node instead. One is the in-flight bound,
held by targets that do not answer: the scale page's own arithmetic has ten thousand dark devices, at two seconds each
under a bound of sixteen thousand, spend the whole interval, which is what `Breaker` is for. The other is what each
sample costs once it arrives and what each series holds. Four places in today's code show that: `FathomAnalysis.RateAsync`
builds a string key and hashes it for every sample; `Fathom.Snmp.Analysis` keeps one ML.NET prediction engine per series in
a dictionary keyed by string, which runs out of memory first at 10⁵–10⁶ series †; a sample is a `sealed record`,
allocated at the channel and copied with `with` at each stamping level (`StampedBy`); and each exchange allocates a
waiter, a `TaskCompletionSource` and a reply copy — fine at this rate, worth pooling when a profile says so.

1. **Evaluation state is the target's own.** Polls are per target and staggered, so there is no group tick whose
   columns one continuation writes, and a column shared by a group would have as many writers as targets. A target's
   evaluation state -- the last counter value, the detector's moments, a rule's pending timer -- is a small array of
   structs held for that target and written only by its own poll's samples, so it needs no lock; a per-target map from
   object instance to slot (hundreds of entries, rebuilt only when that target's rows change) finds it. The durable
   `series_id` (§6) is what is stored, never the slot. Nothing is rebuilt estate-wide on a recompose: a
   `FrozenDictionary` of every series, built once and expensive to build, is exactly what a cluster whose series move
   on every activation and migration cannot afford.
2. **Kernels where a profile shows a gain.** 16,700 samples a second is well under a millisecond of scalar CPU a second
   †, and staggered polls never hand the evaluator a wide batch, so per-sample evaluation is scalar first; the costs to
   measure are the ones above -- decoding, the sample's allocation and stamping, per-reader channels, per-sample Dynamic
   LINQ, the COPY. `TensorPrimitives` is used where a span is real: the aggregates (`FathomMoments`, `FathomCorrelation`,
   §8), rollups computed at the node, and nightly work over windows. It ships as the `System.Numerics.Tensors` package,
   not in the shared framework; most of .NET 10's additions are predicates (`IsNaN`, `IsFinite`, …); `StdDev` is the
   population deviation; and there is no variance or EWMA primitive -- an EWMA is `Lerp` or `FusedMultiplyAdd` over a
   span (verified by compiling against 10.0.15). A compact per-series detector state (an EWMA mean and variance, about
   32 bytes †) replaces the per-series ML.NET engines; since an EWMA ignores the day's cycle and would alarm every
   morning, it is read against seasonal bands the store computes nightly from the hourly rollup. ML.NET stays an opt-in
   detector for series that earn it.
3. **Rules are bound once per series.** When a series registers, the rules that select it -- by MIB object through the
   typed handles (PHILOSOPHY-APPLIED §5.9ab, §5.9ah), by tag, by site -- are bound to its slot; per sample only that
   series' conditions run, as a typed comparison (`Value.ToInt64() == 2`, the SDK's own form, never a rendered label),
   with hysteresis as two thresholds. Only a crossing enters the state machine, which `TimeProvider` times. Exact
   percentiles over a short window sort a copy; long windows are the store's (§6). A vector pre-filter --
   `Vector128`/`Vector256`/`Vector512` comparisons giving a bitmask (`ExtractMostSignificantBits` exists on those, not on
   `Vector<T>`, and `TensorPrimitives` has no comparison mask) -- is the step after, if a profile shows the conditions
   are the cost.
4. **Readers are honest.** PHILOSOPHY-APPLIED §5.3 gives every reader a bounded buffer with a *counted* drop. The
   monitor's live reader holds 1,024 samples and drops the oldest -- at 16,700 samples a second about 60 ms of slack,
   so one collection pause or one slow COPY costs history and rule input. It used to count nothing, where the trap
   receiver counts its drops (event 1505). The first SDK item of phase 0a (§14) fixed that on 2026-11-30: every drop is
   counted (`FathomDataPlane.DroppedCount`), exported (the counter `fathom.plane.dropped`) and said by the reader, once
   when it falls behind (1032) and with the count once it has caught up (1033), as
   pinned by `A_reader_that_falls_behind_is_left_the_newest_and_every_sample_it_lost_is_counted`. Readers come in two
   kinds. **Best-effort** readers (OTLP, a live view)
   drop the oldest and say so. **Record** readers never shed silently: history's reader never waits on the database --
   it hands each batch to a spill, memory first and then the local SQLite `Fathom.Snmp.Store` while the store is slow,
   replayed in order when it answers -- so its buffer never fills, and back-pressure ends at the spill, never at the
   poll, whose schedule is the contract (PHILOSOPHY-APPLIED §5.3). The spill's depth is exported; a full disk is a
   counted drop and a problem. The evaluator keeps up by being scalar and in memory †, and if it ever falls behind, its
   drop is counted and the series marked, never silent. `AllowSynchronousContinuations` stays off -- the default -- so a
   slow reader never runs on the poller's thread. A sink that wants rows in bulk batches its own reading with
   `Chunk(size, interval)`: a batch-sink contract beside the sample one was refused (PHILOSOPHY-APPLIED §5.9ac). And
   a tick's outcome is data: since 2026-12-01 a failed tick answers each object it asked with a sample whose `Failure`
   says why, where it used to contribute nothing, so a rule can tell silence from failure (§7; PHILOSOPHY-APPLIED
   §5.9ai).
5. **The runtime as it ships.** Server GC with DATAS (on by default since .NET 9; a working set over 80% smaller for
   a few percent of throughput in TechEmpower), the JIT with Dynamic PGO, ReadyToRun only for startup. Measured with
   BenchmarkDotNet for the kernels, `dotnet-counters` beside `FathomMetrics`, `dotnet-trace` and `dotnet-gcdump` — and
   loaded by Fathom's own twins and simulated agents, which no other NMS can do to itself.
6. **The network, only where a profile says so:** `SendToAsync` with a cached `SocketAddress` (the receive side already
   reuses one), pooled `IValueTaskSource` waiters in place of a `TaskCompletionSource` per exchange, an experiment with
   inline socket completions, and more sockets (`SnmpExchangeOptions.Sockets`, one receive loop each) before anything
   cleverer.

**What looks attractive and does not fit.** io_uring is not in .NET 10 or 11 (dotnet/runtime#753; a draft, PR 124374,
was closed as inactive in April 2026 after its author found it "not beating epoll yet" -- it may return);
`recvmmsg`/`sendmmsg` have no target release (dotnet/runtime#101036, milestone Future), and a P/Invoke would be a
hand-roll nothing measured justifies. TPL Dataflow and Rx are a second stream model beside `IAsyncEnumerable`
(PHILOSOPHY-APPLIED §5.4). `Parallel.ForEachAsync` does not poll — the schedule is the contract and polling waits on
I/O. Native AOT does not fit the server (Blazor Server, PowerShell hosting and the Roslyn MIB compiler need dynamic
code, and Orleans still needs trimming workarounds) but does fit the CLI; a collector is the same binary in a collector
role (§10), not a second program. `Tensor<T>` is a view, not the hot-path store; plain arrays with span kernels are
leaner. A second serializer between nodes when Orleans already is one is just a second serializer -- which is why §8
keeps Arrow out of grain calls.

## 6. History

**TimescaleDB is the system of record; ClickHouse is the scale-out alternative behind the same sink; OTLP is a side
channel, never the store.**

- **Why not ingest speed.** A million series polled every minute is about 16,700 rows a second; every candidate
  handles that (Timescale's own benchmark loads ~113,000 rows/s with eight COPY workers -- a 2017 sample on unstated
  hardware, an old lower bound, and still far above what is needed). What decides is rollup
  semantics, how naturally .NET queries it, licensing and operations — and Timescale keeps the store EF Core, which
  `Fathom.Snmp.Store` already is: reads stay LINQ ending in `AsAsyncEnumerable()`. It is a new schema, though, not today's
  with a new writer: `snmp_samples` is keyed by a surrogate `Id`, keeps target, scope, environment and OID as strings,
  stores time as UTC ticks, and declares that "there are no migrations to run". So the server ships an importer from
  it, and the schema evolves by the policy of §15.
- **Durable identity.** A `series` table assigns each series a `series_id` -- keyed by tenant, stable target id, object
  and instance; inserted or returned once, then cached by the node that polls it -- and every row of history carries
  that id. The target id is the inventory's (§9), never the SDK's identity, so a rotated credential, a v2c-to-v3 move or
  a new address keeps the history. An interface's instance is keyed by its `ifName`, with `ifIndex` an attribute
  refreshed when the agent restarts, because RFC 2863 lets `ifIndex` change across a re-initialisation; a renumbering is
  a discontinuity, so no delta spans it.
- **Writing.** Npgsql's binary COPY into a staging table, then `INSERT … ON CONFLICT (series_id, at) DO NOTHING`, so a
  retried batch is idempotent; batches come from the samples' `Chunk(size, interval)`, lifted out of
  `FathomSampleStore` (.NET 10's `AsyncEnumerable.Chunk` batches only by count); retries, a breaker and a timeout from
  Microsoft.Extensions.Resilience (`AddResiliencePipeline`). Two things the retry must know: a temporary staging table
  dies with its session, so a retried batch repeats both the COPY and the INSERT on the new connection; and
  `DO NOTHING` drops a retried row whose key exists even if its values differ.
- **Rollups and retention are configuration**, rendered to DDL: hypertables, columnstore compression (segmented by
  series), hierarchical continuous aggregates raw → 5 m → 1 h → 1 d, and a retention policy per tier. Timescale's own
  job scheduler runs them, so the server needs no leader for it (§10) -- **on the Community (TSL) edition only**; see
  the caveats for where that edition is not available, and §17 Q1 for rollups that need neither. Raw retention must
  stay longer than the aggregates' refresh window: Tiger's documentation requires the refresh policy's `start_offset` to
  be smaller than the retention's `drop_after`, because a refresh that meets deleted raw data deletes the aggregate's
  buckets too. The same holds at each level of the hierarchy, since each aggregate refreshes from the one below it.
  Rendering is not converging: a continuous aggregate's query cannot be altered, and once its raw data has expired it
  cannot be materialised again, so a changed rollup is a new version beside the old one behind a view, never an edit.
- **Late data.** A spill replayed, or a remote site's store-and-forward, delivers rows older than a refresh policy's
  window, and a policy refreshes only the buckets wholly inside its window: older changes wait in the invalidation log
  until something refreshes their range, and real-time aggregation does not show them. So the writer records each
  replayed range and refreshes it (`refresh_continuous_aggregate`, which refuses to run inside a transaction block) --
  or the rollups are computed at the node (§17, Q1), where a late row is an upsert. Late rows into compressed chunks are
  allowed but not free: the unique-key check decompresses what it touches, and a statement that decompresses more than
  `timescaledb.max_tuples_decompressed_per_dml_transaction` rows (100,000 by default) fails and rolls back, so a long
  replay goes in batches below it.
- **Counters at the edge.** Rates are computed by the node, which knows a wrap from a reset; each row keeps the raw
  value, the delta, the seconds it covers and the rate. Rollups sum deltas over the seconds they cover -- a bucket's
  average rate is `sum(delta) / sum(elapsed)`, never `sum(delta) / 3600`, which is wrong whenever a bucket's deltas do
  not cover exactly its hour (a missed poll at its edge, an outage, a reset) -- and keep the maximum rate: RRDtool's
  AVERAGE and MAX, in SQL. A delta that spans a gap is a rate over its whole span, so it raises neither the maximum
  nor a 95th percentile it does not belong to. Rows hold numbers; a text, enum or OID value is stored only when it
  changes, in a table of its own.
- **Billing is exact.** 95th-percentile billing is `percentile_disc(0.95)` over a month of the five-minute rollup —
  about 8,640 rows an interface. An exact percentile does not merge across partitions, so it runs where the month lives;
  keep that tier thirteen months.
- **Queries.** The aggregates map as keyless EF entities (`ToView("snmp_5m")`), so a graph's data is a LINQ query over
  `Rollups5m` returning `IAsyncEnumerable`; Timescale's hyperfunctions compose through `FromSql`.
- **Back-pressure.** The pull of `IAsyncEnumerable` is the back-pressure for one sink; several sinks get the bounded
  channels of §5, and history's reader never waits on the database: it spills -- memory, then a local SQLite
  `Fathom.Snmp.Store` -- and replays in order (§5, point 4).
- **Caveats.** Compression and the columnstore, continuous aggregates, the toolkit, **retention policies, the job
  scheduler** (`add_job`) and gap-filling are all Community (TSL) features. Azure's Flexible Server ships only the
  Apache-2 edition, and so does CloudNativePG's official image (`timescaledb-oss`, "only the Apache 2.0 licensed
  components"). On those, Timescale is partitioning and little more: no rollups, no compression, no policies --
  `drop_chunks` from `pg_cron` on Azure, and from the server under a transaction-scoped advisory lock on CloudNativePG,
  whose catalogue has no `pg_cron`. A Kubernetes install that wants the TSL features builds or takes a non-official
  image, and checks `timescaledb.license` at start. The licence is narrower than "do not resell it": its internal-use
  grant forbids exposing the DDL/DML interfaces to third parties "directly or indirectly (e.g., via a wrapper)", and its
  value-added-service grant requires that users cannot define the schema -- one organisation self-hosting is fine; a
  hosted, multi-tenant Fathom whose tenants configure rollups needs legal review. Postgres has no unsigned 64-bit
  integer, so a Counter64 is stored reinterpreted or as `numeric`; ClickHouse's `UInt64` is native, one reason it is the
  alternative past a million series (its official .NET driver is `ClickHouse.Driver`, 1.0 in February 2026, 1.5 now).

## 7. Rules and problems

Keep `System.Linq.Dynamic.Core` as the condition language — PHILOSOPHY-APPLIED records it as the deliberate choice —
and add what no engine provides over a stream: **state**. A rule is a record shaped like a Prometheus alerting rule,
defined at the root and assigned in the path as a policy is (PHILOSOPHY-APPLIED §5.9aa), and bound as an
`[OptionsSection]` type like every other section (CONVENTIONS §2a):

```yaml
Fathom:
  Rules:
    interface-down:
      Objects: [ ifOperStatus ]      # the selector: bound once, as each series registers
      Where: Value.ToInt64() == 2    # the condition, typed, per sample of a selected series (2 is down)
      For: 00:02:00                  # pending until it has held this long
      Clear: 00:05:00                # and resolved only after it has not held this long
      Severity: major
      DependsOn: [ upstream-down ]   # suppressed while that rule fires on this target's parent
      Channels: [ noc ]              # where its alerts go
```

- **Why this is not the rules engine that was declined.** PHILOSOPHY-APPLIED declined a rules engine twice (§6.1's
  rejected shapes, §5.9g) because each rule there was an operator LINQ already ships -- a `Where` and one event. What is
  new here is time: pending for `For`, resolved after `Clear`, flapping, staleness. That is a fold over the stream keyed
  by rule and series, with a clock, which neither the BCL's async LINQ nor Dynamic LINQ provides. So the selector and
  the condition stay LINQ, and only the fold is Fathom's: one state machine per rule and series, timed by
  `TimeProvider` (so a test drives it with `FakeTimeProvider`) -- pending → firing → resolved, with acknowledgement and
  suppression as state too.
- **Silence is a state.** A predicate over samples never fires when the samples stop -- a dead poller, a site with no
  node, an open breaker, a failed tick. So a failed tick yields a failure sample (§5), and a staleness check runs in
  the core on its own clock, as Zabbix's `nodata()` and PromQL's `absent()` do: a series with no sample for a multiple
  of its interval opens a `stale` problem, a site with no live node is a problem rather than only a health check, and a
  poller checks its own uplink (canary targets) before declaring hundreds of targets down.
- **Where the state lives.** In the target's grain storage, so a firing problem survives the node that saw it (§9); on a
  single node, the same grain on the same storage. Grain storage is one blob per grain, and the problem list, its
  history, reports and the API query across all of them, so every transition is also appended to a `problem_events`
  table -- history and audit at once -- beside an `open_problems` table, both written with the grain's state. A rule
  that spans targets (a site-wide outage, both ends of a link) keeps its state in a grain keyed by what it spans.
- **Storms and flapping.** `For`/`Clear` is necessary, not sufficient: a problem that opens and closes more than N times
  in a window is `flapping` and alerted once; a share of a site's targets down at once collapses into one site
  problem; and the grouping keys go to Alertmanager with the alert.
- **Dependencies: a rule names rules, topology names parents.** `DependsOn` lists rules and means *while that rule fires
  on this target's parent*. Which target is the parent is topology's answer -- LLDP links have no direction and a failed
  link drops its own entry, so the graph is oriented from each site's poller, and suppression reads a stored,
  last-known-good graph that ages out -- or, where topology cannot see (routed and WAN hops), a manual parent set as a
  policy. Never a parent typed into a rule. Until topology lands (phase 2), `DependsOn` applies on the same target only.
- **Maintenance is a policy with a suppress effect**, defined at the root and assigned in the path like any policy, with
  a schedule (a recurrence and a time zone) and an audit trail. It is not `Deny`, which stops polling: maintenance keeps
  collecting and holds only problems and their alerts.
- **Alerts restate current state.** Each node re-sends its active problems to every Alertmanager instance
  (`POST /api/v2/alerts`, never through a load balancer) on an interval, each with an `endsAt` a few intervals ahead.
  That is Alertmanager's own client contract: firing alerts are re-sent until they resolve, an alert resolves once its
  `endsAt` has passed, and a resolved one is re-sent for up to five minutes. Recovery after a crash, idempotency and
  de-duplication come from the protocol, and no unbounded queue sits in the server. One bounded direct channel -- a
  webhook, throttled per receiver by a `PartitionedRateLimiter` -- is the fallback when no Alertmanager answers. Mail
  needs a library decision: Microsoft does not recommend `SmtpClient` for new code.
- **Microsoft RulesEngine** (6.0.0 in June 2025, 6.0.1 in July 2026) is a JSON-workflow wrapper around the same Dynamic
  LINQ parser, with no notion of time or state; it earns a place only if non-developers must write nested AND/OR rules
  as JSON. **NRules** is Rete forward-chaining with compiled C# rules — good for correlation, but its time-window
  support has been an open issue since 2017.

## 8. Compute: operations on Orleans, calculation where the data is

The split the server is built on: Orleans runs the *operational* work, and calculation runs where its data already is.
Every evaluation workload a monitoring server has falls into one of three shapes, and none of them is the shape MPI is
for:

| Workload | Its shape | Where it runs |
| --- | --- | --- |
| per-series evaluation: rates, thresholds, anomaly scores | partitioned by target | on the node that polls the target, in that target's own state (§5); the kernels alone are about 2% of one core per million series a minute †, and the end-to-end cost is measured, not assumed (§15) |
| rollups, percentiles, top-N | a mergeable aggregate: partial → combine → finalize | **pushed down to the store**: Timescale's two-step aggregates (`stats_agg`, `uddsketch` → `rollup`, `counter_agg`) or ClickHouse's `-State`/`-Merge`; exact percentiles there too (§6) |
| correlation | mergeable, but only along topology edges — all pairs of 100k interfaces is 5×10⁹ meaningless pairs | historically, `corr(stats_agg(y, x))` in the store over the 5-minute rollup; live, a *link grain* keyed by the LLDP edge, adding both ends' centred co-moments (`FathomCorrelation`), never raw sums |
| root cause over the graph | a graph of 10⁵–10⁶ nodes | one in-memory adjacency (`FrozenDictionary`) in one grain; a breadth-first walk from the firing problems takes milliseconds |
| forecasting, capacity planning, multivariate anomalies | embarrassingly parallel per series, or one site's matrix | nightly over the hourly and daily rollups, `Parallel.ForEachAsync` on one node; fanned out over a compute role only if the night runs out |
| heavy batch: re-computing rollups, training, what-if simulations | the store's own refresh; one large node; independent scenarios | `refresh_continuous_aggregate`; a node reading Parquet through DuckDB (100k series × 90 days ≈ 21 GB of five-minute values alone; ≈ 104 GB at one minute; DuckDB 2.0 reaches .NET only as a DuckDB.NET preview); scenarios as stateless-worker grains or Kubernetes Indexed Jobs |

### Written once, placed anywhere

Calculation is written against one seam and placed by composition:

```csharp
// A partial aggregate is a number you can add: the monoid a reduce needs, stated in the BCL's generic math.
// Built: src/Fathom.Snmp.Compute.
public interface IFathomAggregate<TSelf, TResult>
    : IAdditionOperators<TSelf, TSelf, TSelf>, IAdditiveIdentity<TSelf, TSelf>
    where TSelf : IFathomAggregate<TSelf, TResult>
{
    TResult Result { get; }
}
// FathomMoments.Of(values)   -- count, mean, Σ(x − x̄)², min, max                       (built)
// FathomCorrelation.Of(x, y) -- the means, Σ(x − x̄)², Σ(y − ȳ)², Σ(x − x̄)(y − ȳ)        (built)
// FathomQuantileSketch (UddSketch-compatible), FathomTopN<TKey>, time-weighted aggregates (to build)

// Proposed, not built. How a partial is made is its input's shape -- one series, a pair, keyed values, timestamped
// values -- so the seam takes one constraint per shape, each a static factory; the reduce itself needs only the monoid.
public interface IFathomSeriesAggregate<TSelf>
    : IAdditionOperators<TSelf, TSelf, TSelf>, IAdditiveIdentity<TSelf, TSelf>
    where TSelf : IFathomSeriesAggregate<TSelf>
{
    static abstract TSelf Of(ReadOnlySpan<double> values);
}
// ...and IFathomPairAggregate<TSelf> (Of(x, y)) for FathomCorrelation, over a pair of queries.

public interface IFathomCompute
{
    // The aggregate is the answer and its Result one property away, so a caller names one type, which C# cannot
    // infer from the query: FathomStatistics week = (await compute.AggregateAsync<FathomMoments>(query)).Result;
    ValueTask<TAggregate> AggregateAsync<TAggregate>(FathomSeriesQuery query, CancellationToken cancellationToken = default)
        where TAggregate : IFathomSeriesAggregate<TAggregate>;
    IAsyncEnumerable<(FathomSeries Series, TAggregate Aggregate)> AggregateBySeriesAsync<TAggregate>(FathomSeriesQuery query, CancellationToken cancellationToken = default)
        where TAggregate : IFathomSeriesAggregate<TAggregate>;
}

// A query in the SDK's own words -- where in the tree (the path, as the indexer and the drive spell it), which
// objects, which samples, and when -- and serializable, so the cluster decorator can send it: a path, never a scope,
// which is one process's object. FathomSeries is a row of the series table (§6): its durable id, target, object, instance.
public sealed record FathomSeriesQuery(string Path, IReadOnlyList<SnmpObjectReference> Objects, DateTimeOffset From, DateTimeOffset To)
{
    public string? Where { get; init; }   // a condition over the sample, as a watch's
}
```

Partials from a cluster arrive in any order and any grouping, so the merge laws are tested on partitions nobody
chose. The moments' laws are pinned by `Moments_add_up_from_any_partition_in_any_order_and_grouping`, and the
correlation's are pinned by `Correlations_add_up_from_any_partition_in_any_order_and_grouping`: each cuts a series
at random points, shuffles the pieces, adds them in a random grouping and holds the sum to the one-pass whole
(CsCheck, unseeded, as the SDK's fuzz tests are; each was seen to fail against a deliberately broken merge).

**Partials carry centred moments, never raw sums.** The raw-sums form -- Σx² − n·x̄² for a variance, (n, Σx, Σy, Σxy, Σx²,
Σy²) for a correlation -- cancels away every digit at counter magnitudes: for four values one apart near 10⁹, the one-pass
variance is exactly 0. Measured, and pinned by `A_large_offset_keeps_its_spread` and
`A_large_offset_keeps_its_correlation` at 10⁹, 4×10⁹ and 10¹², which failed against the raw-sums form first. Within
a series the spread comes from `TensorPrimitives.StdDev` (the population deviation, exact there) and the co-moment
from the deviations themselves; across partials they combine by the pairwise update of Chan,
Golub and LeVeque (1979). A store twin has to keep the same property: Timescale's `stats_agg` is the twin for moments and
correlation -- on the TSL edition only (§6), so elsewhere the store decorator passes moments down to the node.

`AddFathomCompute(compute => compute.Store().Cluster().Node())` composes decorators, each passing on what it cannot do:
**Store** renders SQL through `FromSql` when the aggregate has a store twin; **Cluster** sends the *query* — never data,
never code, since every node has the assemblies — and each node's grains fold their own windows, pre-aggregated per node
and combined once; **Node** runs the aggregates over the windows it holds. On a single node, the cluster decorator is a
pass-through. A store twin is the same maths written twice, in C# and in SQL, so every twin has a conformance test that
holds it to the C# aggregate's answers on the same rows -- or the aggregate keeps one home. Between nodes the exchange is
Orleans' own serialization, with the surrogates of §3: a second serializer inside a grain call would be just that (§5).
For the cold tier and bulk export the format is **Apache Arrow** (`RecordBatch` of series, time, value, delta, rate;
Flight over ASP.NET Core), deferred until a feature needs it (§14). Arrow for .NET has no compute kernels of its own, so
the kernels are `TensorPrimitives` over its `DoubleArray.Values`. The live plane stays records: Arrow pays off at
thousands of rows, not one.

**Orleans' limits, designed around.** A grain activation is single-threaded, so CPU-heavy work does not run in a target's
grain: it runs on a **compute role** — silos with their own metadata — so analytics never jitter UDP poll timing. On a
single node there is no separate role, and the risk is the thread pool rather than the timing: analytics, Blazor
rendering or a console script that holds pool threads delays the receive loops into false timeouts and false "down"
problems. So work that is not polling runs under a `ConcurrencyLimiter` (`System.Threading.RateLimiting`), the
thread-pool queue is a health signal (§13), and in a cluster the web and console get a role of their own.
A grain call times out after 30 seconds by default; long calculations stream their results or set `ResponseTimeout`
-- and since Orleans 10 the callee keeps running after its caller times out (`CancelRequestOnTimeout` is off), so a
timed-out calculation still costs its compute unless it is cancelled explicitly.
Merged floating-point sums differ in the last bits with partitioning, which is why billing stays on the exact path.

### Considered and rejected: MPI

MPI was weighed for the compute tier and is out: nothing in the server uses it, references it, or keeps a seam for it.
It is the right tool for synchronous distributed training (an allreduce every step), distributed dense linear algebra
and bulk-synchronous analytics over graphs of 10⁹ edges; a monitoring server's data is one to three orders of magnitude
smaller, and its compute is partitioned, mergeable or embarrassingly parallel. And it would cost a .NET binding nobody
maintains (MPI.NET's only published package, 1.4.0 of 2019, targets Microsoft MPI on Windows and serializes with
`BinaryFormatter`, which throws on .NET 9 and later; a fix committed in November 2026 is unreleased) or one Fathom would
own (MPI 5.0's standard ABI makes that feasible, against CONVENTIONS §0a); a fault model in which one failed process
aborts the job; and a second cluster manager beside Orleans, with a fixed world size. Each of its ideas already has a
home here:

| MPI | Fathom |
| --- | --- |
| rank, communicator | a partition key, a set of grain ids, a silo role |
| Scatter / Gather | `Task.WhenAll` over grain calls; grain methods returning `IAsyncEnumerable` |
| Reduce | per-node pre-aggregation by stateless-worker grains, then one combining grain (the reduce pattern Orleans documents) |
| Bcast | a stream, or a broadcast channel (not persistent; it reaches one implicitly subscribed grain per grain type and channel key, not every silo) |
| Allreduce | a reduce, then a broadcast keyed per silo, or a stream |
| a user-defined associative `MPI_Op` | an `IFathomAggregate` — `IAdditionOperators` and `IAdditiveIdentity` |
| batch ranks | a Kubernetes Indexed Job's index |
| a failed rank aborts the job | the grain reactivates elsewhere |

## 9. Distribution and failure: Orleans

**Microsoft Orleans 10** (10.4.2 at the time of checking; it targets .NET 8 and .NET 10) — one grain per target:

- **The target id is the key; the site is looked up.** A grain's key is the inventory's stable target id, with the
  tenant -- never the SDK's identity, which includes the credential (§1), and never the site: a device moved to another
  site, or given a new key, keeps its grain, its problem state and its history. A placement filter of Fathom's own (the
  documented `IPlacementFilterDirector` extension point) looks the target's site up in a map each node holds from the
  inventory, refreshed whenever the inventory changes (§11), and places the grain only on silos whose metadata lists that
  site; the lookup needs no request context, so an activation by the reconciler places as one by a call does. The
  built-in metadata filters compare candidates with the *calling* silo, not with the target, so they do not do this. A
  single node advertises every site (`sites=*`). If no silo of a site is alive, its targets wait, and that is a
  problem, not only a health check (§7).
- **A crashed process is noticed in about 15 seconds**, by adaptive probes (a 5-second timeout that moves between 2.5 and
  20, three missed probes, two votes, indirect probing) — not the 90 seconds the 9.x pages still state. **A lost host or
  a partition can take more than a minute**: since 10.3 a silo withholds its vote while its connection to the suspect
  received anything in the last `MaxProbeTimeout × NumMissedProbesLimit` (60 s by default), and a host that vanishes
  without closing its sockets keeps that window open. So it is measured with `kill -9` *and* with a power-off or a packet
  drop on the real network, rather than shortened by default: a silo wrongly declared dead terminates itself, which costs
  more polling gap than faster detection saves. A graceful stop has no detection delay.
- **No polling gap on a planned move.** Draining a node or upgrading it migrates its grains (`MigrateOnIdle` with an
  `IGrainMigrationParticipant` carrying the schedule and the last counter values): a gap of seconds. Orleans moves, on
  its own, only the activations that have requests queued when it stops; an idle, timer-driven poll grain would simply
  deactivate. So the host calls `MigrateOnIdle` on its local grains in `StoppingAsync`, before Orleans deactivates them.
  After a crash, a **reconciler** on each node -- a `BackgroundService` on a `PeriodicTimer`, woken early by
  `IClusterMembershipService.MembershipUpdates` (an `IAsyncEnumerable`) -- activates every target of the sites it serves
  that has no live activation. No reminder per target: that would be 10⁴–10⁵ rows in the reminder table, and a second
  record, beside the inventory, of which targets exist. A counter's next delta spans the gap; a gauge's missing samples
  are recorded as a gap, never invented.
- **Kept alive, and spread on join, explicitly.** A target grain takes no calls between polls, and a timer's tick does
  not count as activity unless it says so: an idle grain is collected after 15 minutes (`CollectionAge`'s default),
  which would detach its target and stop its polls. So its heartbeat timer -- which also reports the poll's health to
  the reconciler -- is registered with `GrainTimerCreationOptions.KeepAlive`, which is off by default. And Orleans
  places a grain only when it activates, so a node that joins a site receives nothing until grains move. The activation
  rebalancer (`AddActivationRebalancer`, experimental as ORLEANSEXP002 through 10.4.2) migrates activations from loaded
  silos to light ones in 15-second cycles; whether its moves honour a placement filter is for the phase-0.5 spike to
  show †, and if they do not, the rebalancer stays off and the reconciler migrates a share of its site's grains to the
  new node itself.
- **Survives node loss, without a quorum.** Membership is a table with optimistic concurrency, and a silo declared dead
  kills itself; if the table cannot be reached, joins and declarations stop but running silos keep running. That makes
  **Postgres the cluster's spine**, and its HA the cluster's HA (§10).
- **Same container.** Grains take their constructor dependencies from the host's DI, so everything `AddFathom` registers
  is there.
- **Upgrades roll** with `[Version]` and backward-compatible selectors -- checked against each release's notes, not
  assumed within a major: even 10.3.1 → 10.4.0 changed the RPC wire ids of arguments for contracts with parameter `[Id]`s
  or a `CancellationToken` that is not last, and 10.4.1 broke a public API. Silos talk over mutual TLS (`UseTls`); the
  Orleans dashboard's documentation still says preview (its package ships stable), behind `RequireAuthorization`.
- **Not yet:** Durable Jobs and Journaling (durable state machines — a natural home for the rule state later) are alpha
  in 10.4, and ADO.NET streams are alpha; grain storage, timers and grain observers -- and one reminder, for the global
  singleton (§10) -- are what the design uses.
- **Runner-up:** Akka.NET with cluster sharding — as capable, but untyped messages and HOCON are less native than grains
  as interfaces with DI. Dapr adds a sidecar hop that pays off only across languages; Durable Functions' monitor pattern
  is the wrong cost model for sub-minute UDP polling.

## 10. One program, from one node to many

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();                          // telemetry, health, resilience: the host's alone
builder.Services.AddSystemd().AddWindowsService();     // no-ops outside those managers
builder.AddNpgsqlDataSource("fathom");                 // history, inventory, problems; Orleans keeps a pool of its own
builder.AddFathom();                                   // the SDK's graph over this host's configuration (§13)
builder.AddFathomServer();                             // compute, rules, alerts, Timescale, API, UI, console
builder.UseOrleans(silo => silo
    .UseSiloMetadata(builder.Configuration.GetSection("Fathom:Silo"))   // sites, role
    .AddFathomCluster());                              // grains, site placement, the reconciler, TLS if a cert is set
var app = builder.Build();
app.MapFathom();
app.MapFathomHealth();                                 // liveness, readiness, startup -- see below
app.Run();
```

The template's `MapDefaultEndpoints` maps `/health` and `/alive` in Development only, so in production it exposes
nothing: the server maps its own liveness, readiness and startup checks on the management port (with
`RequireAuthorization`, since a `RequireHost` port can be spoofed).

```json
"Orleans": {
  "ServiceId": "fathom", "ClusterId": "fathom",
  "Clustering":   { "ProviderType": "AdoNet", "Invariant": "Npgsql", "ConnectionName": "orleans" },
  "Reminders":    { "ProviderType": "AdoNet", "Invariant": "Npgsql", "ConnectionName": "orleans" },
  "GrainStorage": { "Default": { "ProviderType": "AdoNet", "Invariant": "Npgsql", "ConnectionName": "orleans" } }
}
```

- **A single machine is a cluster of one**, on the same Postgres that holds its history: ADO.NET clustering and grain
  storage even then, and the one reminder the singleton needs. Orleans' localhost clustering is for development (it
  depends on a primary silo), and in-memory grain storage would forget every firing problem on restart. Development and
  tests use `Development` and `Memory`.
- **Only configuration changes between sizes:** the connection string (`Host=localhost` becomes
  `Host=db1,db2,db3;Target Session Attributes=primary`), the advertised endpoints, the silo's sites and role, the TLS
  certificate, the number of processes. **What must never change:** grain code and keys, `ServiceId` (state and
  reminders are keyed by it), serializer ids, the `[Id]`s of grain-method parameters and the place of a
  `CancellationToken` (last), placement attributes. The schema is not on that list: it evolves by the policy of §15,
  and persisted formats -- history, grain state, configuration -- leave the pre-1.0 clean-rewrite rule
  (PHILOSOPHY-APPLIED §6.1, the `[Obsolete]` row) as soon as a release has written them.
- **No leader where none is needed.** Timescale's scheduler runs the rollups, compression and retention. Schema changes
  are a deployment step, run once before the nodes roll (§15), not a side effect of every node's start: at start a node
  only checks that the schema is the version it was built for. A problem's alerts have one writer — its own grain,
  keyed by rule and instance — and Alertmanager de-duplicates when every node restates its active set to every
  instance. A true global singleton is a well-known-key grain kept alive by a reminder; grain storage's ETags fence out
  a stale activation. Kubernetes leases (a non-Microsoft client, and no standalone) and session advisory locks (lost
  with the connection) are not used.
- **The host's lifecycle.** `StoppingAsync` fails readiness and releases the trap address before Orleans deactivates.
  Liveness checks the process; readiness that the local silo is active and the listeners are bound -- not that the
  database answers, since during a failover that would take every node out of service at once and drop the trap address
  and the UI exactly then: a node without its database reports itself degraded and keeps polling into its spill;
  startup checks the schema's version -- all on a management port. Shutdown gets two minutes, as Orleans' Kubernetes
  guidance sets, and rolling updates surge one node before removing one.
- **No distributed cache.** MIBs and templates are immutable values in every node's memory already, and problem state
  must never be cached, since one node's invalidation does not reach another's memory; so `HybridCache` with a Postgres
  tier earns no place yet. Garnet, Microsoft's Redis-compatible server, is not a membership store (its cluster mode has
  no leader election); Redis earns a place only as a SignalR backplane.
- **The history's HA is the cluster's HA.** On VMs, Patroni with etcd over three nodes; on Kubernetes, CloudNativePG with
  three instances (and the image caveat of §6). Npgsql's multi-host connection string follows the primary, a command in
  flight during a failover fails and is retried, and `ON CONFLICT DO NOTHING` makes the retry harmless. Orleans keeps a
  pool of its own: given a `ConnectionName`, its ADO.NET providers open their own pool from that connection string,
  which is what the server wants -- a burst of history writes can never starve membership, and a silo that cannot write
  its heartbeat is declared dead -- and that connection string's `Search Path` puts Orleans' tables in a schema of their
  own. Each node's pools (history, inventory, Orleans) fit a budget against Postgres's `max_connections`, 100 by
  default. Orleans creates no tables; its PostgreSQL scripts are part of the migration bundle (§15).
- **Traps and syslog across nodes.** UDP keeps its source address only if nothing translates it: a keepalived VIP in
  front of one active receiver on VMs (traps in the failover window are lost), or two trap destinations per agent and
  de-duplication; on Kubernetes, MetalLB with `externalTrafficPolicy: Local`. Informs are acknowledged at the receiver,
  then routed to the target's grain; duplicates collapse by sender, trap OID, `sysUpTime.0` and a hash of the varbinds
  within a short window †. The sender is the source address at v1/v2c, the authoritative engine id at v3, and
  `snmpTrapAddress.0` behind a forwarder.

| Size | Shape |
| --- | --- |
| **One node** | the server and TimescaleDB on one host; ADO.NET clustering and storage; a systemd or Windows service; backups and a restore drill (§15); traps to the host's address; recovery in minutes |
| **Three nodes, one site** | each VM runs a silo, a Patroni/TimescaleDB member and etcd; synchronous replication; Npgsql multi-host; a keepalived VIP for traps and the UI; mutual TLS; rolling upgrades; a three-instance Alertmanager |
| **Many sites** | a core cluster across two low-latency datacentres; each remote site runs **the same binary as a cluster of its own** (its own cluster id, a collector role) and pushes upstream with store-and-forward — one Orleans cluster stretched over a WAN would declare a partitioned site dead and leave its targets unplaced † |

Aspire 17 (November 2026) publishes to Docker Compose, Kubernetes and AKS (stable since 17.0, with Helm 4), Container
Apps and App Service; it packages nothing for a VM, so the service install is ours. Its Orleans integration wires Redis
and Azure Storage only, so the ADO.NET/Postgres providers above come from Orleans' own configuration, not Aspire's.

### Installing it

The server joins the installers the SDK, the CLI and the module already ship in (`installer/`, built and exercised by
`.github/workflows/packages.yml`), as a part that is off by default, the way Win32-OpenSSH ships Client and Server as
features of one MSI:

- **Windows:** a `Server` feature of the same MSI, registered with WiX's `ServiceInstall`/`ServiceControl` (start on
  install, stop and remove on uninstall), never with `sc.exe` from a custom action.
- **Linux:** a `fathom-server` package beside `fathom`, `fathom-snmp-powershell` and `fathom-snmp-sdk`, with a systemd unit like
  `samples/Service/fathom.service` (`Type=notify`, `LoadCredential=` for its secrets).
- **macOS:** a pkg choice with a launchd daemon.

Its configuration is the same file the other faces read (`/etc/fathom/fathom.yaml`, `%ProgramData%\Fathom SNMP\fathom.yaml`),
by the same stack: the environment's overlay, `Fathom__…` variables, and the credentials directory systemd and the
service manager hand it (CONVENTIONS §2b).

## 11. The API and live data

- **Minimal APIs with the built-in OpenAPI 3.1** (.NET 10: a YAML endpoint, `AddValidation`), mapped by `MapFathom…`
  extensions in `Fathom.Snmp.AspNetCore`, as `MapFathom` already is.
- **Live data is Server-Sent Events**: `TypedResults.ServerSentEvents` puts per-tick aggregates and state changes on the
  wire — not every sample — for the CLI, the UI's WebAssembly clients and anyone else, and replaces the hand-framed
  endpoint the Native audit found. Not for the shell, which runs inside (§13). SignalR only where a client must talk
  back or a backplane is needed; gRPC only for remote collectors pushing samples and events in, each carrying its
  idempotency key `(series_id, at)` -- a protocol designed before phase 1's schema is frozen.
- **Across nodes, by design.** A node's plane holds only the targets it polls. A view of a target polled elsewhere
  subscribes to that target's grain -- an `IGrainObserver`, Orleans' documented push from a grain to a subscriber on
  any node -- which sends per-tick aggregates and state changes, so traffic follows what operators look at. The problem
  list reads `open_problems` (§7) and hears of changes through Postgres `LISTEN`/`NOTIFY`. A configuration write goes to
  the one persisted, audited store, and every node's configuration provider hears of it the same way and raises its
  change token, so the tree recomposes on every node, not only the one that took the write. Browsing the estate --
  the UI's tree, the console's drive -- goes through `IFathomScope`/`IFathomTargetNode` implemented over the grains, which
  PHILOSOPHY-APPLIED §5.9c allows (a tree of one's own) -- phase 3 work, not a claim phase 1 makes.
- **Auth is OIDC with named policies** (read, write, admin) applied alike to endpoints, hubs and components: cookies for
  Blazor, JWT bearer for the API. Every write carries the user on its `Activity` and in the audit log.

## 12. The operator UI

A **Blazor Web App**: Interactive Server for the live console, static SSR for reports and settings.

- Interactive Server components run in the same process as the data plane and the grain client, so a component
  `await foreach`es a stream directly — its node's own plane, or for a target polled elsewhere the grain observer of
  §11 — with no client transport to build. A view reads per-tick aggregates, never a plane reader of its own, so fifty
  operators and a wallboard add nothing to the poller's buffers. .NET 10's circuit-state persistence and reconnection
  cover a dropped connection. A wallboard with many viewers is the case for Interactive Auto or WebAssembly, fed by the
  SSE endpoint.
- **Microsoft Fluent UI Blazor v5** (the Aspire dashboard's library; 5.0 stable in September 2026) for components, and its
  stable charts package (`Microsoft.FluentUI.AspNetCore.Components.Charts`: line, area, sparkline, heat map, gauge) for
  graphs. The Aspire dashboard still wraps Plotly.js, but that is precedent, not a reason: under the hand-roll rule a
  Plotly wrapper earns its place only for a chart the Fluent package lacks, named at the site. `QuickGrid` with
  virtualisation for large tables. A component re-renders once per tick, never once per sample.
- **Pages:** problems (acknowledge, suppress, history); the tree (environments, sites, targets, with each setting's
  provenance); a target (its identity, interfaces, graphs from the rollups); the topology map and weathermap; inventory
  and onboarding; configuration edited through the existing `PUT /configuration`, persisted and audited before the
  page may write at all (§14); reports and billing; the console (§13).

## 13. PowerShell inside the server

The module and the server are one core, so a console on the server is not a client of it. It is a runspace **in the
server's process** whose cmdlets resolve the server's own `FathomContext`: the live tree, data plane, problems and
configuration — the instances the Blazor UI and the API read. `Get-FathomContext` and the `Fathom:` drive list what is
being polled this minute; `Set-FathomContext` given keys alone writes the running context in place, and the tree
recomposes; the plane piped to `Where-Object` is the live firehose. (The module has neither a `Get-SnmpTarget` nor a
`Set-FathomConfiguration`; if the console wants those names, they are new cmdlets.) No REST
facade stands between the shell and the structure. In a cluster, a console attaches to one node and sees that node's
tree and plane; its writes reach every node through the persisted store (§11), and seeing the rest of the estate
through it takes the grain-backed scopes of §11. A console belongs on a node that does not poll -- a web and console
role -- since a full-trust script can starve or stop the poller it shares a process with.

**A spike on 2026-11-29 showed the mechanism end to end.** A .NET 10 host on `Microsoft.PowerShell.SDK` 7.6.5 published a
live object in a runspace named `Fathom`. A separate `pwsh` 7.7 (on .NET 11) attached over the named pipe every
PowerShell host opens, found that runspace with `Get-Runspace -Name Fathom`, and changed the object — and the host saw
the change on its own instance. `RemoteSessionNamedPipeServer.CreateCustomNamedPipeServer` is public in the 7.6 SDK, so
the server names its own endpoint rather than relying on the per-process default.

### How it composes

1. **The server's host is the context** (built 2026-12-11). `builder.AddFathom()` on the server's
   `IHostApplicationBuilder` lays Fathom's writable layer over the host's own `Fathom` section and registers a
   `FathomContext` over the built host — *borrowed*, not owned: it never starts, stops or disposes the host. The layer
   sits in a configuration of Fathom's own, which the SDK binds, not in the builder's `ConfigurationManager`: that one
   layers key by key, and a list written over the host's would merge with it by index. `FathomContext.From` builds a
   host of its own; `FathomContext.Over(IHost)` is its other half, and the reason the shell's `Set-FathomContext` and
   the UI's `PUT /configuration/{key}` are the same write to the same provider. The API's accessor is built holding the
   context, so no start order leaves a request without one, and an `IHostedLifecycleService` follows the host's
   configuration from before anything starts.
2. **The server publishes it.** `Fathom.PowerShell.Hosting` opens one runspace named `Fathom` that holds the context, and
   a named pipe of the server's own name. PowerShell's runspace table is the process-wide registry: Fathom adds no
   static of its own. **It opens that runspace first, alone, at start**, before the server accepts a console or opens
   its pool: PowerShell caches an assembly's cmdlets before its providers, so sessions built concurrently from cold can
   come up with the cmdlets and no providers at all -- no `FileSystem`, no drives (PowerShell/PowerShell#28533,
   reproduced on the stock 7.6.5 SDK; the module's own tests open a first session alone for the same reason). A
   `RunspacePool` is safe by itself -- it opens one runspace synchronously and the rest on demand -- but two kinds of
   session opened at once are not.
3. **It never blocks the poller's threads.** The server invokes with `InvokeAsync`, on runspaces with their own thread
   (`ReuseThread`, the pool's default), never `Invoke()` on a request or thread-pool thread. A synchronous invoke parks
   a pool thread while the SDK's UDP continuations queue behind it -- the module's tests needed a raised pool floor
   (`ThreadPoolFloor`) for exactly this -- and in the server that would be poll jitter and false timeouts. The
   thread-pool queue length is one of the server's own health signals.
4. **The module binds to it.** `FathomContexts.Current(runspace)` — the one seam every cmdlet, argument completer and the
   provider already go through — finds the published context when its runspace lives in a process that has one, and
   holds it as **borrowed**: closing the console, or `Set-FathomContext`, never disposes the server's root.
   `Get-FathomContext` says which it is ("attached to Fathom.Server, pid …").
5. **One assembly identity.** The attached runspace imports the module from the server's own folder, so `Fathom.Snmp.Core`
   resolves to the copy already loaded in the default load context and the server's objects are the session's types.
   A different version of the module on `PSModulePath` must not win, so the attach command imports by path. This is
   the one part the spike did not exercise; it is the first thing phase 1c builds and tests.

### The ways in — all but the last into the same process

| Way in | Who it admits | For |
| --- | --- | --- |
| `Enter-PSHostProcess -CustomPipeName fathom` on the server | **Linux and macOS: the server's account alone** -- the pipe is `CurrentUserOnly`, so .NET refuses any other UID, root included (`sudo -u fathom pwsh` is the way in); **Windows**: Administrators and the server's account | the box itself |
| SSH to the server as that account, then the same command (a supported second hop since PowerShell 7.1) | SSH, then the same rule | a workstation; `Enter-FathomServer -HostName core-nms` wraps both hops |
| a console page in the Blazor UI: a terminal component over a runspace the server creates for the session | **off by default**; switched on: OIDC, step-up MFA and the `admin` policy, checked on every command; command-only unless a separate full-trust policy grants more | where there is no shell access |
| a runspace pool inside the server, seeded with the same context and restricted to Fathom's cmdlets (below) | the script's registered owner; **off by default** | rule actions and scheduled scripts |
| not into the process: an **API-backed context**, the module's cmdlets over the REST API with the caller's own token | the API's policies, least privilege | CI and automation, so scripting from a pipeline never needs OS access to the server |

The REST API stays for what is not the attached shell — the UI's data, the CLI, third parties, and the API-backed
context — and is not the attached console's route.
Plain remoting over SSH (`Enter-PSSession -HostName`) would start a new `pwsh` outside the server, which is why the SSH
route ends in `Enter-PSHostProcess`. The server stays on the **latest 7.6 patch** (7.6.10 when checked; Microsoft supports
only the latest patch) because 7.7's SDK targets .NET 11 and the server is on .NET 10 -- not for a longer life: 7.6 and
7.7 both end in November 2028.

### What attaching means for security

An attached runspace is full trust: it can reach everything in the process, every SNMPv3 key and community in memory
included. So:

- the server runs under an account of its own, and its pipe admits as the table above says;
  `POWERSHELL_DIAGNOSTICS_OPTOUT=1` turns off PowerShell's default per-process pipe, leaving only the server's named one.
  PowerShell reads it once, when the type initialises, so it is set in the service's environment (the unit file, the
  container), never in code. On Unix both pipes are sockets in the temporary directory: systemd's `PrivateTmp` hides
  them from a shell outside the unit, and a fixed name in a shared `/tmp` could be taken first by another user -- both
  are tested before phase 1c ships;
- every way in is transcribed: the hosting package logs each command with the identity that ran it (an `ILogger` event
  and an `Activity`), and PowerShell's script-block logging is **turned on** -- it is off by default: `ScriptBlockLogging`
  in the server's own `powershell.config.json` (each `$PSHOME` has its own), and on Windows the event provider
  registered. A logged block can carry a community or a key, so it is logged with protected event logging;
- the browser console is off by default; switched on, it is for the `admin` policy with step-up MFA and short sessions,
  and re-authorizes each command rather than the page -- which does not bound one command that starts a thread or a
  job, so for full trust the boundary is who may open a console, not the per-command check;
- transcripts record what is typed, secrets included: they are kept append-only, readable only by those who may read
  the secrets, and out of logs and traces. A full-trust runspace can switch in-process logging off by reflection, so
  its transcript is a record of what was asked, not proof of what ran;
- **there is no "scripts, but cannot reach the process" tier.** Microsoft documents `ConstrainedLanguage` set by
  configuration as defence in depth, not a boundary, and an allow-list under it is not a boundary it documents; its
  recipe for a restricted session is `NoLanguage` with a hardened command set (no `Import-Module`, no FileSystem
  provider, nothing that starts runspaces, `UseFullLanguageModeInDebugger` off) -- the JEA shape. So the restricted tier
  is command-only, Fathom's cmdlets and no script, and an operator who must script is full trust;
- server-side scripts are registered by an administrator, never sent over the API.

## 14. The order to build it in

Each phase ships on its own and leaves the SDK better for everyone, not just the server. The review split the first
two: as first drawn, phase 1 was most of the product, and it froze keys and schemas before they were designed.

| Phase | What lands | Why then |
| --- | --- | --- |
| **0a — the SDK, for phase 1** | a counted, exported drop on every plane reader (**done 2026-11-30**: `DroppedCount`, `fathom.plane.dropped`, events 1032 and 1033); a tick's outcome and a wide read's per-target failure as data (**done 2026-12-01**: `SnmpVariableSample.Failure`, PHILOSOPHY-APPLIED §5.9ai); the record reader's spill; the samples' `Chunk(size, interval)` (**done 2026-12-01**); one push-sink interface (the stream form); `FathomContext.Over(IHost)` and `builder.AddFathom()` (**done 2026-12-11**) | the server's data path cannot be honest without them, and every SDK user gains them |
| **0b — the SDK, names** | the `Snmp`/`Fathom` type rename (**done 2026-11-29**) and the published names `Fathom.Snmp.*` / `fathom-snmp` (**done 2026-11-30**, CONVENTIONS §6); still open, the wire's `Fathom.Snmp` namespace of PHILOSOPHY-APPLIED §7.3 | settled before new code is written against the old names |
| **0c — the SDK, traps** | traps deserialized on receipt | phase 2's event stream needs it; phase 1 does not |
| **Decisions, beside 0a** | the keys (stable target id, durable series id, tenant in every key, interfaces by `ifName`: §6, §9); the tenancy model; where secrets live (§16); the schema-evolution policy (§15); Orleans now or later (§17, Q6) | each is frozen by the first row phase 1 writes |
| **0.5 — spikes, each with a gate** | Orleans at 50,000 targets on one silo (cold start, memory per activation, storage load, recovery after `kill -9`), if it stays in phase 1; a 72-hour Timescale soak with its jobs running and an hour of late data; recorded histories replayed through the rules; the capacity harness at 10k, 50k and 100k simulated targets | the console spike set the precedent: measure before designing on a number |
| **1a — one node, the engine** | `Fathom.Snmp.Compute` (**started 2026-11-30**: `IFathomAggregate`, `FathomMoments`, `FathomCorrelation`); `Fathom.Rules` (selectors bound once, staleness, `problem_events`); `Fathom.Alerts` (restated state, one fallback channel); `Fathom.Store.Timescale` (durable series, the spill, the importer); availability by ICMP; the inventory as a discovery source with persisted, audited writes; one `Fathom.Server` -- an Orleans silo of one with its reconciler and kept-alive target grains, or one process behind an ownership seam (Q6) -- with Aspire for development | a server for a single site that pages correctly, keeps its history and survives a restart |
| **1b — the UI** | problems, tree, target, onboarding; configuration pages that write only through the persisted, audited store | operators need it, and it adds no state of its own |
| **1c — the console** | the in-process console over the local pipe and the SSH hop | the shell inside, once what it can change is persisted and audited |
| **2 — the estate** | discovery to onboarding, `Fathom.Syslog` and the event stream, topology and weathermaps (and `DependsOn` across parents), `IFathomCompute`'s store decorator with each twin's conformance test | what turns a poller into an NMS |
| **3 — many nodes** | placement by site lookup, rebalancing on join, grain-backed scopes and cross-node live views, the compute role and the cluster decorator, mutual TLS, Patroni/CloudNativePG guidance, the collector role and its push protocol | scale and survival, by configuration |
| **4 — the edges** | RBAC and per-tenant views (the model decided in phase 0), 95th-percentile billing, configuration backup through Oxidized, the browser console and the in-server runspace pool (after RBAC), the API-backed context, ClickHouse, Arrow Flight | depth after breadth |

## 15. Operating it

The proposal as first drawn described a server, not how it is run. These are the chapters the review found missing;
each is a commitment phase 1 makes.

### Testing

The SDK's four layers (CONVENTIONS §7) extend upward, each a gate in CI or in the lab:

| Layer | What it proves |
| --- | --- |
| unit | the problem state machine on a `FakeTimeProvider`; staleness; flapping; the aggregates' merge laws on random partitions (built, §8) |
| replay | recorded histories, replayed through twins and simulated agents, give the expected problem timelines |
| hostile agents | flapping agents, a counter wrap against a reset, an `ifIndex` renumbering, duplicate engine ids, skewed agent clocks -- the peer is not assumed honest (PHILOSOPHY-APPLIED §5.9v) |
| integration | Orleans' `InProcessTestCluster`, TimescaleDB in the existing podman lab, `Aspire.Hosting.Testing` |
| chaos, judged against the SLOs below | `kill -9`, a Patroni failover, a network partition, Alertmanager down, a full disk |
| capacity | 10k, 50k and 100k simulated targets, with a pass/fail gate for every † claim (below) |
| upgrade | a rolling upgrade over a populated database; grain state written by the last release read by this one |
| security | an authorization matrix over every endpoint; the Dynamic LINQ parser fuzzed, since it takes rules from users -- the SDK is on 1.7.4, past CVE-2023-32571 (fixed in 1.3.0) and CVE-2024-51417 (every version below 1.6.0) |

### Schema evolution and migrations

Four parts own schema in one database -- the EF Core inventory, the Timescale DDL, Orleans' scripts and the problem
tables -- so a schema change is one deployment step, run once before the nodes roll: an EF Core **migration bundle**
that carries all four, Timescale's and Orleans' SQL through `migrationBuilder.Sql`. Microsoft's guidance prefers such a
step to migrating at start wherever review, least-privilege credentials, coordinated rollout or high availability
matter, and says not to have every replica migrate from its entrypoint. Two Timescale statements refuse to run inside a
transaction block -- creating a continuous aggregate `WITH DATA`, its default, and `refresh_continuous_aggregate` -- so
each goes in a migration of its own with `suppressTransaction: true` (EF warns when such an operation shares a
migration), or the aggregate is created `WITH NO DATA` and its policy fills it. EF's migration lock, which Npgsql takes
on the migrations history table, is not held across those suppressed operations: one more reason the bundle runs once,
from one place. Changes are expand-then-contract, so a rolling upgrade never meets a schema the old nodes cannot read,
and a rollup changes by version, never by edit (§6).

### Backup and restore

A recovery-point and a recovery-time target for each size of §10's table; continuous archiving with point-in-time
recovery for the database; the configuration exported as YAML, the reviewable logical backup; and a restore drill in
CI. A restore must not bring back stale Orleans membership rows, so the drill restores, clears the membership table,
then starts the nodes. The Data Protection key ring is backed up with the database, or every stored secret is
unreadable after a restore (§16).

### Observability and SLOs

The server measures itself, each measure with a target per size set from the phase-0.5 measurements: poll freshness per
site; drops at every reader (§5); the spill's depth; time from a sample to a problem's change, and from that change to
the alert accepted; targets with no live activation; the thread-pool queue (§13); each node's clock offset; and
the silo certificates' expiry. An always-firing watchdog alert goes to an external dead man's switch, so a server that
cannot alert is noticed by something that is not itself.

### Failure modes

| When | The server |
| --- | --- |
| the database fails over | keeps polling into its spill and evaluating from memory; problems open and alert, and are persisted when it returns; readiness says degraded, not down (§10) |
| Alertmanager is down | alerts through the bounded fallback channel (§7) |
| a site is cut off | the core raises "site isolated" when the collector's heartbeats stop; the site's collector keeps buffering |
| the poller's own uplink is down | its canary targets fail first, and the targets behind them are suppressed, not paged (§7) |
| DNS is down | targets keep their last-known addresses |
| the SSO provider is down mid-incident | a break-glass local administrator, audited, whose every use is itself an alert |
| the silo certificates near expiry | an alert well before, from the SLO above |
| a disk fills | the spill's drop is counted and is a problem, not silence |

### Capacity

A sizing model and a load harness with pass/fail gates come before any number is relied on. For scale: the five-minute
tier kept thirteen months for a million series is about 114 billion rows, so that tier is kept only for what is
billed. Patroni and TimescaleDB on the pollers' VMs would turn compression and refresh spikes into false timeouts, so
from three nodes up they are separate. The claims to measure first:

| Claim (§) | Why it is risky | The gate |
| --- | --- | --- |
| ~16,700 varbinds a second in one socket (§5) | the limit is in-flight slots held by silent targets | 50k simulated targets, 10% silent, `Breaker` on and off |
| 2% of one core per million series (§8) | counts the kernels alone | end-to-end CPU per million series a minute, at 100 and at 1,000 rules |
| 32 bytes a series (§5) | leaves out rule state and the slot map | bytes per series, measured |
| ~113,000 rows a second (§6) | ingest is not the limit: index size at 1.44 billion rows a day, compression and refresh jobs, late inserts | a 72-hour soak with the jobs running, and an hour of late data |
| ~15 s to notice a crash (§9) | reactivation and re-attaching come on top | `kill -9`, then the time until the last target is polled again |
| grain storage and activations at 10⁴–10⁵ (§9) | table load; the burst at cold start | the phase-0.5 spike |
| the pool budget (§10) | several pools a node against 100 connections | connections per node, measured |
| ≈21 GB for 90 days of 100k series (§8) | that is five-minute data; one-minute data is ≈104 GB | the resolution stated with the number |
| DATAS's smaller heap (§5) | traded against pauses on a timeout-sensitive poller | GC pause p99 against false timeouts |
| live views (§12) | each viewer must cost the poller nothing | 50 operators and a wallboard |
| trap de-duplication (§10) | depends on how agents retransmit | a replayed trap storm |

### Time

Samples are stamped by the clock of the node that polled; `For` and `Clear` run on each node's clock; the store buckets
by sample time but refreshes against the database's. So NTP is a requirement and each node's offset is a metric; a
sample beyond a skew limit is flagged; a counter's rate uses the agent's own `sysUpTime` interval where it has one; and
a migrating grain carries absolute UTC deadlines, never a relative timer, and its SNMPv3 engine-time cache.

### Deploying

Devices allow SNMP by manager address, so pollers in Kubernetes need stable egress addresses, and the connection-tracking
table, which holds an entry per target, is sized for the estate. On Linux, .NET's `Ping` without raw-socket rights starts
the `ping` program for every request (on macOS it uses an unprivileged ICMP socket instead), so the service unit grants
`CAP_NET_RAW` (`AmbientCapabilities=CAP_NET_RAW`) and a container adds the capability.

## 16. Secrets, tenancy and licences

- **SNMPv3 secrets are stored encrypted with ASP.NET Core Data Protection** -- which also settles the Native audit's
  finding that `IFathomSecretProtector` is "the data-protection shape without being it" (PHILOSOPHY-APPLIED §7.3). The
  key ring lives in the database, shared by every node (`PersistKeysToDbContext`, from the
  `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` package). Naming a repository switches off the default
  at-rest encryption, so the ring is protected with a certificate or a KMS (`ProtectKeysWithCertificate`, and `UnprotectKeysWithAnyCertificate`
  across a certificate's rotation). Microsoft cautions that Data Protection is not primarily meant for indefinite
  persistence: keys roll every 90 days, and a revoked key makes `Unprotect` throw. So keys are never deleted, a stored
  secret is re-protected under the current key when the ring rolls, and the ring is backed up with the database (§15).
- **What is stored is the derived key, never a passphrase**: RFC 3414 §2.6's Ku, as PHILOSOPHY-APPLIED §5.9af already
  has the directory hold, so a leak yields something that talks SNMP and not words a person reused elsewhere. A remote
  site's collector is given its own site's secrets alone.
- **Rotation is a workflow** per device, with state and a way back: SNMP's own `KeyChange` objects (RFC 3414) where the
  agent supports them, otherwise add, verify, switch, remove. The target id is stable (§9), so a rotation never splits
  history.
- **Secrets stay out of logs, traces and transcripts.** The SDK's structural `ProtectedSecret` guard holds today
  (PHILOSOPHY-APPLIED §5.9g); a console transcript is the case that needs care (§13).
- **Tenancy** puts the tenant in every key and table from phase 1, whatever the model (§17, Q7). Grafana reads through a
  read-only role under row-level security or through a Fathom query API, never the store directly; live streams are
  filtered per tenant; a full-trust console crosses tenants by design, so it is for the installation's operator alone;
  and a shared trap listener cannot tell two tenants' overlapping addresses apart, so each address space gets a
  listener of its own.
- **Licences.** A register of every third-party dependency and the reason for it. TimescaleDB's TSL features are
  accelerators, not requirements (§17, Q1); Grafana (AGPLv3) runs beside the server and is never bundled; LibreNMS's
  definitions (GPLv3) are not bundled (§17, Q4); no vendor MIB ships with Fathom.

## 17. Open questions for the maintainer

1. **History, restated by the check and the review.** Everything §6 leans on -- compression, continuous aggregates, the
   toolkit, retention policies, the job scheduler -- is Timescale's TSL edition, which Azure Flexible Server and
   CloudNativePG's official image do not ship; there Timescale is partitioning and `drop_chunks`. And the TSL forbids
   exposing its DDL to third parties, so a hosted, multi-tenant Fathom needs legal review. The review's answer treats
   the TSL features as accelerators, not requirements: raw data in hypertables (Apache-licensed), five-minute rollups
   computed at the node with `IFathomAggregate` -- which already owns deltas and rates -- and written as rows, hourly
   and daily rollups summed in plain SQL. That runs on the Apache edition and on managed Postgres, turns late data into
   an upsert, and keeps the maths in one place (no store twin to hold to the C#). ClickHouse later, not first: it has
   no EF Core provider, and would be a second database beside the Postgres that the inventory and Orleans need anyway.
   So: rollups at the node (the review's recommendation), Timescale's continuous aggregates on the TSL edition, or
   ClickHouse first?
2. **Multi-site.** A cluster per remote site pushing upstream (the recommendation), or one cluster stretched across sites
   with the WAN risk it carries? Either way the collector role is designed before phase 1's schema is frozen: it polls,
   buffers durably, forwards typed samples and events with their idempotency keys, and pulls its site's configuration
   and secrets from the core, which raises "site isolated" when its heartbeats stop.
3. **Grafana or Blazor for graphs.** Blazor for the operator's work and a target's fixed graphs either way; ad-hoc
   dashboards in Grafana -- reading through a read-only role under row-level security or through a Fathom query API,
   never the store directly, and never bundled (AGPLv3) -- or in Blazor too?
4. **Vendor knowledge.** Build target profiles from the standard MIBs, a `sysObjectID`-to-vendor map and the vendor MIBs
   users supply (the recommendation, which fits "MIBs are types"), or import LibreNMS's definitions? These are GPLv3:
   MPL-2.0 code can flow into a GPL project but not the reverse, so bundling them would encumber the distribution; an
   importer would read a checkout the user supplies, and only after legal advice.
5. **Ways into the server's process.** The local pipe is always there -- for the server's account alone on Linux and
   macOS, for it and Administrators on Windows. The browser console and the script pool are now off by default (§13);
   is the SSH hop on by default (it opens no door beyond OS access), or switched on per installation? And, since no
   documented boundary separates "may script" from "may reach the process", is the restricted tier command-only (the
   recommendation), or dropped?
6. **Orleans in phase 1, or in phase 3?** The proposal runs phase 1 as an Orleans silo of one, so the server is never
   rebuilt to become a cluster. The review would defer it: phase 1's users would take on Orleans' permanent constraints
   -- grain keys, `ServiceId`, serializer ids -- before identity, tenancy and sites are designed, plus a burst of
   activations at cold start and harder tests; and since `Fathom.Snmp.Compute` and `Fathom.Rules` are Orleans-free
   already, only target ownership and problem storage would move later, behind an ownership seam phase 1 defines. Either
   way the 50,000-target spike of phase 0.5 gates it, and the Orleans tables get a schema and a pool of their own.
7. **Tenancy.** Is an environment the tenant, isolated by row-level security on a tenant id in every table -- or does
   each tenant get a schema of its own? And are managed-service providers an audience? If so, tenancy is a phase-0
   decision, a shared trap listener cannot tell two tenants' overlapping addresses apart (a listener per address
   space), and the TSL's third-party clause becomes a legal question.
8. **How a tier adds its section to the one configuration.** Core binds `Fathom` strictly and owns every section, so
   `Fathom:Silo` is refused today, and Store, Ldap and the server have nowhere to put a setting. *Direction (the
   maintainer, 2026-11-30): the way .NET configures a library it hosts* — the options pattern: a tier claims its section
   where it registers itself (`AddFathomStore()` claims `Store`; `AddFathomServer()` claims `Silo`, `History`,
   `Console`) and binds it with the framework's own `BindConfiguration` and `ValidateOnStart`, strictly within it; the
   root's strict check refuses only what no claimed section covers, so a typo still fails, and the schema and the pair
   tests see every section. *Built:* `[FathomSection("Name")]` on the options type and `AddFathomSection<TOptions>`
   (CONVENTIONS §2b), first used by the store's `Fathom:Store`; the server's sections follow the same path. Still to
   settle: what a face that loads no tier — the CLI reading a server's file — does with a section nobody in its process
   claims; today it is refused, naming it.

## 18. What the 2026-11-30 check changed

Each claim was read against the vendor's current documentation, source at a release tag, or package feed; the claims
about Fathom's own code were read at their sites on `main`; and the compute claims were compiled and run. What changed:

| § | Was | Is |
| --- | --- | --- |
| 2 | Checkmk's default is again classic net-snmp (werk 18906) | Community runs net-snmp; commercial polls in-process. 18906 is the ClickHouse werk |
| 2, 3 | Alertmanager brings HA for free | every alert to every instance, firing alerts re-sent until resolved |
| 2 | LibreNMS shells out; Enlinkd needs a restart; Zabbix 7.4 current | by default; restarts its own daemon; 8.0 LTS shipped 2026-11-05 |
| 2 | the dual-stack socket set, unqualified | on macOS and Windows its ephemeral port could collide with an IPv4 socket's; fixed in `SnmpSockets.BindEphemeral` |
| 5 | `Vector<T>`/`Vector512` + `ExtractMostSignificantBits` | `Vector128/256/512`; `Vector<T>` has none |
| 5 | `TensorPrimitives` as if in the box | a package; no variance or EWMA primitive; `StdDev` is population |
| 6 | the Apache edition lacks compression, aggregates, toolkit | and retention policies and the scheduler -- the "no leader" plan holds on TSL only |
| 6 | TSL: do not resell as a service | also no third-party DDL access via a wrapper; multi-tenant needs legal review |
| 6 | Tiger Data's retention post (Oct 2026) | that page is gone; the rule is in Tiger's docs (`start_offset` < `drop_after`) |
| 8 | `IFathomAggregate.Of(span)` on the shared contract | `Of` is each aggregate's own; correlation reads two series |
| 8 | `FathomCorrelation` as raw sums (n, Σx, Σy, Σxy, Σx², Σy²) | centred co-moments; the raw form is 0 at 10⁹ (measured, and pinned by tests) |
| 9 | failure noticed in ~15 s | ~15 s for a crashed process; a lost host or partition can exceed a minute |
| 9 | drain migrates the node's grains | only those with queued requests; the host calls `MigrateOnIdle` itself |
| 9 | upgrades roll within a major | checked per release: 10.3.1 → 10.4.0 changed argument wire ids |
| 10 | providers "take the same data source" by `ConnectionName` | a separate pool unless `DataSource` is set in code; Orleans' tables are our DDL |
| 10 | `MapDefaultEndpoints`; Aspire 13.3, Kubernetes deploy preview | Development-only, so the server maps its own health; Aspire 17, Kubernetes stable |
| 12 | Fluent UI Blazor has no charts, so wrap Plotly | v5 ships a charts package; Plotly only for a chart it lacks |
| 13 | `Get-SnmpTarget`, `Set-FathomConfiguration` | neither exists; `Get-FathomContext`, `Set-FathomContext` |
| 13 | the pipe admits the account and administrators | on Linux and macOS, the account's UID alone |
| 13 | script-block logging "stays on" | off by default: turned on, with protected event logging |
| 13 | an allow-list under `ConstrainedLanguage` is the boundary | not a documented boundary: the restricted tier is command-only |
| 13 | stay on 7.6.x, the LTS to 2028 | the latest 7.6 patch, for its `net10.0` target; 7.7 also ends in 2028 |
| 13 | (absent) | the published runspace opens first and alone (#28533); never a synchronous invoke on a pool thread |

Unchanged and confirmed: the Orleans membership, reminder, placement-filter, TLS, configuration-provider and silo-metadata
facts; Npgsql COPY and multi-host failover; EF Core keyless views; `Microsoft.Extensions.Caching.Postgres`; Postgres's
missing unsigned 64-bit type; ASP.NET Core 10's OpenAPI 3.1, YAML, `AddValidation` and `TypedResults.ServerSentEvents`;
Blazor's circuit persistence; `QuickGrid` virtualisation; DATAS; `Channel.CreateUnboundedPrioritized`; NRules' open
time-window issue; Prometheus's `rate()`; Zabbix's proxy groups, HA and 8.0 CEP; PRTG's failover cluster; the PowerShell
custom pipe and `Enter-PSHostProcess -CustomPipeName`; Arrow .NET's missing kernels; and the arithmetic.

## 19. What the 2026-11-30 architecture review changed

An independent critique read the proposal against PHILOSOPHY-APPLIED, CONVENTIONS and the SDK's source. Every claim it
made about Fathom's own code was read at its site before it was taken, and every outside fact it marked for checking was
checked against the vendor's source or documentation. What it changed:

| § | Was | Is |
| --- | --- | --- |
| 1, 6, 9 | a dense series id rebuilt on recompose, stored as history's key; the site in the grain key | a durable `series_id` from a `series` table; a stable target id, never the SDK's identity, which includes the credential (§5.9aa); the site looked up at placement; interfaces keyed by `ifName` |
| 1, 11, 13 | "one code path" for the tree, the plane, the console and configuration writes | true for what the cluster shares; writes, live views and browsing across nodes are designed (§11) |
| 2, 7 | maintenance a cascading word "like `Timeout`"; LLDP parents; `DependsOn` described two ways | a suppress policy with a schedule and an audit trail; `DependsOn` names rules, and topology (oriented, last-known-good) or a policy names parents |
| 2, 14 | the inventory as an `IConfigurationProvider` | through the discovery seam: 15.1 s to bind and 16.6 s to reconcile 20,000 rows, against 6 ms and 1.4 s discovered |
| 3 | only `Fathom.Cluster` references Orleans; the SDK's ASP.NET package depends on the rules | surrogates keep Orleans out of Compute and Rules; the server's endpoints in `Fathom.Server.AspNetCore` |
| 4 | the SDK's scheduler, PDUs batched across targets, the evaluator under the plane | each target's own poll (§5.9a); one PDU goes to one agent; the evaluator is a plane reader (§5.9e) |
| 5 | structure-of-arrays columns per poll group, written without a lock; vector kernels first | per-target state with one writer; scalar first, kernels where a profile shows a gain |
| 5 | one batch per group tick; a counted drop assumed | no batch-sink contract (§5.9ac); the monitor's reader counted nothing -- counted drops (done the same day), a failed tick as data (done 2026-12-01) and a lossless spill are phase 0a |
| 5, 7 | `Channel.CreateUnboundedPrioritized` for alerts | Alertmanager by restated state; one bounded fallback |
| 6 | "only the write path changes"; `sum(delta) / 3600`; numbers only | a new schema and an importer; `sum(delta) / sum(elapsed)`; text and enums stored on change |
| 6, 10 | idempotent DDL at every node's start under `pg_advisory_xact_lock` | a migration bundle as a deployment step; two Timescale statements cannot run in a transaction |
| 6 | (absent) | late data: the replayed range refreshed; the compressed-chunk decompression limit |
| 7 | a selector run on every sample, comparing a rendered label | selectors bound once per series; typed conditions |
| 7 | (absent) | silence as a state; `problem_events`; flapping and mass outage; why this is not the declined rules engine |
| 8 | `AggregateAsync<TAggregate, TResult>`; `KeyValuePair<string, …>`; `FathomSeriesQuery` undefined; Arrow inside grain calls | `AggregateAsync<TAggregate>`; `(FathomSeries, TAggregate)`; a query in the SDK's words; Orleans' own serialization between nodes |
| 8 | (absent) | the merge laws tested on random partitions (built) |
| 9 | a reminder per target | a reconciler; `KeepAlive` on the heartbeat timer, since an idle grain is collected after 15 minutes; rebalancing on join |
| 10 | Orleans on the shared data source; "the schema" never changes; readiness tied to the database; `HybridCache` | Orleans on a pool and schema of its own; a schema-evolution policy; degraded, not down; no distributed cache |
| 13 | the browser console and the script pool on by policy | off by default; an API-backed context for automation; transcripts handled as secrets |
| 14 | phases 0–4, with phase 1 most of the product | 0a, 0b, 0c and the decisions; 0.5 spikes with gates; 1a, 1b, 1c; ICMP in phase 1 |
| 15, 16 | (absent) | testing, migrations, backup, SLOs, failure modes, capacity, time and deployment; secrets, tenancy and licences |

Left to the maintainer: Orleans in phase 1 or phase 3 (Q6), the tenancy model (Q7), and rollups at the node or in
Timescale (Q1). Not taken: moving the MPI section to an appendix -- it is already the record of something rejected --
and cutting the link grains and the compute role, which stay in §8 as later work behind the same seam.

## Sources

Products: Zabbix 7.0 proxies and HA, triggers, SNMP traps, network discovery, authentication, and the 7.0 and 8.0
"what's new" (zabbix.com/documentation); LibreNMS features, distributed poller, dispatcher, metric storage,
auto-discovery, alert rules, authorization (docs.librenms.org); Checkmk distributed monitoring, metric backend, Event
Console, managed edition and werks 18906, 14223, 20124, 11929 (docs.checkmk.com, checkmk.com/werk); OpenNMS Horizon 36
alarms, notifications, configuration backup, flows and Enlinkd (docs.opennms.com); PRTG failover cluster, data
retention, triggers, SSO, API v2 (paessler.com); Prometheus storage, Alertmanager, multi-target exporter
(prometheus.io).

Storage: Npgsql COPY, `NpgsqlBinaryImporter`, failover and load balancing (npgsql.org); EF Core efficient updating,
channels, resilience, .NET 10 `AsyncEnumerable` (learn.microsoft.com); hypercore, columnstore policy, hierarchical
continuous aggregates, retention with aggregates, UddSketch, counter aggregation, two-step aggregation, editions, and
the CloudNativePG integration (docs.timescale.com, tigerdata.com, github.com/timescale/timescaledb-toolkit) and Tiger
Data's "How retention policies silently break continuous aggregates"; ClickHouse's .NET driver 1.0, TTL, rollup
materialized views, codecs, aggregate combinators (clickhouse.com); QuestDB's .NET client and materialized views; the
InfluxDB 3 C# client and retention; VictoriaMetrics' OpenTelemetry and remote write; Prometheus remote write 2.0 and
OTLP; Kusto ingestion and materialized views; DuckDB 2.0 and DuckDB.NET; OpenTelemetry's cardinality limits;
RFC 2578 §7.1.6; RRDtool's `rrdcreate`; Patroni (github.com/vitabaks/postgresql_cluster).

In-node: what's new in .NET 10 and 11 (runtime, libraries), "Performance Improvements in .NET 10", the experimental
diagnostics overview, channels, DATAS, networking runtime configuration, Native AOT for ASP.NET Core, QUIC, gRPC
performance (learn.microsoft.com, devblogs.microsoft.com); dotnet/runtime pull request 124374 and issues 753 and 101036;
dotnet/orleans issue 11526; Apache Arrow for .NET (github.com/apache/arrow-dotnet); MessagePack-CSharp.

Compute: MPI.NET on NuGet and github.com/microsoft/MPI.NET; Microsoft MPI release notes; the `BinaryFormatter` removal
in .NET 9; the MPI Forum's MPI 5.0 ratification and ABI chapter; MPICH 5.0; Open MPI's ULFM and its SC25 BOF; Kubeflow
Trainer; Orleans stateless workers, request scheduling, external tasks, placement and broadcast channels; DataFusion
bindings; .NET for Apache Spark 2.4; Ray's cross-language support; Durable Task SDKs; Dapr 1.17; ML.NET 6.0 and
`LocalizeRootCause`; `TensorPrimitives.Sum`; ComputeSharp.

High availability: Orleans cluster management, migration guide, timers and reminders, placement filtering, grain
directory, grain versioning, dashboard, TLS, Kubernetes deployment, Aspire integration, shutdown and stream providers
(learn.microsoft.com/dotnet/orleans), and the Orleans 10.3 and 10.4.1 releases and sources (`ClusterMembershipOptions`,
`IClusterMembershipService`, `ReminderOptionsDefaults`, `AdoNetClusteringSiloOptions`); the Orleans Durable Jobs,
Journaling, ADO.NET streaming and clustering packages; `Microsoft.Extensions.Caching.Postgres`; Microsoft Garnet; the
generic host, HybridCache, EXTOBS0001 and Aspire service defaults and 13.3 (learn.microsoft.com, aspire.dev);
Kubernetes source IP; MetalLB; RFC 3584.

Server and shell: Aspire's Orleans integration and Aspire 13 (aspire.dev); microsoft/RulesEngine; NRules and its issue 49;
Prometheus alerting rules; ASP.NET Core 10 release notes, `TypedResults.ServerSentEvents`, SignalR streaming, Blazor
render modes; Fluent UI Blazor on NuGet and the Aspire dashboard's `PlotlyChart`; `Enter-PSHostProcess`, PowerShell 7.6's
what's new, SSH remoting, constrained runspaces, the support lifecycle, and `Microsoft.PowerShell.SDK`.
