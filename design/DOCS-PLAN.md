<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# The documentation: information architecture and style contract

This is the binding contract for every page under `docfx/`, for the repository README and for the wiki (`wiki/`). It was written
on 2026-09-03 after a page-by-page review found the same four defects on most pages: identifiers used
without being defined (`mib`, `env`, `factory`, `watcher`), whole test methods shown as examples, sections
ordered by audience rather than by what a reader must already know, and the same block repeated on three
or four pages. The goals, in order: **ease of learning**, **completeness**, **one clear vocabulary**.

The shape follows Microsoft Learn's SDK documentation (Overview → Get started → Tutorials → Concepts →
How-to guides → Reference → Samples) and the Azure SDK for .NET conventions for test-verified snippets.

## 0. Three homes, one voice (2026-12-18)

Each home does what it is best at, and none repeats another: one links to the other.

| Home | Its strength, so its job | Never |
| --- | --- | --- |
| **README** | the first screen a visitor sees on GitHub: what Fathom is, a quickstart a reader runs in five minutes (tested like a page: its C# is regions, its YAML paired, its PowerShell run), the components in one table, and links to the docs and the wiki | an install manual, a feature tour, a contributor guide |
| **Docs** (`docfx/`, GitHub Pages) | a versioned, searchable, built and tested site: the learning path (overview, get started, tutorial, concepts, how-to, PowerShell, cookbook) and the reference (API, cmdlets, configuration, errors, diagnostics, RFC conformance) | pages about the project rather than its use |
| **Wiki** (`wiki/`, published by `.github/workflows/wiki.yml`) | a light, linked, quickly navigated set of pages about the project: Home, FAQ, Releases, Architecture, Design Conventions, Roadmap, Contributing (Glossary and Coming from Net-SNMP teach, so since 2026-12-21 they are site pages and the wiki keeps a pointer to each); a sidebar and footer on every page; links straight into the repository's files | teaching (that is the docs' job); links into `design/` |

One voice across all three: the same mark (`docfx/images/fathom.svg`, the sonar ping), the same colour scheme (graphite
`#1f2328`, steel `#9aa4ad`, signal orange `#ff6b2c`; links `#c2410c` on light, `#ff8a50` on dark, in
`docfx/template/public/main.css`), the same one-line description ("an SNMP SDK
for .NET: the network as ordinary C#"), the same vocabulary (§2), and the same link row in the same order — Docs ·
Wiki · Releases · Changelog — under the README's badges, in the wiki's footer and in the site's footer. Wiki pages carry
no H1 (GitHub prints the page name) and end with a *See also* line of `[[Page]]` links. `WikiTests` holds the wiki's
links and sidebar; the wiki is written in `wiki/` and reviewed like code, never in the web editor.

## 1. The site map

```
docfx/
  index.md                              landing: what Fathom is, the three ways in (C#, PowerShell, CLI), what it does, one 10-line example, where to go
  articles/
    toc.yml
    overview.md                         the three surfaces (SDK / PowerShell / CLI), the packages, the vocabulary table
    get-started/
      snmp-primer.md                    SNMP in five minutes: the protocol's words for a reader who has never used it; no code
      install.md                        requirements, pick your path, packages, sibling repo, Import-Module, the CLI tool
      quickstart.md                     C#: read a device in five minutes, no hardware (a served SnmpVariableSet), with output
      quickstart-powershell.md          PowerShell: start the lab → Set-FathomContext → Get-SnmpValue, with output
      quickstart-cli.md                 CLI: fathom get / walk / table, with output
    tutorial/                           "Build a monitored environment" — ONE running example, each step builds on the last; front door first (§6)
      index.md                          what you will build, the steps, the running example (a lab of served devices)
      01-read-a-device.md               FathomConfiguration · FathomContext · Targets["core-1"] · GetVariablesAsync by name · GetAsync typed
      02-the-environment.md             FathomEnvironment · IFathomScope · IFathomTargetNode · SnmpVariableSetCollection · Where · Scopes · AddFathom
      03-your-mibs.md                   SnmpMib (`context.Mib`) · Reference · Describe · Mibs: (configure, import) · [MibModule] (compile at build) · AddSnmpMibCompiler (compile at run time)
      04-walk-and-tables.md             WalkAsync · GetTableAsync · typed rows (Fathom.Mibs) · IMibRowBound<T> · diff
      05-watch.md                       FathomPollPlan · Watch · FathomMonitor · await foreach · Current · Status · FathomDataPlane · Windows · Watches:
      06-configure-from-a-file.md       YAML → the same environment · discovery
      07-serve-and-proxy.md             SnmpVariableSet.Serve · a proxy · plane.Serve() → SnmpServedTwins · SnmpTwin · traps and informs
      08-export-a-template.md           Zabbix / Prometheus from a variable set; verified against a real Zabbix
      09-keep-history.md                the EF store: spool, history, retention
      10-channels-by-hand.md            the layer under the context: Oid · SnmpTarget · UdpSnmpExchange · ISnmpChannel · ISnmpChannelFactory
    parts/                              "Build with the parts" — the second track, for the C# developer: bottom up, one layer per step
      index.md                          the four packages (Wire < Core < Hosting < Environment) and what each step uses
      01-values-and-targets.md          Oid · SnmpValue · Varbind · SnmpTarget · UsmUser (Fathom.Snmp.Wire)
      02-engine-and-channel.md          SnmpEngine · CreateChannel · WithMib · GetVariablesAsync · WalkAsync (Fathom.Snmp.Core)
      03-typed-clients.md               SnmpV2Mib.Client · IfMib.Client: views over a channel, not disposable
      04-decorators.md                  WithinSubtree · AsReadOnly · SnmpChannelDecorator
      05-add-snmp.md                    AddSnmp · AddClient<T> · ConfigureChannelDefaults · keyed clients (Fathom.Snmp.Hosting)
      06-lift-into-an-environment.md    AddFathom · the keyed client over the tree's channel · a scope read (Fathom.Snmp.Environment)
    concepts/
      layers.md                         one engine, cheap clients, one graph: the four packages and which to reference (opens Concepts)
      components.md                     every component, usable ALONE at the smallest level, then composed — with a diagram per step
      model.md                          the vocabulary; a value is f(target, oid, time); the three axes
      every-level.md                    where to start (channel, client, scope, context) and the same verbs on each
      where-a-fact-is-said.md           cardinality decides the source; the tree vs policies; branches union; selection is not assignment
      mib-and-names.md                  what `mib` is, where it comes from, the null-default rule, context.Mib
      channels-and-decorators.md        handlers vs observers; the decorator ordering rule; policies
      watching.md                       the plan, Watch at each tier, the tick, Current/Status, the sample's stamps, the plane, lifetime
      streams-and-queries.md            a stream is IAsyncEnumerable; pull and push as equals; hot; back-pressure; streaming vs non-streaming operators
      composition.md                    by hand and through DI: the same graph two ways
      security.md                       v1/v2c communities, v3 USM, VACM, engine identity — the concepts only
      reliability.md                    where state lives, what a restart keeps, what to persist, two copies of one configuration
      lifetime-and-thread-safety.md     what is safe to share, who disposes what, what disposing ends: each type's "Threads and ownership" remarks
    how-to/                             one task per page, no theory, links to concepts
      compose-a-request.md
      walk-and-tables.md
      write-safely.md
      snmpv3.md
      traps-and-informs.md
      access-control.md
      credentials-at-scale.md
      resilience.md
      scale-and-buffering.md
      durability.md
      serve-an-agent.md
      agentx.md                         an agent as an AgentX master (snmpd's subagents register with it), and as a subagent of another master
      run-as-a-service.md               the generic host as a service: systemd, Windows, KeyPerFile secrets, Buffer, health
      inject-devices.md                 the tree, its channels and module clients as services: appsettings.json or code, each part injected by name, ASP.NET endpoints
      scale-an-environment.md                tens of thousands of targets: discovered services over rows, the substrate's words, the numbers
      typed-mibs.md                     generated types + authoring + compiling a .mib module (one page)
      handlers-and-decorators.md
      extend-fathom.md
      test-snmp-code.md
      dataflow.md
      troubleshoot.md
      cli.md                            every verb of the fathom CLI, options, install
      coming-from-net-snmp.md           each Net-SNMP command and option in the CLI, PowerShell and C#; where snmp.conf went
    powershell/
      index.md                          the numbered path
      00-install-and-lab-agent.md       build · Import-Module · start the lab · read it back
      01-read-a-device.md
      02-walks-and-tables.md
      03-targets-and-sessions.md
      04-write-safely.md
      05-snmpv3.md
      06-traps.md
      07-explore-the-mib.md
      08-export-a-template.md
      09-config-files.md
      10-watch-continuously.md
      11-compare-and-test.md
      12-build-a-configuration.md
      cookbook.md                       recipes, one task each, run against the lab
    reference/
      fluent-surface.md                 the chain tables (was sdk/index.md)
      config-file.md                    the YAML schema, every key, types, env-var indirection
      errors.md
      diagnostics.md
      rfc-conformance.md                (generated from docs/)
      feature-catalog.md                every feature → the page that teaches it
      network-requirements.md           every port, protocol and direction
      limits-and-known-issues.md        status, what is not built, limits by design
      dependency-injection.md           every registration call, what it adds, keyed services, replacing a default
      compatibility-and-support.md      platforms, SNMP versions, AOT, what an alpha may break, where fixes go
      glossary.md                       SNMP's words, then Fathom's (§2), each with its type
                                        (architecture, roadmap and conventions are wiki pages, §0)
    cookbook.md                         recipes; first rungs first; every recipe a usage-only snippet
  powershell/                           platyPS cmdlet pages (unchanged location)
  api/                                  generated
```

Old folders `admin/`, `enterprise/`, `sdk/`, `developer/` are retired; their content moves into
`tutorial/`, `concepts/`, `how-to/` and `reference/`. Nothing is lost; duplicates are merged.

## 2. The vocabulary — one word per concept, and the word is the type's

Every name is **an SNMP RFC concept expressed in the best C# vocabulary**: the noun comes from the RFCs
(variable, variable binding, object type, module, target, agent, notification, view), the role from .NET
(`Context`, `Environment`, `Scope`, `Node`, `Set`, `Collection`, `Sample`, `Batch`, `Monitor`, `Plane`,
`Plan`, `Status`, `Sender`, `Receiver`, `Probe`). The docs use the type's noun, never a synonym, so a reader
who learns a word on a page finds it in IntelliSense, and a reader who finds a type in IntelliSense finds its
word on a page. This table is the result of the naming research, as it stands on the composite architecture (rewritten 2026-09-08).

| Word | Type | RFC half | .NET half | Meaning |
| --- | --- | --- | --- | --- |
| **context** | `FathomContext` | — | `Context` (`DbContext`, `HttpContext`) | the absolute root: a configuration in any form (`From(options)`, `From(IConfiguration)`, `From(IDictionary)`), realised as an embedded host — the environment, the plane, the named channels, receivers, agents, senders, the MIB, the status, and the configuration itself; a PowerShell runspace has exactly one (`Get-FathomContext`, `Set-FathomContext`); an application with its own container uses `AddFathom()` instead |
| **configuration** / **options graph** | `FathomConfiguration` | — | `Options` (`IOptions<T>`), `IConfiguration` | **the** configuration: one graph that everything in the SDK lines up with — the fluent verbs write it (`FathomConfigurationExtensions`), the PowerShell builders write it (`New-FathomConfiguration`, `Add-SnmpTarget -Configuration`), the CLI reads it (`--config fathom.yaml`), and a file binds it (the `Fathom:` section of any .NET configuration, so YAML, JSON, environment variables and KeyPerFile layer into one); any part of it may be said in any of those forms. Read by one composition root and followed live (`IOptionsMonitor`); what is in force, and where each value came from, is `context.GetEffectiveConfiguration()` and, for one target,
`context.GetEffectiveSettings(name)` — `Get-FathomConfiguration -Effective` / `-Target`, `fathom config show`. Its static members are its own operations — `FathomConfiguration.Section` (`"Fathom"`), `Bind`, `ToJson`, `ToRedactedJson`; the sections are named by their keys (`Environments:`, `Policies:`, `Watches:`, `Sinks:`, `Channels:`, `Receivers:`, `Agents:`, `Security:`, `Mibs:`, `Identify:`, `Exchange:`, `Logging:`, `Api:`) |
| **environment** | `FathomEnvironment` (`IFathomEnvironment`) | — | `Environment` | one address space beneath the root (`FathomEnvironments`, `context.Environments` — every environment as one scope), holding the scopes and targets the configuration declares under `Environments:<name>`; `env["core-1"]` (a target by name), `env.Scopes["dc-a"]`, `env.Targets`, `env.Where(...)`; it follows its configuration, discovery and the corpus, composing again what changed |
| **scope** | `IFathomScope` (`FathomScope`) | — | `Scope` (`IServiceScope`) | a named group of targets and the words every target beneath inherits; a scope may `Discover` its targets instead of listing them. Scopes may nest, but nesting is grouping, never the way to give a class of device a shared fact — that is a **policy**. Say *a scope holds*, never *a scope decides what is true of* |
| **policy** | `FathomPolicyOptions` (`policies:`) | — | — | the configuration's **second axis**: `When` selects targets by predicate (name, tag, network `In(...)`), wherever the tree put them; `Observed` and `Holds` condition it on what the samples say; the `Effect` (`Modify`, `Append`, `Deny`, `Audit`) states what holds — `Set` the connection facts, `Add` tags, watches and branches, `Log` a message. Applied over the target the tree settled, the nearest assignment last, so a policy **overrides** the row. Use it for any fact that cuts across the nesting. Never call a scope's inherited words "the scope's policy" — the words cascade, the policy selects |
| **node** | `IFathomNode` (`FathomContainer`) | — | `Node` | anything in the tree: environment, scope, target node, variable branch — every node answers `ISnmpQueryable` (`GetAsync`, `WalkAsync`) and `IFathomPollable` (`Watch`), holds its `Configuration` section and its `PollOverrides`, and stamps samples with its tier |
| **target node** | `IFathomTargetNode` (`FathomTargetNode`) | management target (RFC 3413 §2) | `Node` | one device in the tree: its `Target`, its `Variables` (the branches), its `Circuit` (the breaker's state); its branches share one channel, so what is due at one cadence is one PDU |
| **target** | `SnmpTarget` | management target (RFC 3413 §2) | — | where and how to reach one device: endpoint (a literal or a name, resolved through discovery), version, community or USM user, and its wire words `Timeout`, `Retries`, `Breaker`, `Deadline`, `InFlight`, `Rate`; a value record — the same words are the same target |
| **branches union** | `FathomSettlement.Branches` | — | — | every level's `Variables` are ADDED to the levels above; a prefix named twice is one branch taking the nearest level's words. Say *added to*, *unioned*; never *replaces*, *overrides* or *wins whole* for branches — that language belongs to the scalar words |
| **variable branch** | `ISnmpVariableScope` (`SnmpVariableScope`) | object type subtree (RFC 2578) | `Scope` | the leaf of the tree: what a target watches beneath one OID prefix (`system`, `ifTable`), with its own cadence and wire words; `Refine` is its last word on a plan |
| **channel** | `ISnmpChannel` (`SnmpChannel`, `V3SnmpChannel`) | command generator (RFC 3411 §3.1.3) | `Channel` (gRPC `Channel`) | a client bound to one target: `GetAsync`, `WalkAsync`, `SetAsync`, `GetVariablesAsync(names)`; minted by `ISnmpChannelFactory` (`Create(target)`, `Create("name")`), deserialising through the MIB, decorated by `SnmpChannelDecorator` |
| **top-level target** | `FathomConfiguration.Targets` (`Targets:`) | — | keyed service | a device without an environment: the `default` environment's target, folded there when the graph is bound; injected like any target by its name (`[FromKeyedServices("name")] ISnmpChannel`) |
| **exchange** | `ISnmpExchange` (`UdpSnmpExchange`, `ResilientSnmpExchange`) | transport mapping (RFC 3417) | — | one request, one reply: the shared socket set (dual-mode IPv6, demultiplexed by request id), and, above it, the target's resilience pipeline; sized by `Exchange:` |
| **PDU** | `Pdu` | PDU (RFC 3416) | — | one request or reply, a list of varbinds |
| **varbind** | `Varbind` | variable binding (RFC 3416 §2.1) | — | one (OID, value) pair, the wire pair |
| **object identifier** / OID | `Oid` | OBJECT IDENTIFIER (RFC 2578) | `Oid` | the dotted name of one object; `Oid.Parse("1.3.6.1.2.1.1.5.0")` |
| **value** | `SnmpValue` | ObjectSyntax (RFC 2578) | `Value` | a typed SMI value; `As<T>()` converts |
| **the MIB** (`mib`) | `SnmpMib` (`SnmpMibSource`) | MIB modules (RFC 2578 §3) | — | the corpus: names ↔ OIDs ↔ types. `SnmpMib.Default` is the embedded standard set; `Mibs:` adds directories (globs, followed) and modules; `mib.Reference(name)`, `mib.Resolve`, `mib.Describe(oid)`; an immutable value, re-folded when its files change |
| **module** / **node** / **subtree** | `MibModule`, `MibNode`, `MibSubtree` | information module, node, subtree | — | one `DEFINITIONS ::= BEGIN … END`; one labeled node (`Kind`, `Syntax`, `Access`); every node beneath a prefix |
| **object reference** | `SnmpObjectReference` | object (RFC 2578) | `Reference` | "which object": a name or an OID, resolved by the MIB on the way in |
| **variable set** | `SnmpVariableSet` | variable (RFC 3416 §2.1) | `Set` | one device's variables, keyed by OID and typed by the MIB: what `GetVariablesAsync` and `GetSubtreeAsync` return, what an agent serves (`Serve`), what you diff (`SnmpVariableDiff`) and export |
| **table** / **row** | `SnmpTable`, `SnmpRow` | conceptual table / row (RFC 2578 §7.1.12) | `Table`/`Row` | `SnmpTable.Shape(mib, "ifTable", walk)`, `GetTableAsync`; a row is its index and its columns; a typed row binds itself (`IMibRowBound<T>`) |
| **sample** | `SnmpVariableSample` | variable (RFC 3416 §2.1) | `Sample` | one measurement of one object at a moment, stamped with the environment, scope and target it came from |
| **monitor** | `FathomMonitor` | — | `Monitor` | what `Watch(plan)` hands back at any depth: a live merge of every poll beneath, an `IAsyncEnumerable<SnmpVariableSample>` for as many readers as attach, with `Current` (the latest sample of every object), `Status` (the polls' own counters, folded), `Windows(width)` |
| **plan** | `FathomPollPlan` (`FathomPollOverrides`) | — | `Plan` | **what** to poll and how often, as data: objects, interval, timeout, retries, stagger, offset; refined by every level it passes; a node's `PollOverrides` is its word on a plan |
| **plane** | `FathomDataPlane` | — | `Plane` | the one observation the configuration's `Watches:` declare, started with the host and shared by every consumer: `Where(string)`, `Select(string)`, `Windows`, `Serve`, `Status` |
| **status** | `FathomPollStatus` | — | `Status` | what the polls know about themselves, folded up the tree: polls, answering, broken, ticks, failures, last tick, last failure — `monitor.Status`, `plane.Status`, `context.Status` |
| **stream** | `IAsyncEnumerable<SnmpVariableSample>` | — | `IAsyncEnumerable<T>` | anything that arrives over time; pull with `await foreach`, query with async LINQ, `Windows` for the time axis; hot |
| **batch** | `SnmpVariableSampleBatch` | — | `Batch` | what arrived together in one window |
| **discovery** | `FathomDiscovery` (`Discover:`) | — | service discovery | where a scope's targets come from when it does not list them: the `Services:` section, a host name, a network in CIDR notation (a sweep); followed live |
| **agent** / **listener** | `ISnmpAgent` (`SnmpAgent`, `VacmAgent`, `SnmpNetworkCommunities`), `ISnmpListener` (`UdpSnmpListener`) | command responder (RFC 3411 §3.1.3.2) | `Host` | the server side: an agent answers from a variable set; a listener binds it to a socket, one socket per address; `set.Serve()`, `Agents:` in the configuration with `AddSnmpAgent` supplying the state |
| **twin** | `SnmpTwin`, `SnmpServedTwins` | proxy forwarder (RFC 3413 §3.5) | — | a served variable set that follows its target; `plane.Serve(mib: mib)` is one twin per target |
| **notification** | `SnmpNotification` | notification (RFC 3413 §3.3) | — | a trap or inform, sent or received as one type |
| **sender** / **receiver** | `ISnmpNotificationSender`, `ISnmpNotificationReceiver` (`UdpSnmpNotificationReceiver`) | originator / receiver (RFC 3411 §3.1.3) | `Sender`/`Receiver` | `SnmpNotifications.Trap(oid, sender).SendAsync()`, `Inform(...)` acknowledged or `false`; the receiver is a multi-consumer stream of notifications and acknowledges informs |
| **view** / **VACM** | `Vacm`, `VacmView`, `VacmAgent` | MIB view, group, access (RFC 3415) | — | what a group may read, write and be notified of |
| **probe** | `SnmpProbe`, `SnmpTargetProbe` | — | `Probe` | is it there, and is it an agent: a ping, then one read; `Test-SnmpTarget` |
| **circuit** | `IFathomCircuit`, `FathomCircuit` | — | circuit breaker | the breaker's state on a wire, readable at any time: closed, open, half-open, isolated, none |
| **template** | `ISnmpTemplateExporter`, `ZabbixTemplateExporter`, `PrometheusTemplateExporter` | — | `Exporter` | a monitoring definition for another system, exported from a variable set or a plan |
| **store** | `FathomSampleStore`, `FathomStoreDbContext` | — | `Store`, `DbContext` | the durable store of samples and notifications on EF Core |

Retired words, never in prose: *fleet*, *landscape*, *inventory*, *world*, *device set*, *roster*, *datum*,
*collector*, *poller*, *scheduler*, *fan-out*, *fold* (say merge), *snapshot* as the noun for an
`SnmpVariableSet` (the verb `GetSubtreeAsync` stays), *the catalog* and *the MIB provider* (say the MIB),
*document* for the configuration (it is **the configuration**; a JSON document, a YAML document and this document keep the word), *plan* for the whole file (a **plan** is only an `FathomPollPlan`, what to poll, built from each `Watches:` entry at run time), *watcher* and *watch* as the type or verb (the type is the **monitor** and the verb is **observe**; `Watches:` is
the configuration's section, and *watching* the practice), *listener* for the notification receiver (the agent's
`UdpSnmpListener` keeps its word), *notifier* (say sender), *session* (the runspace is the session; the root
is the context), *transport* (say exchange). The CLI's commands are `get`, `walk`, `table`, `set`, `probe`, `describe`, `resolve`,
`export`, and — with a configuration (`--config fathom.yaml`) — `identify`, `neighbors`, `links`, `watch`, `config show`,
`config validate`; each mirrors
a cmdlet (`get` is `Get-SnmpValue`, `probe` is `Test-SnmpTarget`, `describe` is `Get-SnmpMibNode`, `config show` is `Get-FathomConfiguration`), and its options
are long words (`--community`, `--snmp-version`, `--timeout`, `--output`), never Net-SNMP's letters.

One verb per action in teaching pages: a read by name = `GetVariablesAsync`; a snapshot = `GetSubtreeAsync`; a wide read
= `env.GetAsync`; a poll = `Watch(plan)`; the configuration's poll = the plane; a trap = `SnmpNotifications.Trap`.

Variable names in every example, always the same: `mib` (an `SnmpMib`), `target`, `channel`, `factory`
(`ISnmpChannelFactory`), `services` (an `IServiceCollection` until built; `provider` once built), `configuration` (a `FathomConfiguration`; `$configuration` in PowerShell), `context`
(a `FathomContext`), `env` (the environment), `scope`, `node`, `plan`, `monitor`, `plane`, `sample`, `set` (an
`SnmpVariableSet`), `table`, `agent`, `listener`, `receiver`, `sender`, `notification`, `status`.

## 3. Rules for every page

1. **Every identifier is defined on the page** — in the example, in a "Setup" block at the top, or by a
   link to the page that defines it. A reader who lands from search must be able to compile the block.
   The standard Setup block:

   ```csharp
   using Fathom;
   using Fathom.Snmp;

   using FathomContext context = FathomContext.From(new FathomConfiguration()
       .Environment("lab", env => env.Target("core-1", "10.0.0.1", t => t.WithCommunity("public"))));
   ISnmpChannelFactory factory = context.Channels;
   SnmpMib mib = context.Mib;
   SnmpTarget target = context.Environments.Targets["core-1"].Target;
   ```

2. **Simplest first.** The first example on a page is the shortest thing that works. Options, DI and
   production shape come after, each in its own section, each building on the one before.
3. **One concept per example.** Do not combine operations unless the earlier one was already shown.
4. **Show the output.** Every example that prints or returns something is followed by an `Output`
   fence (```` ```text ````) with what the reader will see. PowerShell pages: an `Output` block under
   every example.
5. **Tutorials teach, how-tos do, concepts explain, reference lists.** No theory in a tutorial step (link to
   the concept); no narrative history ("this used to…") anywhere — that goes to CHANGELOG.
6. **Each block lives once.** If two pages need the same code, one has it and the other links to it.
7. **Names from §2 only.** Never "environment", "fleet", "landscape", "device set", "the catalog", "scope" for
   the whole environment; never `mib` for a `MibChannel`.
8. **Prerequisites and Next steps** sections on every tutorial and how-to page.
9. **A rule the docs state is a rule the code makes structural.** Where a page tells a reader an invariant
   ("one name is one agent", "a target declared twice is one target", "the verb must be an approved
   PowerShell verb"), the page names the *type* that holds it — the set, the dictionary, the enumeration
   constant — rather than describing a check. This is [CONVENTIONS §3a](../docs/CONVENTIONS.md), and the
   docs need the same discipline for the same reason: prose a reader has to remember is prose that goes
   stale, while "`agents:` is a map, so the name is the key" is something they can see in their own file.
   `reference/config-file.md` states the list-vs-map rule once and every section inherits it.
10. **Configuration is shown both ways** (2026-11-30). Wherever a page configures Fathom it shows the configuration
    without a file and the YAML a file says for the same thing, so a reader takes whichever they need and never has to
    translate:
    - **C# pages** — a DocFX tab group: `# [C#](#tab/csharp)` over the snippet (§4) and `# [fathom.yaml](#tab/yaml)` over
      the YAML, headed `<!-- configuration: name -->`, the group ended by a line `---`. The page's subject leads: the
      configuration reference opens on the YAML, every other page on the C#. The region's method is marked
      `[ConfigurationExample("name")]` and returns the `FathomConfiguration` it built; `ConfigurationPairTests` binds the
      YAML with the product's own YAML reader and binder and fails unless the two are one configuration — so the YAML keeps
      the comments a person wrote, and still cannot drift. What only code can say (a decorator, a sink registered as a
      type, a delegate) stays in the C# tab, and a YAML comment says it is there.
    - **PowerShell pages** — the configuration built with the cmdlets, then written with `Export-FathomConfiguration`
      and shown with `Get-Content`: the YAML is the example's `Output`, so `DocumentationExampleTests` holds it to the
      cmdlets. A page that reads a file (`Set-FathomContext -Path`) also shows the cmdlets that build the same context.
    - **A whole file with no twin still binds.** A file to start from, or one an operator copies, may stand as YAML alone;
      any fence that opens `Fathom:` at the margin is bound by `ConfigurationPairTests.Every_whole_file_a_page_shows_binds`
      with the same reader and strict binder, leaving out the sections a part beyond the core claims.
    - **Names, not instances.** A face says what it means: `sysName`, `ifDescr`, `ifTable` — a name means every instance
      it names — and writes an instance (`ifDescr.3`) only when it means that one row.

## 4. C# examples are usage, copied from programs that build

A C# example is a `#region` of a program in `samples/` that builds with the solution (`dotnet build Fathom.slnx`
in CI builds all six; none is run there) — the Azure SDK's snippet convention. On the page, the fence is headed
by a marker naming its region, and its code is the region word for word:

````markdown
<!-- snippet: read-one-value -->
```csharp
…the region's lines, dedented…
```
````

`SnippetTests` (`tests/Fathom.Snmp.Core.Tests`) compares every marked fence with its region, fails on a fence that
drifted, a marker that names no region, and a region no page shows; `FATHOM_WRITE_SNIPPETS=1` writes the fences
from the regions. So a renamed member breaks the program, and the program's fix reaches the page — never the page
alone. A fence with no marker is not checked, and is the exception to justify (the list is at the end of this
section). Its output is what a run of that program printed:

- **Recipes:** every recipe on `cookbook.md` is a `#region` in `samples/Cookbook/Program.cs`, named for the
  recipe; the outputs are from `dotnet run --project samples/Cookbook` (its README).
- **Every other page:** its C# is in `samples/Snippets`, one file per page in the page's folder
  (`Concepts/Components.cs` is `concepts/components.md`, `Tutorial/Watch.cs` is `tutorial/05-watch.md`), one method
  per example; the method's parameters are what the page's Setup block or an earlier example defined, so they
  stay outside the region. Region names start with the page's name (`components-channel`, `tutorial-watch-plan`).
  `Program.cs` is the landing page's example, a whole program that serves its own device (`dotnet run --project
  samples/Snippets`); the rest is built, not run, and an output a page shows for it is what that method printed
  run against agents served on loopback.

The region is the **usage**, not the program's scaffolding:

```csharp
Recipe("3. Read one value by name");                                    // scaffolding: outside the region
#region read-one-value
IFathomTargetNode core = environment.Scopes["dc-a"]["core-1"];
SnmpVariableSet read = await core.GetVariablesAsync(["sysName.0", "sysUpTime.0"]);
string name = read.Get<string>("sysName.0");
#endregion
Print($"sysName.0 = {name}; sysUpTime.0 = {read["sysUpTime.0"]}");    // printing: outside the region
```

Rules (a review checks them; `SnippetTests` checks only that a marked fence is its region):

- A region never contains `[Fact]`, `[Theory]`, `Assert.`, a method signature, or a program's own helpers
  (`Recipe`, `Print`, `Serve`).
- Setup that the page's Setup block covers (`factory`, `mib`, `target`) stays outside the region.
- An example's output is copied from a run, never typed.
- Region names are kebab-case and unique across the repository.
- A type the page teaches the reader to write — an `ISnmpQueryable` fake, an `ISnmpExchange`, a decorator, an
  `IMibRowBound<T>` record, a `[MibModule]` class — is usage, and is a region of its own. C# cannot put a type and
  statements in one region, so a page never shows them in one fence: the type's fence, a sentence, then its use.
- A snippet compiles the way a reader's program does: the files are in `namespace Snippets.*`, outside `Fathom`,
  with the `using` lines the page names. Inside a `Fathom.*` namespace the enclosing namespace wins every lookup.
  That once hid a `SnmpNotifications` in both `Fathom` and `Fathom.Snmp`, and every page had to qualify it. The fix
  was in the library, not on the pages: `DesignConformanceTests` now fails on any public name declared in two Fathom
  namespaces.
- When a piece built by hand seems to lack something (names, a credential, a clock), the example composes the piece
  that supplies it — `new SnmpChannel(…).WithMib(mib)`, a v3 target from the sender factory — rather than the prose
  explaining the gap or the output showing it.

Test-only helpers (`Str(...)`, `Rig(...)`, `_rig.Target(...)`) must not appear inside a region; use the
public API or hoist the helper call above the region into a named variable.

**A page is one program.** A region compiles inside a method of its own, so it cannot see that its page declares a name
twice, needs a `using` it never shows, or puts a type before a statement. `PageProgramTests` puts the blocks of the
quickstart, the front page and each tutorial step together as the page tells its reader to (`using` lines first, the Setup,
the page's blocks in order, types last) and compiles that; the quickstart and the front page are also run, and print the
outputs they show. So a page's `using` lines are a region of their own, two blocks of one page never declare the same name,
and what a step takes from an earlier one is said in its Prerequisites.

**The exceptions.** Three of the site's 197 C# fences are not regions, each for a reason a region cannot meet:

| Page | Fence | Why it is not a region |
| --- | --- | --- |
| `cookbook.md`, Setup | `using Fathom;` … four `using` directives | directives alone, not code; the cookbook program's own list adds its scaffolding (`Fathom.Snmp.Cli` for the YAML adapter, `System.Text` for its served devices) |
| `how-to/extend-fathom.md` §4 | `public sealed class DatadogProfileExporter(string name) : ISnmpTemplateExporter` | its `Export` body is `...`, the format the reader writes; the line that uses it is a region, compiled against a stand-in with the same members |
| `reference/analysis.md`, Sinks | `public sealed class ParquetSink(…) : IFathomSink, IFathomSinkKind` | the summary's use is `...`, the Parquet writer the reader brings; its registration is a region, compiled against a stand-in with the same members |

A new fence is a region unless it is one of these kinds — directives alone, or a type whose body is the reader's to
write — and a fence of those kinds is added to this table.

## 5. PowerShell pages

- The learning path is numbered and needs no hardware: step 00 starts the lab (`dotnet run --project samples/Lab`,
  two switches on loopback, defined once in `samples/Lab/LabDevices.cs`) and points the session at it
  (`Set-FathomContext -Path ./samples/Lab/lab.yaml`). Every PowerShell page — the guide, its quickstart, the
  cookbook, `about_Fathom`, every cmdlet page and the repository README's quickstart — runs against that lab. The
  README's C# fences are regions (`samples/Snippets/Readme.cs`) and its YAML is paired with its code, as a page's are.
- **PowerShell examples are run, not trusted.** A page that carries
  `<!-- examples: run against samples/Lab by DocumentationExampleTests -->` has every ```` ```powershell ````
  block run in order against the lab by `tests/Fathom.Snmp.PowerShell.Tests/DocumentationExampleTests.cs`, and
  the ```` ```Output ```` block under it compared with what it printed. Outputs are generated, never typed:
  `FATHOM_DOCS_WRITE=1` (with `FATHOM_DOCS_PAGE=<file>.md` for one page) writes them; review the diff. The
  same test enforces the rules below over each block's syntax tree. A block the test cannot take (installing
  the module) carries `<!-- not run: why -->` on the line above it. The test fails if a PowerShell page
  stops opting in.
- **The cmdlet pages are the module's Get-Help.** `./tools/build-help.ps1` compiles them with platyPS
  (`Microsoft.PowerShell.PlatyPS` 1.0.3) into `src/Fathom.Snmp.PowerShell/en-US/Fathom.Snmp.PowerShell.dll-Help.xml`,
  and `about_Fathom.md` into `about_Fathom.help.txt`; both ship with the module. Run it after editing a page:
  `HelpTests` fails while the shipped help says something the pages no longer do.
- Every example is followed by its output.
- Cmdlet reference pages (platyPS): Example 1 is the simplest call; shared prose ("which target a call
  addresses", "errors", "one context per runspace") lives once in `about_Fathom` and each cmdlet page links to it in one sentence;
  parameter descriptions are specific to the cmdlet (a receiver's `-Port` is where it binds).
- Full parameter names, no aliases, no positional parameters, no backtick continuations; splat long calls.
- The read cmdlets emit the SDK's own `SnmpVariableSample`; a page that shows a value shows how to cast it
  (`[string]$_.Value`, `[long]$_.Value`, `[timespan]$_.Value`).

## 6. Front door first, then down (2026-12-18)

Thomas, 2026-12-18: a reader starts where a program starts — the main entry points — not with hand-built channels.
So every learning path (the quickstarts, the tutorial, the concept and how-to orders in `toc.yml`) is **top down**:

1. **The front door first.** The first example of a path is a configuration, a `FathomContext` and a device read by
   name through it (`context.Environments.Targets["core-1"].GetVariablesAsync([...])`, `GetAsync(SnmpV2Mib.SysName)`).
   Walks, tables, the environment, watching and files build on that same context. **MIBs come early** (Thomas,
   2026-12-18): configuring, importing and compiling a vendor's MIB is tutorial step 3, right after the environment,
   because every read after it is in the MIB's names.
2. **The layer underneath last.** `Oid`, `Varbind`, `SnmpTarget`, the exchange, `ISnmpChannel`, codecs, decorators
   and handlers are taught after the reader has used the context: tutorial step 10, `concepts/components.md` and
   `concepts/channels-and-decorators.md` at the end of Concepts, and the *Advanced and extending* how-to group. A
   served lab device that an example needs is framed as lab-only scaffolding, not as the first thing to learn.
   The one bottom-up path is the second tutorial, `parts/` (2026-12-21, the layered-SDK proposal): it sits after the
   first in `toc.yml`, the C# quickstart links both, and it is for the developer who builds on the layers directly.
   The how-to groups run in the order a deployment grows (2026-12-21, the enterprise docs review): *Everyday tasks*,
   *Build applications*, *Operate* (run, deploy, monitor, harden, troubleshoot, scale, resilience: the operator's
   pages in one place), *Serving agents*, then *Advanced and extending*.
3. **Components alone, when you get there.** `concepts/components.md` still shows each component at its smallest
   with nothing above it, then what it composes into, with one small left-to-right mermaid diagram per step (boxes
   are components, arrows the verb that composes them, ≤ 8 nodes), and each how-to page states the smallest
   component it needs and the larger composition it fits.

## 7. Maintaining this

- `docfx/articles/toc.yml` is the map; `reference/feature-catalog.md` is the completeness ledger — every
  public entry verb and every cmdlet appears in it with the page that teaches it. Both are kept by hand.
- `.github/workflows/docs.yml` builds the site (`docfx docfx/docfx.json`, after a Release build so the API
  reference sees generated types) on every push and pull request, and publishes it to GitHub Pages from
  `main`. It passes no `--warningsAsErrors`, so it proves DocFX still renders the docset, not that every link
  resolves.
- `DocumentationExampleTests` (`tests/Fathom.Snmp.PowerShell.Tests`) runs every opted-in PowerShell page against
  the lab and fails on output that drifted, on a page-rule violation (§5), and on a PowerShell page or cmdlet
  page that does not opt in.
- `HelpTests` (`tests/Fathom.Snmp.PowerShell.Tests`) fails while the help `./tools/build-help.ps1` committed under
  `src/Fathom.Snmp.PowerShell/en-US` differs from `docfx/powershell`: each cmdlet's synopsis and example count,
  each example's code word for word and free of markdown fences, and `about_Fathom`.
- `DocumentationClaimsTests` (`tests/Fathom.Snmp.Core.Tests`) reads every `.md` under `docs/`, `design/` and `docfx/` (not
  `_site`, not an archive folder) and fails on a test a page claims as evidence ("verified by", "pinned by",
  "tested by", "proven by", "covered by") that no test file names, and on a `src/…` or `tests/…`
  `file.cs:line` citation to a missing file or past the end of one.
- `ConfigurationPairTests` (`tests/Fathom.Snmp.Core.Tests`) binds every YAML fence headed `<!-- configuration: name -->` and
  fails unless it is the configuration its `[ConfigurationExample("name")]` method builds, on a marker with no method,
  a method no page shows, and a YAML face whose C# face is not on the same page (§3, rule 10).
- `SnippetTests` (`tests/Fathom.Snmp.Core.Tests`) fails on a marked C# fence that differs from its `#region` (§4), a
  marker naming no region, and a region no page shows; `FATHOM_WRITE_SNIPPETS=1` renders the fences.
- `MirroredPageTests` (`tests/Fathom.Snmp.Core.Tests`) renders the design document the site publishes
  (`reference/rfc-conformance.md`) from `docs/` and fails on a copy that drifted;
  `FATHOM_WRITE_PAGES=1` renders them. Edit the file in `docs/`, never the copy.
- `DesignConformanceTests.The_diagnostics_page_shows_the_catalogue_block_by_block` (`tests/Fathom.Snmp.Core.Tests`) renders
  `reference/diagnostics.md`'s event tables, each marked `<!-- event-ids: 10xx -->`, from the `[LoggerMessage]` attributes
  of every assembly under `src/` that declares one, as `docs/EVENT-IDS.md` is rendered. It fails on a table that drifted,
  a block with no table or no row in the page's ranges table, and a marker or row naming no block;
  `FATHOM_WRITE_EVENT_IDS=1` renders the tables. The headings and prose around them are the page's. Beside it, `Every_warning_and_error_is_filed_on_the_diagnostics_page` fails on a
  warning or error that opens no bullet on the page's three lists of failures (marked `<!-- failures: logged and thrown -->`,
  `logged, not thrown` and `quietly degraded`), on an id filed as both thrown and not thrown, and on a list naming an id
  nothing declares. Which list an event belongs on is the writer's call, made by reading its call site.
- Nothing checks the unmarked C# (the three fences §4 lists), dead links, TOC coverage or YAML style; those are review's.
