# 5. Watch the environment

A plan is what to poll and how often. `Watch` sends it down the tree, every level refines it, every
branch polls on its own timer, and the samples come up as one stream. Nothing schedules; the tree is the
schedule.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines, then [step 2](02-the-environment.md#the-config)'s
config and host blocks, which make `fathom` and `environment`: dc-a every 5 s, its
ifTable branch every 2 s, dc-b inheriting 10 s. The last section calls `AddConsole()`. The Environment project already brings in
`Microsoft.Extensions.Logging.Console` through Hosting. If you declare direct dependencies on the APIs
you use, reference the same version as Hosting. Add these lines at the top:

<!-- snippet: tutorial-watch-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
```

## Watch

<!-- snippet: tutorial-watch-watch -->
```csharp
var plan = new FathomPollPlan(["sysName", "sysUpTime", "ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromSeconds(10));
await using FathomMonitor monitor = environment.Watch(plan);
Console.WriteLine($"{monitor.Leaves} leaves polling");

await foreach (SnmpVariableSample sample in monitor.Take(4))
    Console.WriteLine($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value} at {sample.At:ss.fff}");
```

Output:

```text
5 leaves polling
dc-a/core-1 ifInOctets.1 = 18161 at 02.894
dc-a/core-1 ifOperStatus.1 = 1 at 02.894
dc-a/core-2 ifInOctets.1 = 18162 at 03.862
dc-a/core-2 ifOperStatus.1 = 1 at 03.862
```

Five leaves: core-1 and core-2 each have a system branch and an ifTable branch that the plan covers, and
edge-1 has system only. A branch that covers none of the plan polls nothing.

## The stream is LINQ

<!-- snippet: tutorial-watch-linq -->
```csharp
await foreach (SnmpVariableSample sample in monitor
    .Where(sample => sample.Scope == "dc-a" && sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal))
    .Take(2))
    Console.WriteLine($"{sample.Target}: {sample.Object.Name} = {sample.Value}");
```

Output:

```text
core-1: ifInOctets.1 = 18161
core-2: ifInOctets.1 = 18162
```

`Current` is the latest sample of every object, true with or without a reader; `Status` is what the polls
know about themselves, merged up the tree.

<!-- snippet: tutorial-watch-current -->
```csharp
foreach (SnmpVariableSample sample in monitor.Current.OrderBy(s => s.Target).ThenBy(s => s.Object.Oid))
    Console.WriteLine($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value}");
Console.WriteLine(monitor.Status);
```

Output:

```text
dc-a/core-1 sysUpTimeInstance = 00:20:34.56
dc-a/core-1 sysName.0 = core-1
dc-a/core-1 ifOperStatus.1 = 1
dc-a/core-1 ifInOctets.1 = 18161
dc-a/core-2 ifOperStatus.1 = 1
dc-a/core-2 ifInOctets.1 = 18162
FathomPollStatus { Polls = 5, Answering = 3, Broken = 0, Ticks = 5, Failures = 0, LastTickAt = 11/29/2026 18:14:05 +00:00, LastDuration = 00:00:00.0011827, LastFailureAt = , LastFailure =  }
```

`Polls = 5` counts the five active leaf polls. At this instant, three polls succeeded on their last
tick (`Answering = 3`). Several polls can refer to the same device. Two monitors observing the same objects at the same interval share one poll,
and each gets the whole stream. A branch watched alone polls alone.

```mermaid
flowchart LR
    P["Variables / FathomPollPlan"] --> M["FathomMonitor (polls per leaf)"]
    M --> DP["FathomDataPlane (one shared stream)"]
    DP --> W["Watches: (Where · Rules · Sinks)"]
    DP --> L["await foreach (LINQ · Windows)"]
```

## The plane

The data plane is the one shared poll every consumer plugs into: windows on the time axis, rules written as
text, and a detector as a `Select`.

<!-- snippet: tutorial-watch-plane -->
```csharp
await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)) { IntervalFixed = true });

await foreach (SnmpVariableSampleBatch window in plane.Windows(TimeSpan.FromSeconds(1)).Take(2))
    Console.WriteLine($"{window}: {string.Join("; ", window.Targets.Select(t => $"{t} " + string.Join(", ", window.For(t).Entries)))}");

await foreach (SnmpVariableSample sample in plane.Where("Object.Name == \"ifInOctets.1\" && Value > 18161").Take(1))
    Console.WriteLine($"filtered {sample.Target} {sample}");
```

Output:

```text
[18:14:06.000, 18:14:07.000) 4 sample(s) from 1 target(s): core-1 ifOperStatus.1 = 1, ifInOctets.1 = 18161
[18:14:07.000, 18:14:08.000) 8 sample(s) from 2 target(s): core-2 ifOperStatus.1 = 1, ifInOctets.1 = 18162; core-1 ifOperStatus.1 = 1, ifInOctets.1 = 18161
filtered core-2 ifInOctets.1 = 18162
```

`IntervalFixed = true` tells the tree to keep this plan's 500 ms interval instead of letting the environment, scope, or
branch `Interval` settings override it. An enforced policy can still change the cadence. `Where(...)` accepts Dynamic LINQ expressions over `SnmpVariableSample` properties.

In a config, the levels' `Variables` are this plane — what every target beneath pulls — started with the
host and handed to every consumer that asks (`fathom.Plane`, or `FathomDataPlane` from the container). A watch is
a named view of it that polls nothing: its `Where` narrows the samples, it feeds the sinks it names, and its
`Rules` say when one becomes true and when it is over, at a level, a `LogLevel` from `Microsoft.Extensions.Logging`. Both are said in code
or in the file:

# [C#](#tab/csharp)

<!-- snippet: tutorial-watch-rules -->
```csharp
FathomConfig watched = new FathomConfig()
    .Environment("lab", lab => lab.WithCommunity("public")
        .Variable("ifOperStatus.1", port => port.WithInterval(TimeSpan.FromMilliseconds(500)))   // port 1: this rule is about one row
        .Scope("dc-b", dc => dc.Target("edge-1", "127.0.0.1:17163")))
    .Watch("ports", w => w
        .Rule("Object.Name == \"ifOperStatus.1\" && Value == 2", LogLevel.Warning, "port 1 is down"));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-watch-rules -->
```yaml
Fathom:
  Environments:
    lab:
      Community: public
      Variables:
        - Objects: [ ifOperStatus.1 ]              # port 1: this rule is about one row
          Interval: 00:00:00.5
      Scopes:
        dc-b:
          Targets:
            edge-1:
              Address: 127.0.0.1:17163
  Watches:
    ports:
      Rules:
        - When: 'Object.Name == "ifOperStatus.1" && Value == 2'
          Level: Warning
          Message: port 1 is down
```

---

`StartAsync` starts what the config declares: the polls, and the rules over them. A host you only read from
needs no start, so without this line the rule never runs. A host started with `AddFathom()` in it does this for you. A rule
speaks through the log, so the host is given one that writes to the console:

<!-- snippet: tutorial-watch-start -->
```csharp
await using FathomHost watching = FathomHost.From(watched, services => services.AddLogging(logging => logging.AddConsole()));
await watching.StartAsync();                 // the polls begin, and the rules with them
await Task.Delay(TimeSpan.FromSeconds(1));   // a service runs until it is stopped; this program, for a second
```

Output: `edge-1`'s port 1 is down, and the rule says so once, at the first poll that finds it. The log's `info` lines are left out here.

```text
warn: Fathom.Rules[1010]
      port 1 is down: lab/dc-b/edge-1 ifOperStatus.1 = 2 at 2026-12-22T17:47:34.6334484+00:00
```

## Next steps

[6. Configure from a file](06-configure-from-a-file.md): the same config, as a file.
