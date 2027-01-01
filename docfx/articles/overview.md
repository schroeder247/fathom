# Overview

Fathom is an SNMP SDK for .NET whose shape is the network's shape. Read one device, or the whole environment,
with the same verb; watch it as a stream; describe it as a config; and serve devices of your own with the
same engine. This page is the map. The [tutorial](tutorial/index.md) builds it in ten steps.

The docs go from the front door down. A program starts from a config and a `FathomHost`, and reads devices
by name through it; that is where the quickstarts and the tutorial begin. Channels, OIDs, codecs and decorators are
the layer underneath, used directly only to extend Fathom, so they come last: the tutorial's final step,
[Components](concepts/components.md), and the *Advanced and extending* how-to guides.

## Choose Fathom when

- you write .NET 10 or later and want devices, tables and polls as ordinary C#: `await foreach`, LINQ, dependency
  injection, options and `ILogger`, with no second model to learn;
- you manage more than one device and want to say a setting once and have a whole site inherit it;
- you need both sides: reading devices, and serving agents or receiving traps, in one process;
- you want the same config to drive a C# service, a PowerShell session and a command line.

Look elsewhere, for now, when you need .NET Framework or .NET 8, a package from nuget.org, a stable API (this is an
alpha, and releases still break), or a finished monitoring product with dashboards and alert delivery: Fathom is the
SDK such a product is built on, and it exports to [Zabbix and Prometheus](tutorial/08-export-a-template.md) rather than
replacing them.

## Which path

| You are | Start with |
| --- | --- |
| new to SNMP | [SNMP in five minutes](get-started/snmp-primer.md) |
| building an application that monitors devices | [Quickstart: C#](get-started/quickstart.md), then [Tutorial: build a monitored environment](tutorial/index.md): the config and the host first |
| building on the parts: one engine, a channel, a typed client, no tree | [Tutorial: build with the parts](parts/index.md), and [the layers](concepts/layers.md) for which package to reference |
| a network administrator at a prompt | [Quickstart: PowerShell](get-started/quickstart-powershell.md) or [the CLI](get-started/quickstart-cli.md); [Coming from Net-SNMP](how-to/coming-from-net-snmp.md) is the translation |

A word you do not know is in the [glossary](reference/glossary.md).

## The model, in one picture

```text
FathomEnvironment ("lab")                     Interval: 10s   Stagger: 4s          <- words a plan passes through
├── FathomScope "dc-a"                        Interval: 5s
│   ├── FathomTargetNode "core-1" ── ISnmpChannel ── 127.0.0.1:161
│   │   ├── SnmpVariableScope "system"
│   │   └── SnmpVariableScope "ifTable"     Interval: 2s                        <- the deepest word wins
│   └── FathomTargetNode "core-2" …
└── FathomScope "dc-b" …
```

- **Every node reads.** `GetAsync` and `WalkAsync` at any depth return one merged stream of
  `SnmpVariableSample`, each stamped with `Environment`, `Scope` and `Target`. `GetVariablesAsync`, `GetSubtreeAsync`
  and `GetTableAsync` are the same read shaped as a `SnmpVariableSet` or an `SnmpTable`.
- **Every node watches.** `site.Watch(IfMib.IfTable)` is the typed stream of what the
  config polls beneath the site; `Watch(FathomPollPlan)` is the poll itself, a `FathomMonitor`: the plan travels down and every
  level refines it; each branch polls on its own `PeriodicTimer`; the samples travel up. There is no
  central coordinator. `Current` is the latest sample of every object; `Status` is what the polls know about
  themselves; the stream is `IAsyncEnumerable<SnmpVariableSample>`, so a query over it is LINQ.
- **The config is the tree.** `FathomConfig` is the one options graph. The fluent verbs write
  it (`WithName`, `WithInterval`, `Scope`, `Target`, `Variable`, `Watch`, `Discover`, …); a YAML or JSON file binds it;
  `FathomHost.From(...)` composes it, or `AddFathom()` inside any host. A changed config re-composes only
  what changed, and readers already attached keep reading.
- **The wire is a target's words.** `Timeout`, `Retries` (RFC 3413's retransmit, same bytes, same id),
  `Deadline`, `Breaker`, `InFlight` and `Rate` cascade to the target and become its Polly pipeline at the
  exchange — one dual-mode socket set shared by every channel.

## The faces

```mermaid
flowchart LR
    W["Fathom.Snmp.Wire (values · codecs)"] --> C["Fathom.Snmp.Core (SnmpEngine · channels · MIBs)"]
    C --> H["Fathom.Snmp.Hosting (AddSnmp · FathomConfig)"]
    H --> E["Fathom.Snmp.Environment (AddFathom · FathomHost · plane)"]
    E --> CS["C# SDK"]
    E --> PS["PowerShell module"]
    E --> CLI["fathom CLI"]
```

| Choose the lowest package you need | When | Learn |
| --- | --- | --- |
| `Fathom.Snmp.Wire` | OIDs, values, PDUs, codecs, USM, `SnmpTarget` — no sockets | [Values and targets](parts/01-values-and-targets.md) |
| `Fathom.Snmp.Core` | `SnmpEngine`, channels, MIBs, agents, notifications — no DI container | [An engine and a channel](parts/02-engine-and-channel.md) |
| `Fathom.Snmp.Hosting` | `AddSnmp()`, `FathomConfig`, keyed channels and module clients | [AddSnmp and keyed clients](parts/05-add-snmp.md) |
| `Fathom.Snmp.Environment` | `AddFathom()`, `FathomHost`, environment tree, plane, watches, sinks | [Build a monitored environment](tutorial/index.md) |

| Face | How it reads the tree |
| --- | --- |
| C# | `FathomHost`, or `AddFathom()` in a host: `fathom.Environments`, `fathom.Plane`, `fathom.Status` |
| PowerShell | `Set-FathomConfig` holds one config per runspace; `Get-SnmpValue`, `Invoke-SnmpWalk`, `Get-SnmpTable`, `Test-SnmpTarget`, `Export-SnmpTemplate` |
| the CLI | `get`, `walk`, `table`, `set`, `probe`, `watch`, `compare`, `describe`, `resolve`, `template`, and with a config `identify` — named for the task, mirroring the cmdlets |
| a service | the generic host with `AddSystemd()` and `AddWindowsService()`; see [Run as a service](how-to/run-as-a-service.md) |

## What is built

- **Discovery.** A scope may `Discover` a service instead of listing targets: the `Services:` section of
  config, a host name, or a network in CIDR notation, followed as the source changes; or a device's LLDP neighbours or ARP table.
- **Resilience.** Retransmit, circuit breaker, deadline and per-target limits, shared by every channel to a
  device; the breaker's state readable per target.
- **Telemetry.** `fathom.Status` merges every poll; a meter and an `ActivitySource`
  per package, all heard as `Fathom.Snmp.*`; the `fathom` health check; the config's `Logging` words as the host's filter rules,
  and `Logging.Buffer` as its log buffer, flushed when a poll fails.
- **The other side.** `SnmpVariableSet.Serve(...)` is an agent; a plane's `Serve()` is one twin per target;
  `UdpSnmpNotificationReceiver` takes traps and acknowledges informs; a community can be the source
  network's.
- **Templates.** A plan or a set exported for Zabbix or Prometheus; the lab suite imports the Zabbix one
  and compares the two engines' readings.
- **History.** `FathomSampleStore` keeps any sample stream in an EF Core database and reads it back as the
  stream it was.

## The project around the code

The [wiki](https://github.com/schroeder247/fathom/wiki) holds what is about the project rather than how to use it: the [FAQ](https://github.com/schroeder247/fathom/wiki/FAQ), the
[releases](https://github.com/schroeder247/fathom/wiki/Releases), the
[architecture](https://github.com/schroeder247/fathom/wiki/Architecture), the [roadmap](https://github.com/schroeder247/fathom/wiki/Roadmap) and how to [contribute](https://github.com/schroeder247/fathom/wiki/Contributing). What is built,
each feature with the page that teaches it, is the [feature catalog](reference/feature-catalog.md).

## Next

[Install](get-started/install.md), then the [C# quickstart](get-started/quickstart.md).
