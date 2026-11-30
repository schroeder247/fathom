# Fathom Server — a design proposal

*2026-11-29. A proposal, not a description: nothing here is built yet. It is drawn from three research passes over the
current state of Zabbix, LibreNMS, Checkmk, OpenNMS, PRTG and the Prometheus stack, of long-term time-series storage
from .NET, and of distributed evaluation, rules, ASP.NET Core, Blazor and PowerShell hosting; the sources are listed
at the end, and a claim the research could not confirm against current documentation is marked †.*

## 1. What it is, and the one rule it follows

A monitoring server — polling at scale, problems and notifications, long-term history, an API, an operator UI — built
**from the SDK, not beside it**. The server is a host: `Program.cs` composes the same `AddSnmp` graph the SDK's own
samples compose, adds a handful of packages that each own one concern, and maps the result onto HTTP, Blazor and a
PowerShell endpoint. Nothing the server does is a second implementation of something the SDK does.

That makes the rule of `PHILOSOPHY-APPLIED.md` the server's rule too, one level up:

- **The SDK's shapes are the server's shapes.** A target is a node of the tree; history is a sink; a rule is a
  predicate over the stream; a problem is state folded from it; the UI and the shell read the same `IAsyncEnumerable`.
- **The BCL and Microsoft's packages first.** Orleans for distribution, EF Core and Npgsql for storage,
  Microsoft.Extensions.Resilience for retries, ASP.NET Core minimal APIs and OpenAPI, Blazor and Fluent UI, the
  PowerShell SDK, Aspire for composition. A hand-roll needs the reason at the site, as everywhere else.
- **Every face is the same components.** The Blazor page, the REST endpoint and the CLI resolve the same interfaces
  from the same container, and none of them has logic of its own.
- **The shell is not a client of the server; it runs inside it.** The PowerShell module and the server are one core, so
  a console on the server is a runspace in the server's process whose cmdlets act on the server's own live tree,
  plane, problems and configuration — the same instances, not a REST facade over copies (§10).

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
| 1 | **A stateful problem engine** | open, acknowledge, resolve; hysteresis and `for` periods (Zabbix recovery expressions, PromQL `for`) | a typed rule record and one stateful fold over the data plane's windows (§6) |
| 2 | **Suppression** | dependencies, maintenance, inhibition (Zabbix, LibreNMS, Alertmanager) | maintenance as a cascading policy word, like `Timeout`; parents read from the LLDP graph, not typed by hand |
| 3 | **Notification routing** | escalation steps, duty schedules, grouping, many channels | `ISnmpNotificationChannel` over `IHttpClientFactory` with the standard resilience handler; Alertmanager's v2 API as the first channel, which brings grouping, silences and HA for free |
| 4 | **Long-term history with rollups** | Zabbix trends on TimescaleDB, RRD consolidation, Thanos/Mimir downsampling | a TimescaleDB sink (§5); never a TSDB of our own |
| 5 | **A system of record for targets** | hosts in a database the UI edits, with an audit trail | an EF Core-backed `IConfigurationProvider`: the tree already reconciles when its configuration changes, so an edit in the UI is a live recompose |
| 6 | **Discovery to onboarding** | discovery actions link templates and groups (Zabbix); auto-add from xDP/OSPF/ARP (LibreNMS) | identification (`sysObjectID`, `sysORTable`) feeds `When` policies; found targets are written through gap 5; duplicates merge by chassis id or engine id |
| 7 | **Distributed pollers** | proxy groups that rebalance (Zabbix 7), poller groups, OpenNMS Minions | Orleans (§7): a grain per target, placed on a poller that can reach it |
| 8 | **Server HA** | active/standby (Zabbix 6+), clustered Alertmanager | the same Orleans cluster: no single server to fail |
| 9 | **An operator UI** | dashboards, graphs, maps | Blazor for the operator's work (§9); Grafana over the history store for ad-hoc dashboards |
| 10 | **Topology maps and weathermaps** | LLDP/CDP topology (Checkmk 2.3+), several map kinds (LibreNMS) | the LLDP/FDB/ARP links as a graph; a weathermap is that graph with `SnmpAnalysis`'s rates on its edges |
| 11 | **Event management** | syslog beside traps, correlation (Checkmk Event Console, OpenNMS, Zabbix 8 CEP) | an RFC 5424/3164 syslog listener on the existing socket layer; a trap's severity and text from its `NOTIFICATION-TYPE`; deduplication by reduction key over `Windows` |
| 12 | **Target semantics and availability** | vendor OS definitions, template libraries | profiles seeded from HOST-RESOURCES-MIB, ENTITY-SENSOR-MIB and the generated rows; ICMP through the BCL's `Ping`. Importing LibreNMS's YAML definitions raises a GPLv3/MPL-2.0 question † |
| 13 | **Tenancy, RBAC, SSO** | roles and host groups, LDAP/SAML, MFA | OIDC; resource-based authorization where the resource is a tree node and an environment is the tenant; an audit log over every write |

Later, and smaller: configuration backup (integrate Oxidized rather than rewrite it), and 95th-percentile billing
(exact, over the five-minute rollup — §5).

## 3. The assemblies

### Today

```mermaid
graph BT
  Asn[Fathom.Asn<br/>BER over spans]
  Wire[Fathom.Wire<br/>OIDs, values, PDUs, codecs, USM]
  Core[Fathom.Core<br/>composite, MIB, both ends, DI — 112 files]
  Store[Fathom.Store<br/>EF Core samples]
  Templates[Fathom.Templates<br/>Zabbix, Prometheus]
  Analysis[Fathom.Analysis<br/>ML.NET anomalies]
  Ldap[Fathom.Ldap]
  AspNet[Fathom.AspNetCore<br/>MapFathom]
  MibRt[Fathom.Mib.Runtime<br/>Roslyn MIB compiler]
  PS[Fathom.PowerShell]
  Cli[Fathom.Cli]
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

`Fathom.Core` holds 112 of the 187 library files. It is one composite, and splitting it by folder would only move the
seams; but two of its parts are already self-contained and would be cleaner as their own assemblies before a server
depends on them: **the MIB tier** (`SnmpMib`, `MibIndex`, the SMI importer, typed handles — `Fathom.Mib`) and **the
agent side** (`SnmpAgent`, `UdpSnmpListener`, VACM, twins — `Fathom.Agent`). Neither split is required for the
server; both make its dependency graph say what it uses. The `Fathom.Wire`/`Fathom.Snmp` namespace mismatch the
Vocabulary audit raised (§7.3 of `PHILOSOPHY-APPLIED.md`) should be settled first, since it decides every `using` the
new assemblies write.

### Proposed

```mermaid
graph BT
  Core[Fathom.Core and below]
  Rules[Fathom.Rules<br/>rule record, stateful fold, problems]
  Notify[Fathom.Notify<br/>channels: Alertmanager, webhook, mail]
  Tsdb[Fathom.Store.Timescale<br/>Npgsql COPY, rollups, retention]
  Inventory[Fathom.Inventory<br/>EF Core configuration provider, audit]
  Syslog[Fathom.Syslog<br/>RFC 5424/3164 listener]
  ClusterAbs[Fathom.Cluster.Abstractions<br/>grain interfaces]
  Cluster[Fathom.Cluster<br/>grains, placement — Orleans]
  AspNet[Fathom.AspNetCore<br/>API groups, OpenAPI, SSE, policies]
  Components[Fathom.Components<br/>Razor class library, Fluent UI]
  PSHost[Fathom.PowerShell.Hosting<br/>publishes the live context, named pipe, consoles]
  Server[Fathom.Server<br/>the host: silo + web + shell]
  AppHost[Fathom.AppHost<br/>Aspire, dev and deploy]
  PS[Fathom.PowerShell<br/>the module: its own context, or the server's]
  Rules --> Core
  Notify --> Rules
  Tsdb --> Core
  Inventory --> Core
  Syslog --> Core
  ClusterAbs --> Core
  Cluster --> ClusterAbs
  Cluster --> Rules
  AspNet --> Rules
  Components --> AspNet
  PSHost --> PS
  Server --> Cluster
  Server --> Components
  Server --> Notify
  Server --> Tsdb
  Server --> Inventory
  Server --> Syslog
  Server --> PSHost
  AppHost -.-> Server
  PS --> Core
```

Each package knows one foreign thing: only `Fathom.Cluster` references Orleans, only `Fathom.Store.Timescale`
references Npgsql, only the web projects reference ASP.NET Core, only `Fathom.PowerShell.Hosting` references the
PowerShell SDK — and it references the module itself, because the server hosts the very cmdlets a workstation runs. `Fathom.Rules` references none of them, so rules run in-process, in the shell, in tests and inside a
grain alike. Aspire's service defaults belong to `Fathom.Server` alone — a library never calls them (CONVENTIONS).

## 4. The running shape

```mermaid
flowchart LR
  subgraph Poller["Each poller (an Orleans silo)"]
    G["target grains<br/>(one per target, placed by site)"] -->|activate: attach| S["the SDK's scheduler<br/>one socket set, batched PDUs"]
    S --> P[data plane<br/>IAsyncEnumerable]
    P --> F["rule fold in the grain<br/>For / Clear / DependsOn"]
    F --> Pr[(problem state<br/>grain persistence)]
  end
  P -->|Wait channel| T[(TimescaleDB<br/>raw, 5m, 1h, 1d)]
  P -.->|best effort| O[OTLP → Grafana / Prometheus]
  Pr --> N[Fathom.Notify<br/>Alertmanager, webhooks]
  T --> API[minimal APIs<br/>OpenAPI 3.1, SSE]
  Pr --> API
  API --> B[Blazor operator UI]
  SH["PowerShell attached<br/>in the server's process"] -->|the same instances| P
  SH --> Pr
  SH -->|Set-FathomConfiguration| G
  Traps[traps, informs, syslog] --> P
```

Orleans decides **who** polls a target; the SDK keeps deciding **how**. A grain's activation attaches its target to the
silo's own scheduler — one UDP substrate, PDUs batched across targets, only what is due — and its deactivation detaches
it. A small install is one silo with localhost clustering and runs the same code.

## 5. History

**TimescaleDB is the system of record; ClickHouse is the scale-out alternative behind the same sink; OTLP is a side
channel, never the store.**

- **Why not ingest speed.** A million series polled every minute is about 16,700 rows a second; every candidate
  handles that (Timescale's own benchmark loads ~113,000 rows/s with eight COPY workers). What decides is rollup
  semantics, how naturally .NET queries it, licensing and operations — and Timescale keeps the store EF Core,
  which `Fathom.Store` already is: reads stay LINQ ending in `AsAsyncEnumerable()`, only the write path changes.
- **Writing.** Npgsql's binary COPY into a staging table, then `INSERT … ON CONFLICT (series_id, at) DO NOTHING`, so a
  retried batch is idempotent; batches come from a public `Batches(count, interval)` operator lifted out of
  `SnmpSampleStore` (.NET 10's `AsyncEnumerable.Chunk` batches only by count); retries, a breaker and a timeout from
  Microsoft.Extensions.Resilience.
- **Rollups and retention are configuration**, rendered to idempotent DDL: hypertables, columnstore compression
  (segmented by series), hierarchical continuous aggregates raw → 5 m → 1 h → 1 d, and a retention policy per tier.
  Raw retention must stay longer than the aggregates' refresh window: a retention policy that overlaps it deletes
  buckets without a word (Tiger Data, October 2026).
- **Counters at the edge.** Rates are computed by the SDK, which knows a wrap from a reset; each row keeps the raw value,
  the delta and the rate. Rollups sum deltas (an hour's average rate is `sum(delta) / 3600`) and keep the maximum rate —
  RRDtool's AVERAGE and MAX, in SQL. 95th-percentile billing is exact: `percentile_disc(0.95)` over a month of the
  five-minute rollup is ~8,640 rows an interface; keep that tier thirteen months.
- **Queries.** The aggregates map as keyless EF entities (`ToView("snmp_5m")`), so a graph's data is a LINQ query over
  `Rollups5m` returning `IAsyncEnumerable`; Timescale's hyperfunctions compose through `FromSql`.
- **Back-pressure.** The pull of `IAsyncEnumerable` is the back-pressure for one sink. Where the plane feeds several,
  each gets a bounded channel: `Wait` for the record (billing data is never dropped), `DropOldest` with a counted
  `itemDropped` for best-effort sinks. A local SQLite `Fathom.Store` spills an outage longer than the buffer.
- **Caveats.** Compression, continuous aggregates and the toolkit are under the Timescale License: free to self-host,
  not to resell as a database service. Azure's Flexible Server ships only the Apache edition, without them. Postgres
  has no unsigned 64-bit integer, so a Counter64 is stored reinterpreted or as `numeric`; ClickHouse's `UInt64` is
  native, one reason it is the alternative past a million series.

## 6. Rules and problems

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
      Notify: [ noc ]
```

- **One stateful fold** over the data plane's existing `Windows`, keyed by rule and instance, timed by `TimeProvider`
  (so a test drives it with `FakeTimeProvider`): pending → firing → resolved, with acknowledgement and suppression as
  state too. It runs inside the target's grain, next to the data; a single-node server runs it in a hosted service.
- **Dependencies come from the graph.** A target whose upstream neighbour (by LLDP) is down is suppressed, not paged;
  nobody types a parent by hand.
- **Maintenance is a policy word**, cascading from environment to scope to target like `Timeout`, with a window.
- **Microsoft RulesEngine** (6.0, July 2026) is a JSON-workflow wrapper around the same Dynamic LINQ parser, with no
  notion of time or state; it earns a place only if non-developers must write nested AND/OR rules as JSON. **NRules**
  is Rete forward-chaining with compiled C# rules — good for correlation, but its time-window support has been an open
  issue since 2017.

## 7. Distribution: Orleans, and why not MPI

**Microsoft Orleans 10** (net8 – net10) — one grain per target, keyed by the target's id:

- **Survives node loss.** A grain is virtual; its existence does not depend on any one silo. Durable reminders bring a
  target's grain back on another poller, and grain persistence keeps the problem state (pending since, firing) across
  the move. Sample windows are not persisted; they are polled again.
- **Reachability is placement.** Placement filtering on silo metadata (a `site` key) pins a target to pollers that can
  reach its network — the one requirement SNMP adds to a generic scheduler.
- **Same container.** Grains take their constructor dependencies from the host's DI, so everything `AddSnmp` registers
  is there; grain methods can return `IAsyncEnumerable<T>`.
- **Tune failure detection.** Since Orleans 9 a dead silo is noticed in about 90 seconds; for a poller that is a gap in
  the data, so the server shortens it.
- **Runner-up:** Akka.NET with cluster sharding — as capable, but untyped messages and HOCON are less native than grains
  as interfaces with DI. Dapr adds a sidecar hop that pays off only across languages; Durable Functions' monitor pattern
  is the wrong cost model for sub-minute UDP polling.

**MPI is the wrong tool.** It is built for tightly coupled, lock-step computation over a fixed set of processes, and by
default one process's failure aborts the job (the fault-tolerance extension is not standard and is off by default in
Open MPI); MPI.NET's last release was in 2019, for .NET Core 3.1. Monitoring is long-lived, I/O-bound, elastic and must
outlive its failures. The *compute interface* the idea reaches for is the grain interface itself:

| MPI | Orleans |
| --- | --- |
| a rank | a grain identity (a target) |
| rank assignment | placement (by site) |
| point-to-point send | a grain call |
| broadcast, gather | Orleans streams, broadcast channels |
| a failed rank aborts the job | the grain reactivates elsewhere |

## 8. The API and live data

- **Minimal APIs with the built-in OpenAPI 3.1** (.NET 10: a YAML endpoint, `AddValidation`), mapped by `MapFathom…`
  extensions in `Fathom.AspNetCore`, as `MapFathom` already is.
- **Live data is Server-Sent Events**: `TypedResults.ServerSentEvents` puts the data plane's stream on the wire for the
  CLI, the UI's WebAssembly clients and anyone else — not for the shell, which runs inside the server (§10) — and replaces the hand-framed endpoint the Native audit found. SignalR only where a
  client must talk back or a backplane is needed; gRPC only for remote collectors pushing samples in.
- **Auth is OIDC with named policies** (read, write, admin) applied alike to endpoints, hubs and components: cookies for
  Blazor, JWT bearer for the API. Every write carries the user on its `Activity` and in the
  audit log.

## 9. The operator UI

A **Blazor Web App**: Interactive Server for the live console, static SSR for reports and settings.

- Interactive Server components run in the same process as the data plane and the grain client, so a component
  `await foreach`es the stream directly — no client transport to build. .NET 10's circuit-state persistence and
  reconnection cover a dropped connection. A wallboard with many viewers is the case for Interactive Auto or
  WebAssembly, fed by the SSE endpoint.
- **Microsoft Fluent UI Blazor v5** (the Aspire dashboard's library) for components; it has no charts, so the UI wraps
  Plotly.js the way the Aspire dashboard does. `QuickGrid` with virtualisation for large tables. A component re-renders
  once per window, never once per sample.
- **Pages:** problems (acknowledge, suppress, history); the tree (environments, scopes, targets, with each setting's
  provenance); a target (its identity, interfaces, graphs from the rollups); the topology map and weathermap; inventory
  and onboarding; configuration edited through the existing `PUT /configuration`; reports and billing.

## 10. PowerShell inside the server

The module and the server are one core, so a console on the server is not a client of it. It is a runspace **in the
server's process** whose cmdlets resolve the server's own `FathomContext`: the live tree, data plane, problems and
configuration — the instances the Blazor UI and the API read. `Get-SnmpTarget` lists what is being polled this minute;
`Set-FathomConfiguration` recomposes the running tree; the plane piped to `Where-Object` is the live firehose. No REST
facade stands between the shell and the structure.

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
4. **One assembly identity.** The attached runspace imports the module from the server's own folder, so `Fathom.Core`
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

## 11. The order to build it in

Each phase ships on its own and leaves the SDK better for everyone, not just the server.

| Phase | What lands | Why first |
| --- | --- | --- |
| **0 — SDK decisions** | the breaking items of PHILOSOPHY-APPLIED §7.3 the server leans on: one push-sink interface (the stream form), per-target failure as data in a wide read, traps deserialized on receipt, the `Fathom.Snmp` namespace; the public `Batches` operator | every later phase writes against these shapes |
| **1 — one node** | `FathomContext.Over(IHost)` and the in-process console (the published context, the named pipe, `Enter-FathomServer`, the module's borrowed binding); `Fathom.Rules` (rules, problems), `Fathom.Notify` (Alertmanager first), `Fathom.Store.Timescale`, the API and SSE, the Blazor UI (problems, tree, target, console), all in one `Fathom.Server` with Aspire for development | a usable server for a single site, scriptable from its first day |
| **2 — the estate** | `Fathom.Inventory` (the system of record, audit), discovery-to-onboarding, `Fathom.Syslog` and event correlation, topology and weathermaps, availability (ICMP) | what turns a poller into an NMS |
| **3 — many nodes** | `Fathom.Cluster` (Orleans), placement by site, persisted problem state, mTLS between silos, HA | scale and survival |
| **4 — the edges** | RBAC and tenancy per environment, 95th-percentile billing, configuration backup through Oxidized, the in-server runspace pool, ClickHouse as the second history backend | depth after breadth |

## 12. Open questions for the maintainer

1. **Licensing of history.** TimescaleDB's licence covers self-hosting but not reselling it as a service, and Azure's
   managed Postgres lacks the features. Acceptable, or ClickHouse (Apache-2.0) first?
2. **How far Orleans reaches.** Placement and failover only (the recommendation), or also the problem state's home and
   the server's HA?
3. **Grafana or Blazor for graphs.** Blazor for the operator's work either way; ad-hoc dashboards in Grafana over the
   store, or in Blazor too?
4. **Vendor knowledge.** Build target profiles from the standard MIBs, or import LibreNMS's definitions and settle the
   GPLv3/MPL-2.0 question?
5. **Ways into the server's process.** The local pipe is always there for the server's account and administrators; are
   the SSH hop and the browser console on by default, or switched on per installation?

## Sources

Products: Zabbix 7.0 proxies and HA, triggers, SNMP traps, network discovery, authentication, and the 7.0 and 8.0
"what's new" (zabbix.com/documentation); LibreNMS features, distributed poller, dispatcher, metric storage,
auto-discovery, alert rules, authorization (docs.librenms.org); Checkmk distributed monitoring, metric backend, Event
Console, managed edition and werks 18906, 14223, 20124, 11929 (docs.checkmk.com, checkmk.com/werk); OpenNMS Horizon 36
alarms, notifications, configuration backup, flows and Enlinkd (docs.opennms.com); PRTG failover cluster, data
retention, triggers, SSO, API v2 (paessler.com); Prometheus storage, Alertmanager, multi-target exporter
(prometheus.io).

Storage: Npgsql COPY and `NpgsqlBinaryImporter` (npgsql.org); EF Core efficient updating, channels, resilience, .NET 10
`AsyncEnumerable` (learn.microsoft.com); hypercore, columnstore policy, hierarchical continuous aggregates, retention
with aggregates, UddSketch, counter aggregation, editions (docs.timescale.com, tigerdata.com) and Tiger Data's "How
retention policies silently break continuous aggregates"; ClickHouse's .NET driver 1.0, TTL, rollup materialized views,
codecs (clickhouse.com); QuestDB's .NET client and materialized views (questdb.com); InfluxDB 3 C# client and
retention (github.com/InfluxCommunity, docs.influxdata.com); VictoriaMetrics' OpenTelemetry and remote write; Prometheus
remote write 2.0 and OTLP; Kusto ingestion and materialized views; DuckDB.NET and partitioned writes; OpenTelemetry's
cardinality limits; RFC 2578 §7.1.6; RRDtool's `rrdcreate`.

Server: Orleans overview, migration guide, placement filtering, dashboard, TLS (learn.microsoft.com/dotnet/orleans);
Aspire's Orleans integration, Aspire 13 and service defaults (aspire.dev); Open MPI's ULFM; MPI.NET on NuGet;
microsoft/RulesEngine; NRules and its issue 49; Prometheus alerting rules; ASP.NET Core 10 release notes,
`TypedResults.ServerSentEvents`, SignalR streaming, Blazor render modes (learn.microsoft.com/aspnet); Fluent UI Blazor
on NuGet and the Aspire dashboard's `PlotlyChart`; `Enter-PSHostProcess`, PowerShell 7.6's what's new, SSH remoting,
constrained runspaces, the support lifecycle, and `Microsoft.PowerShell.SDK` (learn.microsoft.com/powershell, nuget.org).
