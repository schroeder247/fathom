# Fathom Server — a design proposal

*2026-11-29. A proposal, not a description: nothing here is built yet. It is drawn from six research passes — the current
state of Zabbix, LibreNMS, Checkmk, OpenNMS, PRTG and the Prometheus stack; long-term time-series storage from .NET;
distributed evaluation, rules, ASP.NET Core, Blazor and PowerShell hosting; the in-process primitives of .NET 10; the
compute tier, MPI included; and high availability with Orleans 10 — and from a spike of the in-process console. The
sources are listed at the end; a claim the research could not confirm against current documentation, or an estimate, is
marked †.*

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
- **The BCL and Microsoft's packages first, at their fastest.** `TensorPrimitives` and the `Vector` types for
  evaluation, channels for fan-out, Orleans for distribution, EF Core and Npgsql for storage, Microsoft.Extensions.
  Resilience for retries, ASP.NET Core minimal APIs and OpenAPI, Blazor and Fluent UI, the PowerShell SDK, Aspire for
  composition. A hand-roll needs the reason at the site, as everywhere else.
- **One code path from one node to a cluster.** A single machine is a cluster of one: the same grains, the same
  providers, the same `Program.cs`; only configuration says how many there are (§10).
- **Operations and calculation are different kinds of work.** Orleans owns *operational* work — which node polls a
  target, where its state lives, what survives a failure. *Calculation* runs where its data is — in a node's vector
  kernels, in the target's grain, in the store, or fanned out — behind one evaluation API (§8).
- **`Snmp` names what SNMP defines; `Fathom` names the rest.** A target, a value, a varbind, a poll on the wire and a
  trap keep the `Snmp` prefix; the server's own concepts — compute, rules, problems, alerts, the cluster — are
  `Fathom*`, and none of them is called a *notification*, which in SNMP is a trap or an inform (RFC 3416).
- **One configuration, every source.** The server reads the same `Fathom` section the SDK does (CONVENTIONS §2b): its
  own words are sections of the same graph, so one `fathom.yaml` configures a node, SDK and server together, and every
  key layers from the sources .NET layers — a file, the container's environment (`Fathom__Silo__Role=collector`), a
  mounted secret, the command line — with the framework's precedence. Libraries it hosts keep their own sections
  (`Orleans:`, `ConnectionStrings:`).
- **Every face is the same components, and the shell runs inside.** The Blazor page, the REST endpoint and the CLI
  resolve the same interfaces from the same container; a PowerShell console on the server is a runspace in the server's
  own process, acting on its live tree, plane, problems and configuration — not a REST facade over copies (§13).

## 2. Where Fathom stands against the products

### What Fathom already does better

1. **The wire.** One dual-stack socket set for every target, replies matched by request id *and* source address, the
   branches due together sent in one PDU, GETBULK by default, a token bucket and an in-flight limit per target.
   LibreNMS shells out to net-snmp; Checkmk's default is again its classic backend running net-snmp commands; Zabbix
   moved only some items to its asynchronous pollers.
2. **MIB-native types.** SMI parsed at run time (LibreNMS's 4,835 modules import), generated row types and enums, and
   counter rates that tell a wrap from a reboot by `sysUpTime` and `ifCounterDiscontinuityTime` — which Prometheus's
   `rate()` cannot, treating every decrease as a reset.
3. **Live hierarchical configuration.** A changed policy, cadence or target recomposes only the nodes it touches,
   without restarting a reader, and every setting says where its value came from. LibreNMS's dispatcher and OpenNMS's
   Enlinkd need a restart for changes of their own.
4. **An embeddable stream.** One poll serves any number of consumers; a twin answers SNMP for a fragile agent; recorded
   history replays as a simulated agent; the poller emits its own metrics and traces.
5. **A migration path.** Templates derived from a walk import into a real Zabbix 7.4 and into Prometheus (the lab
   tests both), so a Fathom server can run beside the NMS it replaces.

### What a credible NMS server still needs

| # | Gap | What the leaders do | The Fathom answer |
| --- | --- | --- | --- |
| 1 | **A stateful problem engine** | open, acknowledge, resolve; hysteresis and `for` periods (Zabbix recovery expressions, PromQL `for`) | a typed rule record over a vector pre-filter and a scalar state machine (§5, §7) |
| 2 | **Suppression** | dependencies, maintenance, inhibition (Zabbix, LibreNMS, Alertmanager) | maintenance as a cascading policy word, like `Timeout`; parents read from the LLDP graph, not typed by hand |
| 3 | **Notification routing** | escalation steps, duty schedules, grouping, many channels | `IFathomAlertChannel` over `IHttpClientFactory` with the standard resilience handler; Alertmanager's v2 API as the first channel, which brings grouping, silences and HA for free |
| 4 | **Long-term history with rollups** | Zabbix trends on TimescaleDB, RRD consolidation, Thanos/Mimir downsampling | a TimescaleDB sink (§6); never a TSDB of our own |
| 5 | **A system of record for targets** | hosts in a database the UI edits, with an audit trail | an EF Core-backed `IConfigurationProvider`: the tree already reconciles when its configuration changes, so an edit in the UI is a live recompose |
| 6 | **Discovery to onboarding** | discovery actions link templates and groups (Zabbix); auto-add from xDP/OSPF/ARP (LibreNMS) | identification (`sysObjectID`, `sysORTable`) feeds `When` policies; found targets are written through gap 5; duplicates merge by chassis id or engine id |
| 7 | **Distributed pollers** | proxy groups that rebalance (Zabbix 7), poller groups, OpenNMS Minions | Orleans (§9): a grain per target, placed on a poller in the target's site |
| 8 | **Server HA** | active/standby (Zabbix 6+), clustered Alertmanager | the same Orleans cluster over replicated Postgres: no single server to fail (§10) |
| 9 | **An operator UI** | dashboards, graphs, maps | Blazor for the operator's work (§12); Grafana over the history store for ad-hoc dashboards |
| 10 | **Topology maps and weathermaps** | LLDP/CDP topology (Checkmk 2.3+), several map kinds (LibreNMS) | the LLDP/FDB/ARP links as a graph; a weathermap is that graph with `FathomAnalysis`'s rates on its edges |
| 11 | **Event management** | syslog beside traps, correlation (Checkmk Event Console, OpenNMS, Zabbix 8 CEP) | an RFC 5424/3164 syslog listener on the existing socket layer; a trap's severity and text from its `NOTIFICATION-TYPE`; deduplication by reduction key over `Windows` |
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
  Compute[Fathom.Compute<br/>series ids, vector kernels, mergeable aggregates, Arrow]
  Rules[Fathom.Rules<br/>rule record, state machine, problems]
  Alerts[Fathom.Alerts<br/>channels: Alertmanager, webhook, mail]
  Tsdb[Fathom.Store.Timescale<br/>Npgsql COPY, rollups, store-side aggregates]
  Inventory[Fathom.Inventory<br/>EF Core configuration provider, audit]
  Syslog[Fathom.Syslog<br/>RFC 5424/3164, Pipelines]
  ClusterAbs[Fathom.Cluster.Abstractions<br/>grain interfaces]
  Cluster[Fathom.Cluster<br/>grains, site placement, membership sweep — Orleans]
  AspNet[Fathom.Snmp.AspNetCore<br/>API groups, OpenAPI, SSE, policies]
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
  AspNet --> Rules
  Components --> AspNet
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
`Fathom.Compute` and `Fathom.Rules` reference none of them, so evaluation runs in-process, in the shell, in tests and
inside a grain alike. Aspire's service defaults belong to `Fathom.Server` alone — a library never calls them.

## 4. The running shape

```mermaid
flowchart LR
  subgraph Silo["Each node: one process, one Orleans silo"]
    G["target grains<br/>which series a target owns"] -->|activate: attach| S["the SDK's scheduler<br/>one socket set, batched PDUs"]
    S --> E["the evaluator<br/>series columns, vector kernels"]
    E --> F["state machine<br/>For / Clear / DependsOn"]
    F --> Pr[(problem state<br/>grain storage)]
    E --> P[data plane<br/>batches per tick]
  end
  P -->|Wait channel| T[(TimescaleDB<br/>raw, 5m, 1h, 1d)]
  P -.->|best effort| O[OTLP → Grafana / Prometheus]
  Pr --> N[Fathom.Alerts<br/>prioritized, rate-limited]
  T --> C[compute: in the store,<br/>or fanned out — §8]
  T --> API[minimal APIs<br/>OpenAPI 3.1, SSE]
  Pr --> API
  API --> B[Blazor operator UI]
  SH["PowerShell attached<br/>in the node's process"] -->|the same instances| E
  SH --> Pr
  SH -->|Set-FathomConfiguration| G
  Traps[traps, informs, syslog] --> P
```

Orleans decides **who** polls a target and where its problem state lives; the SDK keeps deciding **how** it is polled
and evaluated. A grain's activation attaches its target to the node's own scheduler — one UDP substrate, PDUs batched
across targets, only what is due — and its deactivation detaches it. The grain owns *which* series belong to its target;
the node's evaluator owns their arrays, so per-series state is never an object per series (§5).

## 5. The engine inside one node

The network is not the limit: a million series polled each minute is about 16,700 varbinds a second, which packed into
PDUs is a few thousand datagrams — well within one socket †. What limits a node is the cost of evaluating each sample
and the memory each series holds. Three places in today's code show it: `FathomAnalysis.RateAsync` builds a string key
and hashes it for every sample; `Fathom.Snmp.Analysis` keeps one ML.NET prediction engine per series, which runs out of
memory first at 10⁵–10⁶ series †; and each exchange allocates a waiter, a `TaskCompletionSource` and a reply copy —
fine at this rate, worth pooling later.

1. **A dense integer id for every series**, assigned when the tree is composed: a `FrozenDictionary` from key to id,
   rebuilt and swapped on recompose like the SDK's other frozen snapshots. Evaluation state is held as structure-of-
   arrays per poll group — `double[]`, `ulong[]`, `long[]` columns — whose only writer is the poll's own continuation,
   so it needs no lock. No hashing and no allocation per sample, and the collector marks a few reference-free arrays
   instead of a million objects. Everything below stands on this.
2. **Vector kernels over the columns.** `TensorPrimitives` (generic since .NET 9, with `Average`, `StdDev` and some
   seventy more in .NET 10) computes deltas, rates, EWMA means and variances, z-scores and rollups for a whole group at
   once — two to eight times faster for `double`, bounded by memory bandwidth †. One vectorized EWMA z-score kernel
   replaces the per-series ML.NET engines (from kilobytes to about 32 bytes a series †); ML.NET stays as an opt-in
   detector for series that earn it.
3. **Rules as a vector pre-filter and a scalar state machine.** `Vector<T>`/`Vector512` comparisons against the
   thresholds give a bitmask (`ExtractMostSignificantBits`); hysteresis is two thresholds and two masks. Only the ids
   that crossed enter the pending/firing state machine, which `TimeProvider` times. Exact percentiles over a short window
   sort a copy; long windows are the store's (§6).
4. **Channels carry batches.** The plane hands each sink one batch per group tick, not one item per sample; a bounded
   `Wait` channel for the record, `DropOldest` with a counted `itemDropped` for best-effort sinks, and
   `AllowSynchronousContinuations` off so a slow sink never runs on the poller's thread. Alerts go through
   `Channel.CreateUnboundedPrioritized` — critical first in an alert storm — throttled per receiver by a
   `PartitionedRateLimiter`.
5. **The runtime as it ships.** Server GC with DATAS (on by default since .NET 9; a working set over 80% smaller for
   a few percent of throughput in TechEmpower), the JIT with Dynamic PGO, ReadyToRun only for startup. Measured with
   BenchmarkDotNet for the kernels, `dotnet-counters` beside `FathomMetrics`, `dotnet-trace` and `dotnet-gcdump` — and
   loaded by Fathom's own twins and simulated agents, which no other NMS can do to itself.
6. **The network, only where a profile says so:** `SendToAsync` with a cached `SocketAddress` (the receive side already
   reuses one), pooled `IValueTaskSource` waiters in place of a `TaskCompletionSource` per exchange, an experiment with
   inline socket completions, and more sockets (`SnmpExchangeOptions.Sockets`, one receive loop each) before anything
   cleverer.

**What looks attractive and does not fit.** io_uring is not in .NET 10 or 11 (the attempt closed unmerged in April 2026,
"not beating epoll yet"); `recvmmsg`/`sendmmsg` have no target release, and a P/Invoke would be a hand-roll nothing
measured justifies. TPL Dataflow and Rx are a second stream model beside `IAsyncEnumerable` (PHILOSOPHY-APPLIED
§5.4). `Parallel.ForEachAsync` does not poll — the schedule is the contract and polling waits on I/O. Native AOT does
not fit the server (Blazor Server, PowerShell hosting and the Roslyn MIB compiler need dynamic code, and Orleans still
needs trimming workarounds) but does fit the CLI or a poller-only process. `Tensor<T>` is a view, not the hot-path
store; plain arrays with span kernels are leaner. A second serializer between nodes when Orleans already is one is just
a second serializer.

## 6. History

**TimescaleDB is the system of record; ClickHouse is the scale-out alternative behind the same sink; OTLP is a side
channel, never the store.**

- **Why not ingest speed.** A million series polled every minute is about 16,700 rows a second; every candidate
  handles that (Timescale's own benchmark loads ~113,000 rows/s with eight COPY workers). What decides is rollup
  semantics, how naturally .NET queries it, licensing and operations — and Timescale keeps the store EF Core, which
  `Fathom.Snmp.Store` already is: reads stay LINQ ending in `AsAsyncEnumerable()`, only the write path changes.
- **Writing.** Npgsql's binary COPY into a staging table, then `INSERT … ON CONFLICT (series_id, at) DO NOTHING`, so a
  retried batch is idempotent; batches come from a public `Batches(count, interval)` operator lifted out of
  `FathomSampleStore` (.NET 10's `AsyncEnumerable.Chunk` batches only by count); retries, a breaker and a timeout from
  Microsoft.Extensions.Resilience; the series id of §5 is the table's key.
- **Rollups and retention are configuration**, rendered to idempotent DDL: hypertables, columnstore compression
  (segmented by series), hierarchical continuous aggregates raw → 5 m → 1 h → 1 d, and a retention policy per tier.
  Timescale's own job scheduler runs them, so the server needs no leader for it (§10). Raw retention must stay longer
  than the aggregates' refresh window: a retention policy that overlaps it deletes buckets without a word (Tiger Data,
  October 2026).
- **Counters at the edge.** Rates are computed by the node, which knows a wrap from a reset; each row keeps the raw
  value, the delta and the rate. Rollups sum deltas (an hour's average rate is `sum(delta) / 3600`) and keep the maximum
  rate — RRDtool's AVERAGE and MAX, in SQL.
- **Billing is exact.** 95th-percentile billing is `percentile_disc(0.95)` over a month of the five-minute rollup —
  about 8,640 rows an interface. An exact percentile does not merge across partitions, so it runs where the month lives;
  keep that tier thirteen months.
- **Queries.** The aggregates map as keyless EF entities (`ToView("snmp_5m")`), so a graph's data is a LINQ query over
  `Rollups5m` returning `IAsyncEnumerable`; Timescale's hyperfunctions compose through `FromSql`.
- **Back-pressure.** The pull of `IAsyncEnumerable` is the back-pressure for one sink; several sinks get the bounded
  channels of §5. A local SQLite `Fathom.Snmp.Store` spills an outage longer than the buffer.
- **Caveats.** Compression, continuous aggregates and the toolkit are under the Timescale License: free to self-host,
  not to resell as a database service. Azure's Flexible Server ships only the Apache edition, without them — and so,
  most likely, does CloudNativePG's official TimescaleDB image (`timescaledb-oss`), so a Kubernetes install checks
  `timescaledb.license` and may need a community image †. Postgres has no unsigned 64-bit integer, so a Counter64 is
  stored reinterpreted or as `numeric`; ClickHouse's `UInt64` is native, one reason it is the alternative past a
  million series.

## 7. Rules and problems

Keep `System.Linq.Dynamic.Core` as the predicate language — PHILOSOPHY-APPLIED records it as the deliberate choice —
and add what no engine provides over a stream: **state**. A rule is a record shaped like a Prometheus alerting rule:

```yaml
Fathom:
  Rules:
    interface-down:
      Where: Object.Name.StartsWith("ifOperStatus") && Value.Text == "down"
      For: 00:02:00              # pending until it has held this long
      Clear: 00:05:00            # and resolved only after it has not held this long
      Severity: major
      DependsOn: [ upstream-down ]
      Channels: [ noc ]          # where its alerts go
```

- **Two stages.** A threshold rule compiles to the vector pre-filter of §5; a rule the pre-filter cannot express (text,
  a comparison across objects) is evaluated per sample by the compiled predicate. Either way, what passes enters one
  state machine keyed by rule and instance, timed by `TimeProvider` (so a test drives it with `FakeTimeProvider`):
  pending → firing → resolved, with acknowledgement and suppression as state too.
- **Where the state lives.** In the target's grain storage, so a firing problem survives the node that saw it (§9); on a
  single node, the same grain on the same storage.
- **Dependencies come from the graph.** A target whose upstream neighbour (by LLDP) is down is suppressed, not paged;
  nobody types a parent by hand.
- **Maintenance is a policy word**, cascading from environment to scope to target like `Timeout`, with a window.
- **Microsoft RulesEngine** (6.0, July 2026) is a JSON-workflow wrapper around the same Dynamic LINQ parser, with no
  notion of time or state; it earns a place only if non-developers must write nested AND/OR rules as JSON. **NRules** is
  Rete forward-chaining with compiled C# rules — good for correlation, but its time-window support has been an open
  issue since 2017.

## 8. Compute: operations on Orleans, calculation where the data is

The split the server is built on: Orleans runs the *operational* work, and calculation runs where its data already is.
Every evaluation workload a monitoring server has falls into one of three shapes, and none of them is the shape MPI is
for:

| Workload | Its shape | Where it runs |
| --- | --- | --- |
| per-series evaluation: rates, thresholds, anomaly scores | partitioned by series | the node's vector kernels, for the series its grains own (§5) — about 2% of one core per million series a minute † |
| rollups, percentiles, top-N | a mergeable aggregate: partial → combine → finalize | **pushed down to the store**: Timescale's two-step aggregates (`stats_agg`, `uddsketch` → `rollup`, `counter_agg`) or ClickHouse's `-State`/`-Merge`; exact percentiles there too (§6) |
| correlation | mergeable, but only along topology edges — all pairs of 100k interfaces is 5×10⁹ meaningless pairs | historically, `corr(stats_agg(y, x))` in the store over the 5-minute rollup; live, a *link grain* keyed by the LLDP edge, adding both ends' running sums |
| root cause over the graph | a graph of 10⁵–10⁶ nodes | one in-memory adjacency (`FrozenDictionary`) in one grain; a breadth-first walk from the firing problems takes milliseconds |
| forecasting, capacity planning, multivariate anomalies | embarrassingly parallel per series, or one site's matrix | nightly over the hourly and daily rollups, `Parallel.ForEachAsync` on one node; fanned out over a compute role only if the night runs out |
| heavy batch: re-computing rollups, training, what-if simulations | the store's own refresh; one large node; independent scenarios | `refresh_continuous_aggregate`; a node reading Parquet through DuckDB (100k series × 90 days ≈ 21 GB of doubles †); scenarios as stateless-worker grains or Kubernetes Indexed Jobs |

### Written once, placed anywhere

Calculation is written against one seam and placed by composition:

```csharp
// A partial aggregate is a number you can add: the associativity a reduce needs, stated in the BCL's generic math.
public interface IFathomAggregate<TSelf, TResult>
    : IAdditionOperators<TSelf, TSelf, TSelf>, IAdditiveIdentity<TSelf, TSelf>
    where TSelf : IFathomAggregate<TSelf, TResult>
{
    static abstract TSelf Of(ReadOnlySpan<double> values);         // TensorPrimitives inside
    TResult Result { get; }
}
// FathomMoments, FathomCorrelation (n, Σx, Σy, Σxy, Σx², Σy²), FathomQuantileSketch (UddSketch-compatible), FathomTopN<TKey>

public interface IFathomCompute
{
    ValueTask<TResult> AggregateAsync<TAggregate, TResult>(FathomSeriesQuery query, CancellationToken cancellationToken = default)
        where TAggregate : IFathomAggregate<TAggregate, TResult>;
    IAsyncEnumerable<KeyValuePair<string, TResult>> AggregateBySeriesAsync<TAggregate, TResult>(FathomSeriesQuery query, CancellationToken cancellationToken = default)
        where TAggregate : IFathomAggregate<TAggregate, TResult>;
}
```

`AddFathomCompute(compute => compute.Store().Cluster().Node())` composes decorators, each passing on what it cannot do:
**Store** renders SQL through `FromSql` when the aggregate has a store twin; **Cluster** sends the *query* — never data,
never code, since every node has the assemblies — and each node's grains fold their own windows, pre-aggregated per node
and combined once; **Node** runs the kernels over the columns. On a single node, the cluster decorator is a pass-through.
Between nodes and to the cold tier the exchange format is **Apache Arrow** (`RecordBatch` of series, time, value, delta,
rate): IPC bytes inside a grain call, Flight over ASP.NET Core for bulk. Arrow for .NET has no compute kernels of its
own, so the kernels are `TensorPrimitives` over its `DoubleArray.Values`. The live plane stays records: Arrow pays off at
thousands of rows, not one.

**Orleans' limits, designed around.** A grain activation is single-threaded, so CPU-heavy work does not run in a target's
grain: it runs on a **compute role** — silos with their own metadata — so analytics never jitter UDP poll timing.
A grain call times out after 30 seconds by default; long calculations stream their results or set `ResponseTimeout`.
Merged floating-point sums differ in the last bits with partitioning, which is why billing stays on the exact path.

### Considered and rejected: MPI

MPI was weighed for the compute tier and is out: nothing in the server uses it, references it, or keeps a seam for it.
It is the right tool for synchronous distributed training (an allreduce every step), distributed dense linear algebra
and bulk-synchronous analytics over graphs of 10⁹ edges; a monitoring server's data is one to three orders of magnitude
smaller, and its compute is partitioned, mergeable or embarrassingly parallel. And it would cost a .NET binding nobody
maintains (MPI.NET's only package dates from 2019, targets Microsoft MPI on Windows, and serializes with
`BinaryFormatter`, which throws on .NET 9 and later) or one Fathom would own (MPI 5.0's standard ABI makes that
feasible, against CONVENTIONS §0a); a fault model in which one failed process aborts the job; and a second cluster
manager beside Orleans, with a fixed world size. Each of its ideas already has a home here:

| MPI | Fathom |
| --- | --- |
| rank, communicator | a partition key, a set of grain ids, a silo role |
| Scatter / Gather | `Task.WhenAll` over grain calls; grain methods returning `IAsyncEnumerable` |
| Reduce | per-node pre-aggregation by stateless-worker grains, then one combining grain (the reduce pattern Orleans documents) |
| Bcast | a broadcast channel (not persistent) or a stream |
| Allreduce | a reduce, then a broadcast |
| a user-defined associative `MPI_Op` | an `IFathomAggregate` — `IAdditionOperators` and `IAdditiveIdentity` |
| batch ranks | a Kubernetes Indexed Job's index |
| a failed rank aborts the job | the grain reactivates elsewhere |

## 9. Distribution and failure: Orleans

**Microsoft Orleans 10** (10.4 at the time of writing) — one grain per target:

- **The site is in the key.** The grain's key carries the target's site, and a placement filter of Fathom's own (the
  documented `IPlacementFilterDirector` extension point) places it only on silos whose metadata lists that site. The
  built-in metadata filters compare candidates with the *calling* silo, not with the target, so they do not do this; and
  a reminder activates a grain with no request context, which is why the site lives in the key, not a hint. A single
  node advertises every site (`sites=*`). If no silo of a site is alive, its targets wait, and a health check says so.
- **Failure is noticed in about 15 seconds**, by adaptive probes (a 5-second timeout that moves between 2.5 and 20,
  three missed probes, two votes, indirect probing) — not the 90 seconds an older page states. It is measured with
  `kill -9` on the real network rather than shortened by default: a silo wrongly declared dead terminates itself, which
  costs more polling gap than faster detection saves. A graceful stop has no detection delay.
- **No polling gap on a planned move.** Draining a node or upgrading it migrates its grains (`MigrateOnIdle` with an
  `IGrainMigrationParticipant` carrying the schedule and the last counter values): a gap of seconds. After a crash,
  each target's grain comes back through a **reminder** — durable, its minimum period one minute — and, faster, through a
  hosted service reading `IClusterMembershipService.MembershipUpdates` (an `IAsyncEnumerable`) that re-activates the dead
  silo's sites. A counter's next delta spans the gap; a gauge's missing samples are recorded as a gap, never invented.
- **Survives node loss, without a quorum.** Membership is a table with optimistic concurrency, and a silo declared dead
  kills itself; if the table cannot be reached, joins and declarations stop but running silos keep running. That makes
  **Postgres the cluster's spine**, and its HA the cluster's HA (§10).
- **Same container.** Grains take their constructor dependencies from the host's DI, so everything `AddFathom` registers
  is there.
- **Upgrades roll** within a major version (`[Version]`, backward-compatible selectors); a new major version is a new
  cluster. Silos talk over mutual TLS (`UseTls`); the Orleans dashboard is still preview, behind `RequireAuthorization`.
- **Not yet:** Durable Jobs and Journaling (durable state machines — a natural home for the rule state later) are alpha
  in 10.4, and ADO.NET streams are alpha; reminders, grain storage and broadcast channels are what the design uses.
- **Runner-up:** Akka.NET with cluster sharding — as capable, but untyped messages and HOCON are less native than grains
  as interfaces with DI. Dapr adds a sidecar hop that pays off only across languages; Durable Functions' monitor pattern
  is the wrong cost model for sub-minute UDP polling.

## 10. One program, from one node to many

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();                          // telemetry, health, resilience: the host's alone
builder.Services.AddSystemd().AddWindowsService();     // no-ops outside those managers
builder.AddNpgsqlDataSource("fathom");                 // one data source: history, membership, reminders, state
builder.AddFathom();                                   // the SDK's graph over this host's configuration (§13)
builder.AddFathomServer();                             // compute, rules, alerts, Timescale, API, UI, console
builder.UseOrleans(silo => silo
    .UseSiloMetadata(builder.Configuration.GetSection("Fathom:Silo"))   // sites, role
    .AddFathomCluster());                              // grains, site placement, membership sweep, TLS if a cert is set
var app = builder.Build();
app.MapFathom();
app.MapDefaultEndpoints();
app.Run();
```

```json
"Orleans": {
  "ServiceId": "fathom", "ClusterId": "fathom",
  "Clustering":   { "ProviderType": "AdoNet", "Invariant": "Npgsql", "ConnectionName": "fathom" },
  "Reminders":    { "ProviderType": "AdoNet", "Invariant": "Npgsql", "ConnectionName": "fathom" },
  "GrainStorage": { "Default": { "ProviderType": "AdoNet", "Invariant": "Npgsql", "ConnectionName": "fathom" } }
}
```

- **A single machine is a cluster of one**, on the same Postgres that holds its history: ADO.NET clustering, reminders
  and grain storage even then. Orleans' localhost clustering is for development (it depends on a primary silo), and
  in-memory reminders would forget every target on restart. Development and tests use `Development` and `Memory`.
- **Only configuration changes between sizes:** the connection string (`Host=localhost` becomes
  `Host=db1,db2,db3;Target Session Attributes=primary`), the advertised endpoints, the silo's sites and role, the TLS
  certificate, the number of processes. **What must never change:** grain code and keys, `ServiceId` (state and
  reminders are keyed by it), serializer ids, placement attributes, the schema.
- **No leader where none is needed.** Timescale's scheduler runs the rollups, compression and retention; the server only
  applies idempotent DDL at start, in `IHostedLifecycleService.StartingAsync`, serialized by a transaction-scoped
  `pg_advisory_xact_lock`. A problem's alerts have one writer — its own grain, keyed by rule and instance — and
  Alertmanager's cluster de-duplicates when every node sends to every instance. A true global singleton is a
  well-known-key grain kept alive by a reminder; grain storage's ETags fence out a stale activation. Kubernetes leases
  (a non-Microsoft client, and no standalone) and session advisory locks (lost with the connection) are not used.
- **The host's lifecycle.** `StoppingAsync` fails readiness and releases the trap address before Orleans deactivates;
  liveness checks the process, readiness that the local silo is active, the data source reachable and the listeners
  bound, startup that the schema is applied — on a management port. Shutdown gets two minutes, as Orleans' Kubernetes
  guidance sets, and rolling updates surge one node before removing one.
- **Caching only what never changes.** `HybridCache` with Postgres as its second tier (`Microsoft.Extensions.Caching.
  Postgres`) for MIBs, templates and query results — never for problem state, since one node's invalidation does not
  reach another's memory. Garnet, Microsoft's Redis-compatible server, is not a membership store (its cluster mode has no
  leader election); Redis earns a place only as a SignalR backplane.
- **The history's HA is the cluster's HA.** On VMs, Patroni with etcd over three nodes; on Kubernetes, CloudNativePG with
  three instances (and the image caveat of §6). Npgsql's multi-host connection string follows the primary, a command in
  flight during a failover fails and is retried, and `ON CONFLICT DO NOTHING` makes the retry harmless. The Orleans
  providers take the same data source.
- **Traps and syslog across nodes.** UDP keeps its source address only if nothing translates it: a keepalived VIP in
  front of one active receiver on VMs (traps in the failover window are lost), or two trap destinations per agent and
  de-duplication; on Kubernetes, MetalLB with `externalTrafficPolicy: Local`. Informs are acknowledged at the receiver,
  then routed to the target's grain; duplicates collapse by sender, trap OID, `sysUpTime.0` and a hash of the varbinds
  within a short window †. The sender is the source address at v1/v2c, the authoritative engine id at v3, and
  `snmpTrapAddress.0` behind a forwarder.

| Size | Shape |
| --- | --- |
| **One node** | the server and TimescaleDB on one host; ADO.NET clustering, reminders and storage; a systemd or Windows service; WAL backups; traps to the host's address; recovery in minutes |
| **Three nodes, one site** | each VM runs a silo, a Patroni/TimescaleDB member and etcd; synchronous replication; Npgsql multi-host; a keepalived VIP for traps and the UI; mutual TLS; rolling upgrades; a three-instance Alertmanager |
| **Many sites** | a core cluster across two low-latency datacentres; each remote site runs **the same binary as a cluster of its own** (its own cluster id, a collector role) and pushes upstream with store-and-forward — one Orleans cluster stretched over a WAN would declare a partitioned site dead and leave its targets unplaced † |

Aspire's `publish` writes Docker Compose, Container Apps or Helm, and its Kubernetes `deploy` is preview; it packages
nothing for a VM, so the service install is ours.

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
  back or a backplane is needed; gRPC only for remote collectors pushing samples in.
- **Auth is OIDC with named policies** (read, write, admin) applied alike to endpoints, hubs and components: cookies for
  Blazor, JWT bearer for the API. Every write carries the user on its `Activity` and in the audit log.

## 12. The operator UI

A **Blazor Web App**: Interactive Server for the live console, static SSR for reports and settings.

- Interactive Server components run in the same process as the data plane and the grain client, so a component
  `await foreach`es the stream directly — no client transport to build. .NET 10's circuit-state persistence and
  reconnection cover a dropped connection. A wallboard with many viewers is the case for Interactive Auto or
  WebAssembly, fed by the SSE endpoint.
- **Microsoft Fluent UI Blazor v5** (the Aspire dashboard's library) for components; it has no charts, so the UI wraps
  Plotly.js the way the Aspire dashboard does. `QuickGrid` with virtualisation for large tables. A component re-renders
  once per tick, never once per sample.
- **Pages:** problems (acknowledge, suppress, history); the tree (environments, scopes, targets, with each setting's
  provenance); a target (its identity, interfaces, graphs from the rollups); the topology map and weathermap; inventory
  and onboarding; configuration edited through the existing `PUT /configuration`; reports and billing; the console
  (§13).

## 13. PowerShell inside the server

The module and the server are one core, so a console on the server is not a client of it. It is a runspace **in the
server's process** whose cmdlets resolve the server's own `FathomContext`: the live tree, data plane, problems and
configuration — the instances the Blazor UI and the API read. `Get-SnmpTarget` lists what is being polled this minute;
`Set-FathomConfiguration` recomposes the running tree; the plane piped to `Where-Object` is the live firehose. No REST
facade stands between the shell and the structure. In a cluster, a console attaches to one node and sees the cluster
through it, as that node's grains and the API do.

**A spike on 2026-11-29 showed the mechanism end to end.** A .NET 10 host on `Microsoft.PowerShell.SDK` 7.6.5 published a
live object in a runspace named `Fathom`. A separate `pwsh` 7.7 (on .NET 11) attached over the named pipe every
PowerShell host opens, found that runspace with `Get-Runspace -Name Fathom`, and changed the object — and the host saw
the change on its own instance. `RemoteSessionNamedPipeServer.CreateCustomNamedPipeServer` is public in the 7.6 SDK, so
the server names its own endpoint rather than relying on the per-process default.

### How it composes

1. **The server's host is the context.** `builder.AddFathom()` on the server's `IHostApplicationBuilder` joins Fathom's
   writable, layered configuration provider to the builder's `ConfigurationManager` and registers a `FathomContext` over
   the built host — *borrowed*, not owned. Today `FathomContext.From` builds a host of its own; this is its other half,
   one new factory (`FathomContext.Over(IHost)`), and the reason the shell's `Set-FathomConfiguration` and the UI's
   `PUT /configuration` are the same write to the same provider.
2. **The server publishes it.** `Fathom.PowerShell.Hosting` opens one runspace named `Fathom` that holds the context, and
   a named pipe of the server's own name. PowerShell's runspace table is the process-wide registry: Fathom adds no
   static of its own.
3. **The module binds to it.** `FathomContexts.Current(runspace)` — the one seam every cmdlet, argument completer and the
   provider already go through — finds the published context when its runspace lives in a process that has one, and
   holds it as **borrowed**: closing the console, or `Set-FathomContext`, never disposes the server's root.
   `Get-FathomContext` says which it is ("attached to Fathom.Server, pid …").
4. **One assembly identity.** The attached runspace imports the module from the server's own folder, so `Fathom.Snmp.Core`
   resolves to the copy already loaded in the default load context and the server's objects are the session's types.
   A different version of the module on `PSModulePath` must not win, so the attach command imports by path. This is
   the one part the spike did not exercise; it is the first thing phase 1 builds and tests.

### The ways in — every one into the same process

| Way in | Who it admits | For |
| --- | --- | --- |
| `Enter-PSHostProcess -CustomPipeName fathom` on the server | the OS user: the pipe's ACL is the server's account and administrators | the box itself |
| SSH to the server, then the same command (a supported second hop since PowerShell 7.1) | SSH, then the OS user | a workstation; `Enter-FathomServer -HostName core-nms` wraps both hops |
| a console page in the Blazor UI: a terminal component over a runspace the server creates for the session | OIDC and the `admin` policy, checked on every command | where there is no shell access |
| a runspace pool inside the server, seeded with the same context and constrained to Fathom's cmdlets | the script's registered owner | rule actions and scheduled scripts |

The REST API stays for what is not PowerShell — the UI's data, the CLI, third parties — and is not the shell's route.
Plain remoting over SSH (`Enter-PSSession -HostName`) would start a new `pwsh` outside the server, which is why the SSH
route ends in `Enter-PSHostProcess`. The server stays on the **7.6.x** SDK: PowerShell 7.7's SDK targets .NET 11, and
7.6 is the LTS line on .NET 10, supported to November 2028.

### What attaching means for security

An attached runspace is full trust: it can reach everything in the process, every SNMPv3 key and community in memory
included. So:

- the server runs under an account of its own, and its pipe admits that account and administrators only;
  `POWERSHELL_DIAGNOSTICS_OPTOUT=1` turns off PowerShell's default per-process pipe, leaving only the server's named one;
- every way in is transcribed: the hosting package logs each command with the identity that ran it (an `ILogger` event
  and an `Activity`), and PowerShell's own script-block logging stays on;
- the browser console is for the `admin` policy alone, and re-authorizes each command rather than the page; an operator
  who should script but not reach into the process gets a constrained runspace instead — an allow-list of Fathom's
  cmdlets under `ConstrainedLanguage`, where the allow-list, not the language mode, is the boundary;
- server-side scripts are registered by an administrator, never sent over the API.

## 14. The order to build it in

Each phase ships on its own and leaves the SDK better for everyone, not just the server.

| Phase | What lands | Why first |
| --- | --- | --- |
| **0 — SDK decisions** | the breaking items of PHILOSOPHY-APPLIED §7.3 the server leans on: one push-sink interface (the stream form), per-target failure as data in a wide read, traps deserialized on receipt, the `Fathom.Snmp` namespace; the public `Batches` operator | every later phase writes against these shapes |
| **1 — one node, the engine** | `Fathom.Compute` (series ids, the evaluator's columns, the vector kernels, `IFathomAggregate`); `FathomContext.Over(IHost)` and the in-process console; `Fathom.Rules`, `Fathom.Alerts` (Alertmanager first), `Fathom.Store.Timescale`; the API and SSE; the Blazor UI (problems, tree, target, console) — one `Fathom.Server`, already an Orleans silo of one on ADO.NET providers, with Aspire for development | a usable server for a single site, fast from its first day, and never rebuilt to become a cluster |
| **2 — the estate** | `Fathom.Inventory` (the system of record, audit), discovery-to-onboarding, `Fathom.Syslog` and event correlation, topology and weathermaps, availability (ICMP); `IFathomCompute`'s store decorator and the store-side aggregates | what turns a poller into an NMS |
| **3 — many nodes** | the site placement filter, the membership sweep, grain migration on drain, the compute role and the cluster decorator, mutual TLS, Patroni/CloudNativePG guidance, the multi-site collector model | scale and survival, by configuration |
| **4 — the edges** | RBAC and tenancy per environment, 95th-percentile billing, configuration backup through Oxidized, the in-server runspace pool, ClickHouse as the second history backend, Arrow Flight for bulk exchange | depth after breadth |

## 15. Open questions for the maintainer

1. **Licensing of history.** TimescaleDB's licence covers self-hosting but not reselling it as a service, and Azure's
   managed Postgres (and likely CloudNativePG's official image) lacks the features. Acceptable, or ClickHouse
   (Apache-2.0) first?
2. **Multi-site.** A cluster per remote site pushing upstream (the recommendation), or one cluster stretched across sites
   with the WAN risk it carries?
3. **Grafana or Blazor for graphs.** Blazor for the operator's work either way; ad-hoc dashboards in Grafana over the
   store, or in Blazor too?
4. **Vendor knowledge.** Build target profiles from the standard MIBs, or import LibreNMS's definitions and settle the
   GPLv3/MPL-2.0 question?
5. **Ways into the server's process.** The local pipe is always there for the server's account and administrators; are
   the SSH hop and the browser console on by default, or switched on per installation?
6. **How a tier adds its section to the one configuration.** Core binds `Fathom` strictly and owns every section, so
   `Fathom:Silo` is refused today, and Store, Ldap and the server have nowhere to put a setting. *Direction (the
   maintainer, 2026-11-30): the way .NET configures a library it hosts* — the options pattern: a tier claims its section
   where it registers itself (`AddFathomStore()` claims `Store`; `AddFathomServer()` claims `Silo`, `History`,
   `Console`) and binds it with the framework's own `BindConfiguration` and `ValidateOnStart`, strictly within it; the
   root's strict check refuses only what no claimed section covers, so a typo still fails, and the schema and the pair
   tests see every section. *Built:* `[FathomSection("Name")]` on the options type and `AddFathomSection<TOptions>`
   (CONVENTIONS §2b), first used by the store's `Fathom:Store`; the server's sections follow the same path. Still to
   settle: what a face that loads no tier — the CLI reading a server's file — does with a section nobody in its process
   claims; today it is refused, naming it.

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
