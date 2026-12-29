# 7. Serve and proxy

The same engine is an agent. A variable set served is a device; a plane served is one twin per target,
fed by the one poll, so managers read the twins and the devices see one manager. A twin fed from history is
a simulator.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines, then [step 2](02-the-environment.md#the-config)'s
config and host blocks, which make `fathom` and `environment`. The traps at the end of the
page need one more line at the top:

<!-- snippet: tutorial-serve-and-proxy-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
```

The step serves a device, `core`, and [step 5](05-watch.md#the-plane)'s plane, and reads both back through channels from
the host's `factory`:

<!-- snippet: tutorial-serve-and-proxy-start -->
```csharp
IFathomTargetNode core = environment.Targets["core-1"];
ISnmpChannelFactory factory = fathom.Channels;
await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)) { IntervalFixed = true });
```

## Serve a variable set

<!-- snippet: tutorial-serve-and-proxy-snapshot -->
```csharp
SnmpVariableSet snapshot = await core.GetSubtreeAsync("system");
await using ISnmpListener proxy = snapshot.Serve(new IPEndPoint(IPAddress.Loopback, 17170), community: "public");

await using ISnmpChannel viaProxy = factory.Create(new SnmpTarget { Name = "proxy", EndPoint = proxy.EndPoint });
Console.WriteLine((await viaProxy.GetVariablesAsync(["sysName"])).Get<string>("sysName"));
```

Output:

```text
core-1
```

Bound to the unspecified address (`0.0.0.0` or `[::]`), a listener serves from one socket per address the
host has, replies from the address it was asked on, and follows the host's addresses as they change. An
`SnmpAgent` answers from an `SnmpVariableSet` or an `SnmpTwin`; the config's `Agents` section binds one when the host starts,
with `Communities` a community per source network:

# [C#](#tab/csharp)

<!-- snippet: tutorial-serve-and-proxy-agent -->
```csharp
FathomConfig agents = new FathomConfig()
    .Agent("sim", sim => sim
        .WithBind("0.0.0.0:161")
        .WithCommunity("public")
        .WithNetworkCommunity("10.0.0.0/8", "ops"));   // the longest prefix wins; a listed network with another community earns silence
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: tutorial-serve-and-proxy-agent -->
```yaml
Fathom:
  Agents:
    sim:
      Bind: 0.0.0.0:161
      Community: public
      Communities:
        10.0.0.0/8: ops        # the longest prefix wins; a listed network with another community earns silence
```

---

What it answers from is a saved set the config names (`Serves`, see
[Serve an agent](../how-to/serve-an-agent.md#4-serve-from-the-config)), or code:
`services.AddSnmpAgent("sim", _ => new SnmpAgent(values, community: "public"))`.

## Serve the plane

Serving a twin lets several upstream tools read the same cached samples without adding a device poll per reader.

<!-- snippet: tutorial-serve-and-proxy-plane -->
```csharp
await using SnmpServedTwins twins = plane.Serve();                                 // one twin per target, on its own socket
await Task.WhenAll(twins.WhenServedAsync("core-1"), twins.WhenServedAsync("core-2")); // a twin is bound when its target first reports
await using ISnmpChannel viaTwin = factory.Create(new SnmpTarget { Name = "core-1 (proxy)", EndPoint = twins.EndPoints["core-1"] });
SnmpVariableSet read = await viaTwin.GetVariablesAsync(["ifInOctets.1", "sysUpTime"]);
Console.WriteLine($"{twins.Count} twins; core-1's twin answers ifInOctets.1 = {read["ifInOctets.1"]}");
```

Output:

```text
2 twins; core-1's twin answers ifInOctets.1 = 18161
```

## Replay history through a twin

`SnmpTwin` implements `ISnmpChannel`, so a target node over it stands in an environment like any other and replays
yesterday's samples with zero sockets.

<!-- snippet: tutorial-serve-and-proxy-replay -->
```csharp
SnmpVariableSample[] yesterday =
[
    new(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-9"), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
    new(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(31337), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
];
await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-9", EndPoint = SnmpAddress.Parse("10.0.0.9") });
await twin.WriteAsync(yesterday.ToAsyncEnumerable());                              // a store's ReadAsync feeds it the same way
await using var core9 = new FathomTargetNode(twin.Target, twin);
await using var replayed = new FathomEnvironment([FathomScope.Of("archive", [core9])], name: "yesterday");

await foreach (SnmpVariableSample sample in replayed.GetAsync(["sysName", "ifInOctets.1"]))
    Console.WriteLine($"{sample.Environment}/{sample.Scope}/{sample.Target} {sample} (from {sample.At:yyyy-MM-dd})");
```

Output:

```text
yesterday/archive/core-9 sysName.0 = core-9 (from 2026-09-07)
yesterday/archive/core-9 ifInOctets.1 = 31337 (from 2026-09-07)
```

## Traps and informs

A receiver is a stream of notifications; a sender is minted for a manager. `.Add(...)` attaches payload varbinds to
the trap (here `ifIndex.7 = 7`). An inform waits for acknowledgement within its retry budget (`SendAsync()` returns `Task<bool>`),
and Fathom's receiver acknowledges by the socket the inform arrived on.

<!-- snippet: tutorial-serve-and-proxy-traps -->
```csharp
await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
ISnmpNotificationSender sender = fathom.Services.GetRequiredService<ISnmpNotificationSenderFactory>()
    .Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint });

await SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender)             // linkDown
    .Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), SnmpValue.Integer(7))
    .SendAsync();

await foreach (SnmpNotification trap in receiver)
{
    Console.WriteLine($"{SnmpMib.Default.Describe(trap.TrapOid)} from {trap.Source}: {string.Join(", ", trap.Varbinds.Select(v => $"{SnmpMib.Default.Describe(v.Oid)} = {v.Value}"))}");
    break;
}
```

Output:

```text
linkDown from 127.0.0.1:58491: ifIndex.7 = 7
```

The host registers the sender factory (`AddSnmpNotificationSender()` does it in a container of your own); the
config's `Receivers` section opens receivers with the host.

## Next steps

[8. Export a template](08-export-a-template.md).
