<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# The documentation: information architecture and style contract

This is the binding contract for every page under `docfx/` and for the repository README. It was written
on 2026-09-03 after a page-by-page review found the same four defects on most pages: identifiers used
without being defined (`mib`, `env`, `factory`, `watcher`), whole test methods shown as examples, sections
ordered by audience rather than by what a reader must already know, and the same block repeated on three
or four pages. The goals, in order: **ease of learning**, **completeness**, **one clear vocabulary**.

The shape follows Microsoft Learn's SDK documentation (Overview → Get started → Tutorials → Concepts →
How-to guides → Reference → Samples) and the Azure SDK for .NET conventions for test-verified snippets.

## 1. The site map

```
docfx/
  index.md                              landing: what Fathom is, one 10-line example, where to go
  articles/
    toc.yml
    overview.md                         the three surfaces (SDK / PowerShell / CLI), the packages, the vocabulary table
    get-started/
      install.md                        prerequisites, packages, sibling repo, Import-Module, the CLI tool
      quickstart.md                     C#: read a device in five minutes, no hardware (a served SnmpVariableSet), with output
      quickstart-powershell.md          PowerShell: start the lab → Set-FathomContext → Get-SnmpValue, with output
      quickstart-cli.md                 CLI: fathom get / walk / table, with output
    learn/                              the learning paths: one per face, in levels, over every other page (§8)
      index.md                          which path; the shared steps; the levels side by side; which kind of page answers what
      snmp-and-fathom.md                SNMP and Fathom's words with no code; one task, three faces (C# member, cmdlet, command)
      coming-from-net-snmp.md           Net-SNMP's tools and options beside the commands and cmdlets; what differs; what is not built
      lab.md                            what the lab serves, starting it, pointing each face at it; a recording, with no checkout
      csharp.md                         seven levels; no code of its own: each hint names the section whose region solves it
      powershell.md                     six levels, the last unattended scripts; its solutions run against the lab (§5)
      cli.md                            six levels, the last scripts on exit codes; outputs copied from runs; a quick reference
    tutorial/                           "Build a monitored environment" — ONE running example, each step builds on the last
      index.md                          what you will build, the steps, the running example (a lab of served devices)
      01-read-one-value.md              Oid · Varbind · SnmpValue · SnmpTarget · ISnmpChannel · GetAsync · batching
      02-read-by-name.md                SnmpMib (this is `mib`) · Reference · Describe · ReadAsync · SnmpVariableSet · Mibs:
      03-walk-and-tables.md             WalkAsync · Table · typed rows (Fathom.Mibs) · LINQ over a variable set
      04-the-environment.md             FathomConfiguration · FathomContext · FathomEnvironment · IFathomScope · IFathomTargetNode · SnmpVariableSetCollection · Where · Scopes · AddFathom
      05-watch.md                       FathomPollPlan · Observe · FathomMonitor · await foreach · Current · Status · FathomDataPlane · Windows · Watches:
      06-serve-and-proxy.md             SnmpVariableSet.Serve · a proxy · plane.Serve() → SnmpServedTwins · SnmpTwin · traps and informs
      07-export-a-template.md           Zabbix / Prometheus from a variable set; verified against a real Zabbix
      08-configure-from-a-file.md       YAML → the same environment · fathom-service
      09-keep-history.md                the EF store: spool, history, retention
    concepts/
      components.md                     every component, usable ALONE at the smallest level, then composed — with a diagram per step
      model.md                          the vocabulary; a value is f(target, oid, time); the three axes
      where-a-fact-is-said.md           cardinality decides the source; the tree vs policies; branches union; selection is not assignment
      mib-and-names.md                  what `mib` is, where it comes from, the null-default rule, context.Mib
      channels-and-decorators.md        handlers vs observers; the decorator ordering rule; policies
      watching.md                       the plan, Observe at each tier, the tick, Current/Status, the sample's stamps, the plane, lifetime
      streams-and-queries.md            a stream is IAsyncEnumerable; pull and push as equals; hot; back-pressure; streaming vs non-streaming operators
      composition.md                    by hand and through DI: the same graph two ways
      security.md                       v1/v2c communities, v3 USM, VACM, engine identity — the concepts only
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
      13-explore-the-drive.md
      cookbook.md                       recipes, one task each, run against the lab
    reference/
      fluent-surface.md                 the chain tables (was sdk/index.md)
      config-file.md                    the YAML schema, every key, types, defaults, refusals, each source's spelling of a key
      expressions.md                    the text grammar of When / Where / Observed / a rule's When: target and sample members, quoting, refusals
      file-formats.md                   every file and output beside the configuration: variable sets, recordings, MIBs and their cache, engine state, credentials, CLI records, templates, HTTP, the store, telemetry
      errors.md
      diagnostics.md
      rfc-conformance.md                (generated from docs/)
      architecture.md                   (generated from docs/) — build log/backlog moved to roadmap.md
      roadmap.md
      conventions.md                    (generated from docs/) — for contributors
      coverage.md                       (generated from docs/)
      feature-catalog.md                every feature → the page that teaches it
    cookbook.md                         recipes; first rungs first; every recipe a usage-only snippet
    configuration-cookbook.md           everyday tasks as complete configuration files (samples/Configs), each with what it needs beyond the file and how to run and check it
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
| **node** | `IFathomNode` (`FathomContainer`) | — | `Node` | anything in the tree: environment, scope, target node, variable branch — every node answers `ISnmpQueryable` (`GetAsync`, `WalkAsync`) and `IFathomPollable` (`Observe`), holds its `Configuration` section and its `PollOverrides`, and stamps samples with its tier |
| **target node** | `IFathomTargetNode` (`FathomTargetNode`) | management target (RFC 3413 §2) | `Node` | one device in the tree: its `Target`, its `Variables` (the branches), its `Circuit` (the breaker's state); its branches share one channel, so what is due at one cadence is one PDU |
| **target** | `SnmpTarget` | management target (RFC 3413 §2) | — | where and how to reach one device: endpoint (a literal or a name, resolved through discovery), version, community or USM user, and its wire words `Timeout`, `Retries`, `Breaker`, `Deadline`, `InFlight`, `Rate`; a value record — the same words are the same target |
| **branches union** | `FathomEnvironmentComposition.Branches` | — | — | every level's `Variables` are ADDED to the levels above; a prefix named twice is one branch taking the nearest level's words. Say *added to*, *unioned*; never *replaces*, *overrides* or *wins whole* for branches — that language belongs to the scalar words |
| **variable branch** | `ISnmpVariableScope` (`SnmpVariableScope`) | object type subtree (RFC 2578) | `Scope` | the leaf of the tree: what a target watches beneath one OID prefix (`system`, `ifTable`), with its own cadence and wire words; `Refine` is its last word on a plan |
| **channel** | `ISnmpChannel` (`SnmpChannel`, `V3SnmpChannel`) | command generator (RFC 3411 §3.1.3) | `Channel` (gRPC `Channel`) | a client bound to one target: `GetAsync`, `WalkAsync`, `SetAsync`, `ReadAsync(names)`; minted by `ISnmpChannelFactory` (`Create(target)`, `Create("profile")`), deserialising through the MIB, decorated by `SnmpChannelDecorator` |
| **channel profile** | `SnmpChannelProfileOptions` (`Channels:`) | — | keyed service | a named way to reach a device, minted on demand and never polled; also `[FromKeyedServices("name")] ISnmpChannel`, which may name a target in the tree instead (one name, one device) |
| **exchange** | `ISnmpExchange` (`UdpSnmpExchange`, `ResilientSnmpExchange`) | transport mapping (RFC 3417) | — | one request, one reply: the shared socket set (dual-mode IPv6, demultiplexed by request id), and, above it, the target's resilience pipeline; sized by `Exchange:` |
| **PDU** | `Pdu` | PDU (RFC 3416) | — | one request or reply, a list of varbinds |
| **varbind** | `Varbind` | variable binding (RFC 3416 §2.1) | — | one (OID, value) pair, the wire pair |
| **object identifier** / OID | `Oid` | OBJECT IDENTIFIER (RFC 2578) | `Oid` | the dotted name of one object; `Oid.Parse("1.3.6.1.2.1.1.5.0")` |
| **value** | `SnmpValue` | ObjectSyntax (RFC 2578) | `Value` | a typed SMI value; `As<T>()` converts |
| **the MIB** (`mib`) | `SnmpMib` (`SnmpMibSource`) | MIB modules (RFC 2578 §3) | — | the corpus: names ↔ OIDs ↔ types. `SnmpMib.Default` is the embedded standard set; `Mibs:` adds directories (globs, followed) and modules; `mib.Reference(name)`, `mib.Resolve`, `mib.Describe(oid)`; an immutable value, re-folded when its files change |
| **module** / **node** / **subtree** | `MibModule`, `MibNode`, `MibSubtree` | information module, node, subtree | — | one `DEFINITIONS ::= BEGIN … END`; one labeled node (`Kind`, `Syntax`, `Access`); every node beneath a prefix |
| **object reference** | `SnmpObjectReference` | object (RFC 2578) | `Reference` | "which object": a name or an OID, resolved by the MIB on the way in |
| **variable set** | `SnmpVariableSet` | variable (RFC 3416 §2.1) | `Set` | one device's variables, keyed by OID and typed by the MIB: what `ReadAsync` and `SnapshotAsync` return, what an agent serves (`Serve`), what you diff (`SnmpVariableDiff`) and export |
| **table** / **row** | `SnmpTable`, `SnmpRow` | conceptual table / row (RFC 2578 §7.1.12) | `Table`/`Row` | `SnmpTable.Shape(mib, "ifTable", walk)`, `TableAsync`; a row is its index and its columns; a typed row binds itself (`IMibRowBound<T>`) |
| **sample** | `SnmpVariableSample` | variable (RFC 3416 §2.1) | `Sample` | one measurement of one object at a moment, stamped with the environment, scope and target it came from |
| **monitor** | `FathomMonitor` | — | `Monitor` | what `Observe(plan)` hands back at any depth: a live merge of every poll beneath, an `IAsyncEnumerable<SnmpVariableSample>` for as many readers as attach, with `Current` (the latest sample of every object), `Status` (the polls' own counters, folded), `Windows(width)` |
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
`SnmpVariableSet` (the verb `SnapshotAsync` stays), *the catalog* and *the MIB provider* (say the MIB),
*document* for the configuration (it is **the configuration**; a JSON document, a YAML document and this document keep the word), *plan* for the whole file (a **plan** is only an `FathomPollPlan`, what to poll, built from each `Watches:` entry at run time), *watcher* and *watch* as the type or verb (the type is the **monitor** and the verb is **observe**; `Watches:` is
the configuration's section, and *watching* the practice), *listener* for the notification receiver (the agent's
`UdpSnmpListener` keeps its word), *notifier* (say sender), *session* (the runspace is the session; the root
is the context), *transport* (say exchange). The CLI's commands are `get`, `walk`, `table`, `set`, `trap`, `probe`, `describe`, `resolve`,
`export`, and — with a configuration (`--config fathom.yaml`) — `identify`, `neighbors`, `links`, `watch`, `config show`,
`config validate`; each mirrors
a cmdlet (`get` is `Get-SnmpValue`, `trap` is `Send-SnmpTrap`, `probe` is `Test-SnmpTarget`, `describe` is `Get-SnmpMibNode`, `config show` is `Get-FathomConfiguration`), and its options
are long words (`--community`, `--snmp-version`, `--timeout`, `--output`), never Net-SNMP's letters.

One verb per action in teaching pages: a read by name = `ReadAsync`; a snapshot = `SnapshotAsync`; a wide read
= `env.GetAsync`; a poll = `Observe(plan)`; the configuration's poll = the plane; a trap = `SnmpNotifications.Trap`.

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
    - **Sample files** (2026-12-12) — `configuration-cookbook.md` shows complete files from `samples/Configs`, headed
      `<!-- sample: name.yaml -->`, each in a tab beside the same recipe as a PowerShell data file (`<!-- sample: name.psd1 -->`),
      the hashtable a script hands `Set-FathomContext -Properties`; files rather than pairs: a file is what an administrator copies, and a C# twin of a
      whole production file teaches nothing the reference's pairs do not. Each section's C# is beside its YAML in
      `reference/config-file.md`, and `SampleConfigurationTests` holds every file to the host's reader (§7).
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
SnmpVariableSet read = await core.ReadAsync(["sysName.0", "sysUpTime.0"]);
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

## 6. Components: each usable alone, then composed — and drawn

The reader must be able to SEE the components and use each one at the smallest level before composing it.
`concepts/components.md` is the page for that, and every concept and tutorial page follows its rule:

1. **Alone first.** For each component — `Oid`/`Varbind`/`SnmpValue`, `SnmpTarget`, `ISnmpChannel`,
   the MIB (`SnmpMib`), `SnmpVariableSet`, `IFathomScope`/`FathomEnvironment`, the monitor and the plane,
   the agent, the twin, the exporters, the store — show the smallest complete use with nothing else (a
   single channel created by hand: `new SnmpTarget{…}` + `factory.Create(target)`, no environment, no DI),
   then what it composes INTO (channels grouped into a scope; a scope observed into a monitor; the plane
   served into twins…).
2. **One diagram per composition step**, as a ```` ```mermaid ```` fence (rendered by GitHub and by DocFX's
   modern template): boxes are components, arrows are the verb that composes them (`Create`, `Where`,
   `Observe`, `Serve`, `As`), so the diagram reads as code. Keep them small (≤ 8 nodes) and left-to-right.
3. **Independent and together.** Each how-to page states which component it needs at minimum and which
   larger composition it fits, linking the components page anchor.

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
- `DocumentationClaimsTests` (`tests/Fathom.Snmp.Core.Tests`) reads every `.md` under `docs/` and `docfx/` (not
  `_site`, not an archive folder) and fails on a test a page claims as evidence ("verified by", "pinned by",
  "tested by", "proven by", "covered by") that no test file names, and on a `src/…` or `tests/…`
  `file.cs:line` citation to a missing file or past the end of one.
- `ConfigurationPairTests` (`tests/Fathom.Snmp.Core.Tests`) binds every YAML fence headed `<!-- configuration: name -->` and
  fails unless it is the configuration its `[ConfigurationExample("name")]` method builds, on a marker with no method,
  a method no page shows, and a YAML face whose C# face is not on the same page (§3, rule 10).
- `SnippetTests` (`tests/Fathom.Snmp.Core.Tests`) fails on a marked C# fence that differs from its `#region` (§4), a
  marker naming no region, and a region no page shows; `FATHOM_WRITE_SNIPPETS=1` renders the fences.
- `MirroredPageTests` (`tests/Fathom.Snmp.Core.Tests`) renders the design documents the site publishes
  (`reference/coverage.md`, `reference/rfc-conformance.md`) from `docs/` and fails on a copy that drifted;
  `FATHOM_WRITE_PAGES=1` renders them. Edit the file in `docs/`, never the copy.
- `DesignConformanceTests.The_diagnostics_page_shows_the_catalogue_block_by_block` (`tests/Fathom.Snmp.Core.Tests`) renders
  `reference/diagnostics.md`'s event tables, each marked `<!-- event-ids: 10xx -->`, from the `[LoggerMessage]` attributes
  of every assembly under `src/` that declares one, as `docs/EVENT-IDS.md` is rendered. It fails on a table that drifted,
  a block with no table or no row in the page's ranges table, and a marker or row naming no block;
  `FATHOM_WRITE_EVENT_IDS=1` renders the tables. The headings and prose around them are the page's. Beside it, `Every_warning_and_error_is_filed_on_the_diagnostics_page` fails on a
  warning or error that opens no bullet on the page's three lists of failures (marked `<!-- failures: logged and thrown -->`,
  `logged, not thrown` and `quietly degraded`), on an id filed as both thrown and not thrown, and on a list naming an id
  nothing declares. Which list an event belongs on is the writer's call, made by reading its call site.
- `ConfigurationReferenceTests` (`tests/Fathom.Snmp.Core.Tests`) fails on a key of the schema that is not the first cell of a
  table row under its section's heading in `reference/config-file.md`, and on a key of a section another package claims
  (`[FathomSection]`: `Store`, `AgentX`) that is not a row under that section's `###` heading.
- `SampleConfigurationTests` (`tests/Fathom.Snmp.Core.Tests`) reads every file under `samples/Configs` as a host does (the
  YAML provider, `AddFathom()` with the packages that claim sections, every validator, the composed tree, each watch's
  objects resolved by the MIB), allowing only a path or an interface the test machine lacks and a secret the file leaves
  to a credentials directory; and fails on a file `configuration-cookbook.md` does not show word for word under
  `<!-- sample: name.yaml -->`. `FATHOM_WRITE_SNIPPETS=1` writes the page's copies.
- `HashtableSampleTests` (`tests/Fathom.Snmp.PowerShell.Tests`) reads each `samples/Configs/*.psd1` as a script does
  (`Import-PowerShellDataFile`, then `-Properties`' own transformation) and fails on a key or a value that differs from
  the YAML beside it, a duration compared by the time it means.
- `ExpressionReferenceTests` (`tests/Fathom.Snmp.Core.Tests`) compiles every expression `reference/expressions.md` lists
  under `<!-- expressions: target -->` and `<!-- expressions: sample -->`, through a policy's and a rule's `When`.
- `FileFormatTests` (`tests/Fathom.Snmp.Core.Tests`) reads each example file `reference/file-formats.md` heads with
  `<!-- format: name -->` with the product's reader (a variable set, a recording, which must also write back as shown,
  an engine state file, a credential).
- `LearningPathTests` (`tests/Fathom.Snmp.Core.Tests`) resolves every link on the pages under `learn/` to a file and, with
  an anchor, to one of that file's headings, so a renamed heading a path sends readers to fails the build; and fails when
  the PowerShell or the CLI path links to a page that holds C# (§8).
- Nothing checks the unmarked C# (the three fences §4 lists), dead links outside `learn/`, TOC coverage or YAML style;
  those are review's.

## 8. The learning paths (2026-12-11)

The pages above were each correct and tested, and there was no route through them for a reader. A C# developer had a
quickstart, a nine-step tutorial and twenty-four how-to guides; an administrator had a fourteen-step PowerShell path, and
at a terminal, a quickstart and one reference page of 800 lines. No page said which to read for a skill, what to try,
or when a reader knew enough to go on. An administrator had no page that explained SNMP without C#, nothing that set
Net-SNMP's tools beside Fathom's, and nothing on a script that runs with no one at the keyboard.

### What the sources say

Every source was fetched and read on 2026-12-11.

| Source | Rule | What it decides here |
| --- | --- | --- |
| [Diátaxis](https://diataxis.fr/start-here/), [tutorials and how-to guides](https://diataxis.fr/tutorials-how-to/), [the compass](https://diataxis.fr/compass/) | Four kinds of page, sorted by action or knowledge, study or work. Basic and advanced is "a common but understandable conflation" of tutorial and how-to: a how-to may be basic, a tutorial advanced. | A stage is a label on a level, not a kind of page. A path sequences pages of every kind, and its landing page says which kind answers which question. |
| [Microsoft Learn content types](https://learn.microsoft.com/training/support/learn-content-types) | A learning path is modules "in a specific order so that the modules build on one another", each with its level, "By the end of this module…", prerequisites, an exercise, an assessment and a summary. | Levels in order, each with a stage, *What you'll learn*, *Before it*, *Read*, *Try it* and *Check yourself*. |
| [Kubernetes page content types](https://kubernetes.io/docs/contribute/style/page-content-types/), [the Good Docs Project's tutorial template](https://www.thegooddocsproject.dev/template/tutorial) | A tutorial states its objectives, what to have before you begin, and what's next; a quickstart shows sample output, so a reader can confirm each step. | A path's opening table says what a reader can do after each level; every solution shows what it printed. |
| [Azure SDK documentation guidelines](https://azure.github.io/azure-sdk/general_documentation.html), [the .NET docs contributor guide](https://learn.microsoft.com/contribute/content/dotnet/dotnet-contribute) | Build and test snippets in CI, one operation each; don't put code inline when a snippets project can hold it; a beginner's article shows output. | The C# path holds no C#. Each exercise's hint names the section whose `#region` solves it, so every line a reader copies is one the build compiles (§4). |
| [Stripe's .NET quickstart](https://docs.stripe.com/get-started/development-environment?lang=dotnet) and [error handling](https://docs.stripe.com/error-handling?lang=dotnet); [Postman on time to first call](https://blog.postman.com/improve-your-time-to-first-api-call-by-20x/); the [Stack Overflow 2024 survey](https://survey.stackoverflow.co/2024/developer-profile) | Developers learn from documentation first; the measure is time to the first call; errors are documented with scenarios that trigger them. | Each quickstart is its path's first level, and every first level has an exercise that fails on purpose. |
| [PowerShell 101](https://learn.microsoft.com/powershell/scripting/learn/ps101/00-introduction), [its help chapter](https://learn.microsoft.com/powershell/scripting/learn/ps101/02-help-system), [one-liners and the pipeline](https://learn.microsoft.com/powershell/scripting/learn/ps101/04-pipelines) | Chapters for IT pros end with review questions. `Get-Help`, `Get-Command` and `Get-Member` come before any feature. Filter left, format right. | The PowerShell path's first exercises find cmdlets and look inside a sample; its solutions filter before they format; each level ends with *Check yourself*. |
| [The PowerShell-Docs style guide](https://learn.microsoft.com/powershell/scripting/community/contributing/powershell-style-guide), [writing cmdlet help](https://learn.microsoft.com/powershell/scripting/developer/help/writing-help-for-windows-powershell-cmdlets) | Full names, no aliases, no positional parameters, splatting, output in `Output` blocks; the simplest example first, the pipeline last. | §5's rules hold for the path's solutions, checked by `DocumentationExampleTests`. |
| [AWS Tools for PowerShell](https://docs.aws.amazon.com/powershell/latest/userguide/pstools-welcome.html), [Microsoft Graph PowerShell](https://learn.microsoft.com/powershell/microsoftgraph/get-started), [Azure PowerShell](https://learn.microsoft.com/powershell/azure/get-started-azureps) | Tools built on a .NET SDK are taught in PowerShell's idiom alone: install, connect, find commands, a first task; an operation-to-cmdlet map. | The administrators' paths send no one to C#. `snmp-and-fathom.md` maps each task to its C# member, cmdlet and command. |
| [Everything about exceptions](https://learn.microsoft.com/powershell/scripting/learn/deep-dives/everything-about-exceptions), [SecretStore in automation](https://learn.microsoft.com/powershell/utility-modules/secretmanagement/how-to/using-secrets-in-automation), [Exchange's app-only sign-in](https://learn.microsoft.com/powershell/exchange/app-only-auth-powershell-v2) | Only a terminating error is caught: `-ErrorAction Stop` with `try`. A vault runs with no interaction. Storing a credential locally is not good practice. | The PowerShell path's last level: a script with an exit code, each device's failure kept, secrets from a vault or a credentials directory, a scheduled task. |
| [Command Line Interface Guidelines](https://clig.dev/) | Lead with examples. Output for people first, and machine-readable on request; messages on stderr. Map exit codes to the failure modes that matter. Don't take secrets in flags. | Each CLI solution leads with its command; the CLI path's last level is exit codes, JSON and a credentials directory. |
| [GitHub CLI's exit codes](https://cli.github.com/manual/gh_help_exit-codes), [AWS CLI return codes](https://docs.aws.amazon.com/cli/latest/userguide/cli-usage-returncodes.html), [Azure CLI tips](https://learn.microsoft.com/cli/azure/use-azure-cli-successfully-tips) | Exit codes and the environment are topics of their own. The shell decides quoting and how an exit code is read; examples say which shell they are written for. | The CLI path says it is written for Bash and names `$?`, `$LASTEXITCODE` and `%ERRORLEVEL%`. |
| [Azure CLI: get started](https://learn.microsoft.com/cli/azure/get-started-with-azure-cli), [AWS CLI output formats](https://docs.aws.amazon.com/cli/latest/userguide/cli-usage-output-format.html), [kubectl's conventions](https://kubernetes.io/docs/reference/kubectl/conventions/) | Install, a first command, finding commands, output formats, then configuration and scripting. A script asks for a machine-readable form and relies on no implicit state. | The CLI path's order; a script in it names `--config` by its full path. |
| [kubectl for Docker users](https://kubernetes.io/docs/reference/kubectl/docker-cli-to-kubectl/), [choosing an Azure command-line tool](https://learn.microsoft.com/cli/azure/choose-the-right-azure-command-line-tool), [AWS CLI v2's changes](https://docs.aws.amazon.com/cli/latest/userguide/cliv2-migration-changes.html) | Teach from the tool the reader knows: side by side, then the differences, with the gaps admitted. | `coming-from-net-snmp.md`, with the rows Fathom has no command for. |
| [kubectl's quick reference](https://kubernetes.io/docs/reference/kubectl/quick-reference/), [tldr-pages' guidelines](https://github.com/tldr-pages/tldr/blob/main/CONTRIBUTING.md) | A reference to look things up, grouped by task, a few examples each, the simplest first. | The CLI path ends with a quick reference, grouped by task. |

### The rules

1. **One path per face, the same parts in each.** `learn/csharp.md`, `learn/powershell.md` and `learn/cli.md`; a level
   has *What you'll learn*, *Read*, *Try it* and *Check yourself*, and a stage — beginner, intermediate, advanced — that
   is a label, not a gate. An exercise's hint or solution sits in `<details>`, so a reader tries first. The levels line up
   across the paths where the tasks do, and `learn/index.md` sets them side by side. The shared steps are `snmp-and-fathom.md`, `coming-from-net-snmp.md` and `lab.md`.
2. **A path sequences; it doesn't teach twice.** It links to sections of the quickstarts, the tutorial, the PowerShell
   steps, the how-to guides, the cookbooks, the help topics and the references. What an exercise needs that no page has
   is the exercise's solution, and nothing more.
3. **The C# path holds no C#.** Its hints name the section whose region solves the exercise (§4).
4. **The administrators' paths send no one to C#.** The PowerShell and the CLI path link only to pages with no C# fence,
   apart from `reference/config-file.md`, which opens on the YAML. Where a task has no cmdlet or command — sending a
   trap — the shared pages say so, rather than an administrator's path sending its reader to C#.
5. **Solutions are run.** The PowerShell path opts in to §5, so every solution runs against the lab and its output is
   generated; a block that cannot run (`Get-Credential`, `Register-ScheduledTask`, a vault) says why. The CLI path's
   outputs are copied from a run against the lab, as the CLI pages' are, and a run that changes them is a review's
   finding.
6. **No time estimates.** How long a level takes depends on how much SNMP the reader knows; an estimate no one measured
   is wrong for most readers.

Rejected: a site for each reader (the concepts, the lab and the references would be copied, and kept twice); language
tabs on the paths (a path per face reads straight through, and an administrator is never offered C#); notebooks
(a notebook needs a kernel the build doesn't run, and its output would not be checked); a cheat sheet as a page of its
own (the CLI path's quick reference is it, beside the path that teaches each line).
