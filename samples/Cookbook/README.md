<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Cookbook

Every recipe below is a `#region` in [`Program.cs`](Program.cs) — the usage, nothing else — and the output under it is
from a run of `dotnet run --project samples/Cookbook` against three agents the program serves in-process over
loopback UDP. The words are the SDK's: an **environment** (`FathomEnvironment`, the top of the tree) holds **scopes** holding
**targets** (`FathomTargetNode`) holding **variable branches** (`SnmpVariableScope`); every node answers the same
two interfaces, `ISnmpQueryable` (`GetAsync`, `WalkAsync`) and `IFathomPollable` (`Observe`). A read is one verb at
any depth; a plan travels down and is refined by every level it passes; samples travel up, merged, stamped with
the scope and target they came from. There is no scheduler: each leaf polls on its own `PeriodicTimer`.

The recipes are the ones the documentation's [cookbook](../../docfx/articles/cookbook.md) shows, fence for fence: the C#
is each region as it is in `Program.cs` and the YAML is the same configuration as a file says it — both checked by the
test suite (`SnippetTests`, `ConfigurationPairTests`). Regenerate the outputs by running the program; the values are
deterministic except timestamps and ports.

## Setup

```csharp
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
```

`Print` writes a line to the console. Every recipe after the first assumes `services`, `environment` and
`core` from recipes 1 and 3.

## Recipes

**Compose**

- [1. Compose the environment in code](#1-compose-the-environment-in-code)
- [2. Or from a configuration: the same tree, bound from YAML](#2-or-from-a-configuration-the-same-tree-bound-from-yaml)

**Read**

- [3. Read one value by name](#3-read-one-value-by-name)
- [4. Read across everything beneath a node](#4-read-across-everything-beneath-a-node)
- [5. Narrow the set with Where and indexers](#5-narrow-the-set-with-where-and-indexers)
- [6. Walk a subtree, then async LINQ over it](#6-walk-a-subtree-then-async-linq-over-it)
- [7. Snapshot a branch into a value set; diff two of them](#7-snapshot-a-branch-into-a-value-set-diff-two-of-them)
- [8. A table is rows; a row type binds itself](#8-a-table-is-rows-a-row-type-binds-itself)
- [9. Snapshot every target at once, indexed by name](#9-snapshot-every-target-at-once-indexed-by-name)

**Observe**

- [10. Observe: the plan refines through scope, target and branch](#10-observe-the-plan-refines-through-scope-target-and-branch)
- [11. Current is the latest sample of every object](#11-current-is-the-latest-sample-of-every-object)
- [12. Async LINQ over the live stream](#12-async-linq-over-the-live-stream)
- [13. Two consumers of one node are two polls](#13-two-consumers-of-one-node-are-two-polls)
- [14. All the way down: a target's branches by what they cover](#14-all-the-way-down-a-targets-branches-by-what-they-cover)

**Compose behaviour**

- [15. A decorated environment is still an environment](#15-a-decorated-environment-is-still-an-environment)
- [16. Decorators refuse what a channel must not do](#16-decorators-refuse-what-a-channel-must-not-do)
- [17. Logging by composition](#17-logging-by-composition)

**Notify and serve**

- [18. Send a trap and receive it](#18-send-a-trap-and-receive-it)
- [19. Serve a snapshot as an agent of its own](#19-serve-a-snapshot-as-an-agent-of-its-own)

**Above the environment**

- [20. A plane over any observation: windows, and a detector as a Select](#20-a-plane-over-any-observation-windows-and-a-detector-as-a-select)
- [21. The integration point: the data plane over the configuration's watch](#21-the-integration-point-the-data-plane-over-the-configurations-watch)
- [22. The proxy: the plane served](#22-the-proxy-the-plane-served)
- [23. The simulator: history pushed into a twin](#23-the-simulator-history-pushed-into-a-twin)
- [24. Logging policy is a word at a level](#24-logging-policy-is-a-word-at-a-level)

### 1. Compose the environment in code

<!-- snippet: compose-in-code -->
```csharp
ServiceProvider services = new ServiceCollection()
    .AddLogging(logging => logging.AddSimpleConsole(console => console.SingleLine = true).SetMinimumLevel(LogLevel.Warning))
    .AddFathom(snmp => snmp.Environments.Add("lab", lab => lab
        .Scope("dc-a", dc => dc
            .WithInterval(TimeSpan.FromSeconds(1))                                  // dc-a polls every second
            .Variable("system")
            .Variable("ifTable", v => v.WithInterval(TimeSpan.FromMilliseconds(500)))
            .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
            .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public")))
        .Scope("dc-b", dc => dc
            .Target("edge-1", "127.0.0.1:17163", t => t.WithCommunity("public")))))
    .AddSnmpNotificationSender()
    .BuildServiceProvider();
```

The same configuration, as `fathom.yaml` says it:

<!-- configuration: compose-in-code -->
```yaml
Fathom:
  Environments:
    lab:
      Scopes:
        dc-a:
          Interval: 00:00:01                 # dc-a polls every second
          Variables:
            - Objects: [system]
            - Objects: [ifTable]
              Interval: 00:00:00.5
          Targets:
            - { Name: core-1, Address: 127.0.0.1:17161, Community: public }
            - { Name: core-2, Address: 127.0.0.1:17162, Community: public }
        dc-b:
          Targets:
            - { Name: edge-1, Address: 127.0.0.1:17163, Community: public }
# Logging and the notification sender are services: registered in code, beside AddFathom(section).
```


The tree is the container's, by its environment's name:

<!-- snippet: compose-in-code-environment -->
```csharp
FathomEnvironment environment = services.GetRequiredService<FathomEnvironments>()["lab"];
```

Output:

```text
   dc-a: core-1, core-2
   dc-b: edge-1
```

### 2. Or from a configuration: the same tree, bound from YAML

<!-- snippet: compose-from-yaml -->
```csharp
IConfiguration yaml = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddYamlFile("fathom.yaml")
    .Build();

await using ServiceProvider fromFile = new ServiceCollection()
    .AddFathom(yaml)
    .BuildServiceProvider();

FathomEnvironment documented = fromFile.GetRequiredService<FathomEnvironments>()["lab"];
```

Output:

```text
   dc-a: interval 5 s, targets core-1, core-2
   dc-b: interval inherited, targets edge-1
```

### 3. Read one value by name

<!-- snippet: read-one-value -->
```csharp
IFathomTargetNode core = environment.Scopes["dc-a"]["core-1"];
SnmpVariableSet read = await core.ReadAsync(["sysName", "sysUpTime"]);
string name = read.Get<string>("sysName");
```

Output:

```text
   sysName.0 = core-1; sysUpTime.0 = 00:20:34.56
```

### 4. Read across everything beneath a node

One verb, stamped with where each answer came from.

<!-- snippet: read-across-the-environment -->
```csharp
await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName"]))
    Print($"{sample.Scope}/{sample.Target}: {sample.Value}");
```

Output:

```text
   dc-a/core-2: core-2
   dc-a/core-1: core-1
   dc-b/edge-1: edge-1
```

### 5. Narrow the set with Where and indexers

Every verb stays on the result.

<!-- snippet: narrow-with-where -->
```csharp
IFathomScope cores = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));
await foreach (SnmpVariableSample sample in cores.GetAsync(["sysDescr"]))
    Print($"{sample.Target}: {sample.Value}");

IFathomTargetNode edge = environment.Scopes["dc-b"]["edge-1"];
```

Output:

```text
   core-1: cookbook switch core-1
   core-2: cookbook switch core-2
   edge-1 by indexer: 127.0.0.1:17163
```

### 6. Walk a subtree, then async LINQ over it

<!-- snippet: walk-with-linq -->
```csharp
await foreach (var group in environment.Scopes["dc-a"].WalkAsync("ifTable").GroupBy(sample => sample.Target))
    Print($"{group.Key}: {group.Count()} cells in ifTable");

int up = await core.WalkAsync("ifOperStatus").CountAsync(sample => sample.Value.As<int>() == 1);
```

Output:

```text
   core-2: 12 cells in ifTable
   core-1: 8 cells in ifTable
   core-1 interfaces up: 1
```

### 7. Snapshot a branch into a value set; diff two of them

<!-- snippet: snapshot-and-diff -->
```csharp
SnmpVariableSet before = await core.SnapshotAsync("system");
SnmpVariableSet other = await environment.Scopes["dc-a"]["core-2"].SnapshotAsync("system");
SnmpVariableDiff diff = before.Diff(other);
```

Output:

```text
   sysDescr.0: cookbook switch core-1 → cookbook switch core-2
   sysName.0: core-1 → core-2
```

### 8. A table is rows; a row type binds itself

<!-- snippet: table-and-typed-rows -->
```csharp
SnmpTable table = await core.TableAsync("ifTable");
Print($"{table.Name}: {table.Count} rows; first ifDescr = {table[0]["ifDescr"].As<string>()}");

IReadOnlyList<Interface> interfaces = await core.TableAsync<Interface>();
```

with

<!-- snippet: interface-record -->
```csharp
internal sealed record Interface(int Index, string Description, uint InOctets, bool Up) : IMibRowBound<Interface>
{
    public static string Table => "ifTable";

    public static Interface Bind(SnmpRow row) => new(
        row.Get<int>("ifIndex"),
        row.Get<string>("ifDescr"),
        row.Get<uint>("ifInOctets"),
        row.Get<int>("ifOperStatus") is 1);
}
```

Output:

```text
   ifTable: 2 rows; first ifDescr = eth0
   eth0: 18161 octets in, up
   eth1: 19161 octets in, down
```

### 9. Snapshot every target at once, indexed by name

<!-- snippet: snapshot-all -->
```csharp
SnmpVariableSetCollection systems = await environment.SnapshotAsync("system");
```

Output:

```text
   3 sets; core-2 sysName.0 = core-2
```

### 10. Observe: the plan refines through scope, target and branch

Each leaf polls on its own heartbeat.

<!-- snippet: observe -->
```csharp
var plan = new FathomPollPlan(["sysName", "sysUpTime", "ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromSeconds(2));
await using FathomMonitor monitor = environment.Observe(plan);

Print($"{monitor.Leaves} leaves polling");
await foreach (SnmpVariableSample sample in monitor.Take(8))
    Print($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value} at {sample.At:ss.fff}");
```

Output:

```text
   5 leaves polling
   dc-a/core-1 ifInOctets.1 = 18161 at 57.749
   dc-a/core-2 ifInOctets.1 = 18162 at 57.749
   dc-a/core-2 ifOperStatus.1 = 1 at 57.749
   dc-a/core-1 ifOperStatus.1 = 1 at 57.749
   dc-a/core-2 sysName.0 = core-2 at 58.253
   dc-a/core-1 sysName.0 = core-1 at 58.253
   dc-a/core-2 sysUpTimeInstance = 00:20:34.56 at 58.253
   dc-a/core-1 sysUpTimeInstance = 00:20:34.56 at 58.253
```

### 11. Current is the latest sample of every object

With or without a reader.

<!-- snippet: current -->
```csharp
foreach (SnmpVariableSample sample in monitor.Current.OrderBy(sample => sample.Target).ThenBy(sample => sample.Object.Oid))
    Print($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value}");
```

Output:

```text
   dc-a/core-1 sysUpTimeInstance = 00:20:34.56
   dc-a/core-1 sysName.0 = core-1
   dc-a/core-1 ifOperStatus.1 = 1
   dc-a/core-1 ifInOctets.1 = 18161
   dc-a/core-2 sysUpTimeInstance = 00:20:34.56
   dc-a/core-2 sysName.0 = core-2
   dc-a/core-2 ifOperStatus.1 = 1
   dc-a/core-2 ifInOctets.1 = 18162
```

### 12. Async LINQ over the live stream

<!-- snippet: live-linq -->
```csharp
await foreach (SnmpVariableSample sample in monitor
    .Where(sample => sample.Scope == "dc-a" && sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal))
    .Take(3))
    Print($"{sample.Target}: {sample.Object.Name} = {sample.Value}");
```

Output:

```text
   core-1: ifInOctets.1 = 18161
   core-2: ifInOctets.1 = 18162
   core-1: ifInOctets.1 = 18161
```

### 13. Two consumers of one node are two polls

Each gets the whole stream.

<!-- snippet: two-consumers -->
```csharp
await using FathomMonitor first = core.Observe(new FathomPollPlan(["sysUpTime"], TimeSpan.FromSeconds(1)));
await using FathomMonitor second = core.Observe(new FathomPollPlan(["sysUpTime"], TimeSpan.FromSeconds(1)));

int seenByFirst = await first.Take(2).CountAsync();
int seenBySecond = await second.Take(2).CountAsync();
```

Output:

```text
   first saw 2, second saw 2
```

### 14. All the way down: a target's branches by what they cover

Observing one branch polls it alone.

<!-- snippet: variables -->
```csharp
ISnmpVariableScope counters = core.Variables["ifInOctets.1"];                     // the ifTable branch: it covers that object
Print($"{counters.Branch.Name} covers ifInOctets.1; core-1 pulls {string.Join(", ", core.Variables.Select(b => b.Branch.Name))}");

await using FathomMonitor onlyCounters = counters.Observe(new FathomPollPlan(["ifInOctets.1", "sysName"], TimeSpan.FromSeconds(1)));
Print($"{onlyCounters.Leaves} leaf; the plan's sysName is outside the branch and is not asked for");
await foreach (SnmpVariableSample sample in onlyCounters.Take(2))
    Print($"{sample.Object.Name} = {sample.Value}");
```

Output:

```text
   ifTable covers ifInOctets.1; core-1 pulls system, ifTable
   1 leaf; the plan's sysName is outside the branch and is not asked for
   ifInOctets.1 = 18161
   ifInOctets.1 = 18161
```

### 15. A decorated environment is still an environment

`WithNames` keeps `Scopes`, indexers and `Where`. Names on the way out need no decoration: the channel
deserializes every sample with its MIB on reception.

<!-- snippet: with-names -->
```csharp
IFathomEnvironment named = environment.WithNames(SnmpMib.Default);
await foreach (SnmpVariableSample sample in named.Scopes["dc-b"]["edge-1"].GetAsync(["sysName", "ifNumber"]))
    Print($"{sample.Target}: {sample}");
```

Output:

```text
   edge-1: sysName.0 = edge-1
   edge-1: ifNumber.0 = 1
```

### 16. Decorators refuse what a channel must not do

<!-- snippet: decorators -->
```csharp
ISnmpChannelFactory channels = services.GetRequiredService<ISnmpChannelFactory>();
ISnmpChannel readOnly = channels.Create(core.Target).AsReadOnly();
try
{
    await foreach (SnmpVariableSample _ in readOnly.SetAsync([new Varbind(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString("renamed"))])) { }
}
catch (SnmpRefusedException refused)
{
    Print($"write refused: {refused.Message}");
}

ISnmpChannel confined = channels.Create(core.Target).WithinSubtree("system");
try
{
    await foreach (SnmpVariableSample _ in confined.WalkAsync("ifTable")) { }
}
catch (SnmpRefusedException refused)
{
    Print($"walk refused: {refused.Message}");
}
```

Output:

```text
   write refused: 'core-1' is a read-only channel; SET is refused
   walk refused: 'core-1' is confined to system; 'ifTable' is outside it
```

### 17. Logging by composition

`Logged` wraps any tier and follows navigation.

<!-- snippet: logged -->
```csharp
using ILoggerFactory loggers = LoggerFactory.Create(logging => logging
    .AddSimpleConsole(console => { console.SingleLine = true; console.TimestampFormat = null; })
    .SetMinimumLevel(LogLevel.Debug));
IFathomEnvironment logged = environment.Logged(loggers.CreateLogger("cookbook"));
await foreach (SnmpVariableSample _ in logged.Scopes["dc-a"]["core-1"].GetAsync(["sysName"])) { }
```

Output:

```text
dbug: cookbook[1000] core-1: get sysName
dbug: cookbook[1001] core-1: get yielded 1 sample(s) in 0.4ms
```

### 18. Send a trap and receive it

<!-- snippet: traps -->
```csharp
await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
ISnmpNotificationSender sender = services.GetRequiredService<ISnmpNotificationSenderFactory>()
    .Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint });

Oid linkDown = SnmpMib.Default["linkDown"].Oid;
await SnmpNotifications.Trap(linkDown, sender)
    .Add(IfMib.IfIndex.Instance(7).ToOid(), SnmpValue.Integer(7))
    .SendAsync();

await foreach (SnmpNotification trap in receiver)
{
    Print($"{SnmpMib.Default.Describe(trap.TrapOid)} from {trap.Source}: {string.Join(", ", trap.Varbinds.Select(v => $"{SnmpMib.Default.Describe(v.Oid)} = {v.Value}"))}");
    break;
}
```

Output:

```text
   linkDown from 127.0.0.1:58491: ifIndex.7 = 7
```

### 19. Serve a snapshot as an agent of its own

A proxy in two lines.

<!-- snippet: serve-a-snapshot -->
```csharp
SnmpVariableSet snapshot = await core.SnapshotAsync("system");
await using ISnmpListener proxy = snapshot.Serve(new IPEndPoint(IPAddress.Loopback, 17170), community: "public");

ISnmpChannel viaProxy = channels.Create(new SnmpTarget { Name = "proxy", EndPoint = proxy.EndPoint });
SnmpVariableSet proxied = await viaProxy.ReadAsync(["sysName"]);
```

Output:

```text
   through the proxy: sysName.0 = core-1
```

### 20. A plane over any observation: windows, and a detector as a Select

<!-- snippet: data-plane -->
```csharp
await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)));

await foreach (SnmpVariableSampleBatch window in plane.Windows(TimeSpan.FromSeconds(1)).Take(2))
    Print($"{window}: {string.Join("; ", window.Targets.Select(t => $"{t} " + string.Join(", ", window.For(t).Entries)))}");

// An anomaly detector is a function of a sample; ML.NET's PredictionEngine.Predict slots in here unchanged.
Func<SnmpVariableSample, double> score = sample => sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal) ? sample.Value.As<uint>() / 20000.0 : 0;
await foreach (var alert in plane
    .Select(sample => (sample, score: score(sample)))
    .Where(scored => scored.score > 0.9)
    .Take(2))
    Print($"anomaly {alert.score:0.00}: {alert.sample.Environment}/{alert.sample.Scope}/{alert.sample.Target} {alert.sample}");
```

Output:

```text
   [03:24:13.000, 03:24:14.000) 12 sample(s) from 3 target(s): core-2 ifOperStatus.1 = 1, ifInOctets.1 = 18162; core-1 ifOperStatus.1 = 1, ifInOctets.1 = 18161; edge-1 ifOperStatus.1 = 2, ifInOctets.1 = 18163
   [03:24:14.000, 03:24:15.000) 12 sample(s) from 3 target(s): core-2 ifOperStatus.1 = 1, ifInOctets.1 = 18162; core-1 ifOperStatus.1 = 1, ifInOctets.1 = 18161; edge-1 ifOperStatus.1 = 2, ifInOctets.1 = 18163
   anomaly 0.91: lab/dc-a/core-1 ifInOctets.1 = 18161
   anomaly 0.91: lab/dc-a/core-2 ifInOctets.1 = 18162
```

### 21. The integration point: the data plane over the configuration's watch

Every consumer plugs into the same poll.

<!-- snippet: integration-point-configuration -->
```csharp
ServiceProvider hosted = new ServiceCollection()
    .AddFathom(snmp =>
    {
        snmp.Environments.Add("lab", lab => lab
            .Variable("sysUpTime", v => v.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromMilliseconds(500)))   // what every target pulls
            .Scope("dc-a", dc => dc
                .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
                .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public"))));
    })
    .BuildServiceProvider();
```

The same configuration, as `fathom.yaml` says it:

<!-- configuration: integration-point-configuration -->
```yaml
Fathom:
  Environments:
    lab:
      Variables:
        - Objects: [ sysUpTime, ifInOctets.1 ]    # what every target pulls
          Interval: 00:00:00.5
      Scopes:
        dc-a:
          Targets:
            - { Name: core-1, Address: 127.0.0.1:17161, Community: public }
            - { Name: core-2, Address: 127.0.0.1:17162, Community: public }
```


The plane is one instance; every consumer is a query over it:

<!-- snippet: integration-point -->
```csharp
FathomDataPlane shared = hosted.GetRequiredService<FathomDataPlane>();                // the same instance for every consumer

Task console = Task.Run(async () =>                                              // a cmdlet: filter and print
{
    await foreach (SnmpVariableSample sample in shared.Where(s => s.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal)).Take(2))
        Print($"console  {sample.Target} {sample}");
});
Task sink = Task.Run(async () =>                                                 // a metrics sink: windows
{
    await foreach (SnmpVariableSampleBatch window in shared.Windows(TimeSpan.FromSeconds(1)).Take(1))
        Print($"sink     {window}");
});
await Task.WhenAll(console, sink);
Print($"{shared.Leaves} polls served both consumers; readers now: {shared.Readers}");

// A presentation layer -- a cmdlet's -Where, an HTTP query string, an alert rule -- hands the hub text.
await foreach (SnmpVariableSample sample in shared.Where("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 18161").Take(1))
    Print($"filtered {sample.Target} {sample}");
```

Output:

```text
   console  core-1 ifInOctets.1 = 18161
   console  core-2 ifInOctets.1 = 18162
   sink     [16:04:08.000, 16:04:09.000) 8 sample(s) from 2 target(s)
   2 polls served both consumers; readers now: 0
   filtered core-2 ifInOctets.1 = 18162
```

### 22. The proxy: the plane served

One twin per target on its own socket; managers read twins, devices see one poll.

<!-- snippet: proxy -->
```csharp
await using SnmpServedTwins proxies = shared.Serve();                              // fed by the plane for as long as it runs
await Task.WhenAll(proxies.WhenServedAsync("core-1"), proxies.WhenServedAsync("core-2"));   // each bound when its target first reports

ISnmpChannel viaTwin = channels.Create(new SnmpTarget { Name = "core-1 (proxy)", EndPoint = proxies.EndPoints["core-1"] });
SnmpVariableSet throughTwin = await viaTwin.ReadAsync(["ifInOctets.1", "sysUpTime"]);
```

Output:

```text
   2 twins served; core-1's proxy at 127.0.0.1:56659 answers ifInOctets.1 = 18161
```

### 23. The simulator: history pushed into a twin

The twin stands as a target's channel inside an environment.

<!-- snippet: simulator -->
```csharp
SnmpVariableSample[] yesterday =
[
    new(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString("core-9"), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
    new(IfMib.IfInOctets.Instance(1).ToOid(), SnmpValue.Counter32(31337), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
];
await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-9", EndPoint = SnmpAddress.Parse("10.0.0.9") });
await twin.WriteAsync(yesterday.ToAsyncEnumerable());                              // a store's ReadAsync feeds it the same way

await using var core9 = new FathomTargetNode(twin.Target, twin);                     // the twin is core-9's channel
await using var replayed = new FathomEnvironment([FathomScope.Of("archive", [core9])], name: "yesterday");
await foreach (SnmpVariableSample sample in replayed.GetAsync(["sysName", "ifInOctets.1"]))
    Print($"{sample.Environment}/{sample.Scope}/{sample.Target} {sample} (from {sample.At:yyyy-MM-dd})");
```

Output:

```text
   yesterday/archive/core-9 sysName.0 = core-9 (from 2026-09-07)
   yesterday/archive/core-9 ifInOctets.1 = 31337 (from 2026-09-07)
```

### 24. Logging policy is a word at a level

The level for a subtree, the wire at Trace for one target; a rule on the data is the plane's.

<!-- snippet: logging-policy -->
```csharp
ServiceProvider policed = new ServiceCollection()
    .AddLogging(logging => logging.AddSimpleConsole(console => { console.SingleLine = true; console.TimestampFormat = null; }).SetMinimumLevel(LogLevel.Warning))
    .AddFathom(snmp =>
    {
        snmp.Environments.Add("lab", lab => lab
            .Variable("ifOperStatus.1", v => v.WithInterval(TimeSpan.FromMilliseconds(500)))
            .Scope("dc-a", dc => dc
            .WithLogging(l => l.WithLevel(LogLevel.Information))                                       // dc-a's reads, polls and wire at Information
            .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
            .Target("edge-9", "127.0.0.1:17163", t => t
                .WithCommunity("public")
                .WithLogging(l => l.WithKind(FathomLogKind.Wire, LogLevel.Trace)))));                   // this one target: every PDU and varbind
        snmp.Watches.Add("ports", w => w
            .Rule("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2", LogLevel.Warning, "port 1 is down"));
    })
    .BuildServiceProvider();
```

The same configuration, as `fathom.yaml` says it:

<!-- configuration: logging-policy -->
```yaml
Fathom:
  Environments:
    lab:
      Variables:
        - { Objects: [ ifOperStatus.1 ], Interval: 00:00:00.5 }
      Scopes:
        dc-a:
          Logging: { Level: Information }    # dc-a's reads, polls and wire at Information
          Targets:
            - { Name: core-1, Address: 127.0.0.1:17161, Community: public }
            - Name: edge-9
              Address: 127.0.0.1:17163
              Community: public
              Logging:
                Kinds: { Wire: Trace }       # this one target: every PDU and varbind
  Watches:
    ports:
      Rules:
        - { When: 'Object.Name == "ifOperStatus.1" && Value.ToInt64() == 2', Level: Warning, Message: port 1 is down }
# The console provider is a service: registered in code.
```


The hosted plane applies the configuration's rule as it reads:

<!-- snippet: logging-policy-plane -->
```csharp
await policed.GetRequiredService<FathomDataPlane>().Take(2).ToListAsync();                          // the hosted plane applies the configuration's rule
```

Output:

```text
dbug: Fathom.Wire.lab.dc-a.edge-9[1306] opened a channel to 'edge-9'
info: Fathom.Polls.lab.dc-a.core-1[1007] core-1: polling 1 object(s) every 0.5s, offset 0s
info: Fathom.Polls.lab.dc-a.edge-9[1007] edge-9: polling 1 object(s) every 0.5s, offset 0s
dbug: Fathom.Wire.lab.dc-a.edge-9[1100] GetRequest to 127.0.0.1:17163: 1 varbind(s), request-id 1868261965
dbug: Fathom.Wire.lab.dc-a.edge-9[1101] GetRequest from 127.0.0.1:17163 completed: 1 varbind(s), request-id 1868261965
trce: Fathom.Wire.lab.dc-a.edge-9[1108] 127.0.0.1:17163: 1.3.6.1.2.1.2.2.1.8.1 = 2
warn: Fathom.Rules[1010] port 1 is down: lab/dc-a/edge-9 ifOperStatus.1 = 2 at 2026-09-08T03:24:20.9679453+00:00
```

### 25. Fluent, top to bottom

The whole configuration in one expression — the tree with its reach and cadence words, the policies that enforce
over it, a named channel profile, a receiver and a watch with a rule — then the context over it, and every word read
back from where it landed.

<!-- snippet: fluent-top-to-bottom -->
```csharp
var configuration = new FathomConfiguration()
    .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase");
configuration.Environments.Add("lab", lab => lab                                            // the tree: reach, cadence, and what is pulled
    .WithInterval(TimeSpan.FromSeconds(2)).WithStagger(TimeSpan.FromSeconds(1))          // the cadence, and how the first ticks spread
    .WithTimeout(TimeSpan.FromSeconds(1)).WithRetries(1)                                 // the wire: one attempt's timeout, one retransmit
    .WithDeadline(TimeSpan.FromSeconds(4)).WithInFlight(4).WithRate(50)                  // a whole exchange's bound, and the device's pace
    .WithBreaker(b => { b.FailureRatio = 0.5; b.MinimumThroughput = 4; b.BreakDuration = TimeSpan.FromSeconds(10); })
    .WithLogging(l => l.WithLevel(LogLevel.Warning))                                     // every kind under the environment, unless a level nearer says otherwise
    .Assign("loopback-community", "edge-pace", "odd-port")                               // the policies in force here, and only here
    .Variable("sysUpTime", v => v.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromSeconds(1)))   // what every target in lab pulls
    .Scope("dc-a", dc => dc
        .WithInterval(TimeSpan.FromSeconds(1))                                           // nearer wins: dc-a polls every second
        .Variable("system")                                                              // what every target beneath adds to the pull...
        .Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(3)))               // ...one branch at its own cadence
        .Target("core-1", "127.0.0.1:17161")
        .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public").WithChannel(c => c.WithInFlight(1).WithRate(5))))
    .Scope("dc-b", dc => dc
        .WithRetries(0).WithTimeout(TimeSpan.FromMilliseconds(500))                      // a scope's own wire words
        .Target("edge-1", "127.0.0.1:17163", t => t.WithInterval(TimeSpan.FromSeconds(3)).WithTags("role=edge"))));
// The third layer: enforcement. A policy is a condition and an effect, in force wherever it is assigned
// (lab, above) and nowhere else, applied over whatever a row said, so one line corrects an estate.
configuration.Policies
    .Add("loopback-community", p => p.Where("In(\"127.0.0.0/8\")").Modify(s => s.WithCommunity("public")))                                        // by where the device is
    .Add("edge-pace", p => p.Where(t => t.Tag("role") == "edge").Modify(s => s.WithInFlight(2)))                                        // by what it is
    .Add("odd-port", p => p.Where("ResolvedEndPoint.Port == 17162").Modify(s => s.WithTimeout(TimeSpan.FromMilliseconds(750))));
configuration.Channels.Add("vault", c => c.WithAddress("127.0.0.1:17161").WithCommunity("public").WithChannel(ch => ch.WithDeadline(TimeSpan.FromSeconds(2))));   // minted on demand, never polled
configuration.Receivers.Add("traps", r => r.WithBind("127.0.0.1:0").WithBuffer(256));
configuration.Watches.Add("counters", w => w                                          // a subscription to what lab pulls: never polls
    .Rule("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 18161", LogLevel.Warning, "busy port"));

// A lambda condition lives in code, so this context is composed through the container rather than through a
// dictionary -- a file would carry the same policy as text.
await using FathomContext fluent = FathomContext.From(new Dictionary<string, object?>(), services => services.AddFathom(snmp => Copy(configuration, snmp)));
await fluent.StartAsync();                                                               // the tree, the plane, the receiver

foreach (SnmpTarget target in fluent.Environments.Targets.Select(node => node.Target))                               // the words, where they landed
    Print($"{target.Name,-7} timeout={target.Timeout.TotalSeconds}s retries={target.Retries} deadline={target.Deadline?.TotalSeconds}s inFlight={target.InFlight} rate={target.Rate} breaker={target.Breaker?.FailureRatio} community={target.Community}");
Print($"vault   -> {fluent.Channels.Create("vault").Target.Deadline?.TotalSeconds}s deadline, community {fluent.Channels.Create("vault").Target.Community}");

IFathomTargetNode coreOne = fluent.Environments.Targets["core-1"];                                  // the branches dc-a gave it, each with its own word
foreach (ISnmpVariableScope branch in coreOne.Variables)
    Print($"core-1 branch {branch.Branch,-8} every {(branch.PollOverrides?.Interval ?? fluent.Environments["lab"].Scopes["dc-a"].PollOverrides?.Interval)?.TotalSeconds}s");

await Task.Delay(TimeSpan.FromMilliseconds(2600));
Print($"status  {fluent.Status}");                                                       // the state of everything beneath, folded
await using ISnmpNotificationReceiver traps = fluent.Receivers.Create("traps");
await SnmpNotifications.Trap(linkDown, fluent.Senders.Create(new SnmpTarget { Name = "manager", EndPoint = traps.EndPoint })).SendAsync();
await foreach (SnmpNotification notification in traps.Take(1))
    Print($"trap    {notification.TrapOid} from {notification.Source}");
await fluent.StopAsync();
```

Output:

```text
   core-1  timeout=1s retries=1 deadline=4s inFlight=4 rate=50 breaker=0.5 community=***
   core-2  timeout=0.75s retries=1 deadline=4s inFlight=1 rate=5 breaker=0.5 community=***
   edge-1  timeout=0.5s retries=0 deadline=4s inFlight=2 rate=50 breaker=0.5 community=***
   vault   -> 2s deadline, community ***
   core-1 branch system   every 1s
   core-1 branch ifTable  every 3s
   status  FathomPollStatus { Polls = 3, Answering = 3, Broken = 0, Ticks = 6, Failures = 0, LastTickAt = 11/30/2026 16:04:14 +00:00, LastDuration = 00:00:00.0016462, LastFailureAt = , LastFailure =  }
   trap    1.3.6.1.6.3.1.1.5.3 from 127.0.0.1:57038
```
