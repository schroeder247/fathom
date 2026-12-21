# The components

Most programs never meet these pieces one by one: they start from a configuration and a context, and read the
devices by name ([Read a device](../tutorial/01-read-a-device.md)). This page is for when you build on the layer
underneath. Fathom is a ladder of components. Each rung is usable on its own with nothing above it, and each has one
verb that lifts it onto the next. This page shows every component **alone** (the smallest complete use,
with what it prints), and the verb it **composes into**. The words are the [model](model.md)'s; every
identifier exists in `Fathom.Snmp.Wire`, `Fathom.Snmp.Core` (the parts), `Fathom.Snmp.Hosting` (`AddSnmp`) or
`Fathom.Snmp.Environment` (`AddFathom`, the tree).

```mermaid
flowchart LR
    V["Oid · SnmpValue · Varbind"] -->|GetAsync| C["ISnmpChannel"]
    T["SnmpTarget"] -->|factory.Create| C
    M["SnmpMib"] -->|WithMib| C
    C -->|ReadAsync / SnapshotAsync| S["SnmpVariableSet"]
    C -->|WalkAsync| W["a walk: IAsyncEnumerable of SnmpVariableSample"]
    W -->|SnmpTable.Shape| TB["SnmpTable"]
    T -->|Target / Scope / Discover| E["FathomEnvironment"]
    E -->|Observe plan| MO["FathomMonitor"]
    E -->|Watch| P["FathomDataPlane"]
    MO -->|await foreach| ST["a stream"]
    S -->|Serve| A["ISnmpListener (an agent)"]
    ST -->|Serve| TW["SnmpServedTwins"]
    S -->|Export| X["a template"]
```

Every example below assumes `using Fathom;`, `using Fathom.Snmp;` and `using System.Net;`. Where a
container is used, the Setup block is:

<!-- snippet: components-setup -->
```csharp
await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();
SnmpMib mib = provider.GetRequiredService<SnmpMib>();
var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "public" };
```

## 1. `Oid`, `SnmpValue`, `Varbind`: the wire values

**Alone.** They need no socket and no corpus.

<!-- snippet: components-wire-values -->
```csharp
Oid oid = Oid.Parse("1.3.6.1.2.1.1.3.0");
SnmpValue value = SnmpValue.TimeTicks(4200);
var varbind = new Varbind(oid, value);
Console.WriteLine(varbind.Value.Type);        // prints: TimeTicks
Console.WriteLine(value.As<TimeSpan>());      // prints: 00:00:42
```

**Composes into** a channel: `channel.SetAsync([varbind])` writes one; a read yields samples carrying one each.

## 2. `SnmpTarget`: where and how

**Alone.** A record of words: endpoint, version, credential, the wire words. The same words are the same target.

<!-- snippet: components-target -->
```csharp
var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "public", Retries = 1 };
Console.WriteLine(target.Name);               // prints: core-1
```

**Composes into** a channel (`factory.Create(target)`), a target row of the configuration, a sender
(`Senders.Create(target)`).

## 3. `ISnmpChannel`: one device on the wire

**Alone.** `SnmpChannel` over a `UdpSnmpExchange` with a codec; `V3SnmpChannel` for USM. The factory decides
which from the target's `Version`.

<!-- snippet: components-channel -->
```csharp
await using var exchange = new UdpSnmpExchange();
await using ISnmpChannel channel = new SnmpChannel(target, exchange, new BerSnmpCodec()).WithMib(mib);
await foreach (SnmpVariableSample sample in channel.GetAsync([mib.Reference("sysName")]))
    Console.WriteLine($"{sample.Object.Name} = {sample.Value}");   // prints: sysName.0 = core-1
```

`WithMib(mib)` composes the MIB into the channel: names are resolved on the way out, and every sample is named
and defined on the way in. It is the first thing the factory does to every channel it mints; a channel without it
names what it reads by OID (`1.3.6.1.2.1.1.5.0`).

**Composes into** a variable set (`ReadAsync`, `SnapshotAsync`), a table (`TableAsync`), a target node of the
tree, a decorated channel (`AsReadOnly()`, `WithinSubtree(...)`).

## 4. `SnmpMib`: the names

**Alone.** `SnmpMib.Default` is the embedded standard set; `With(nodes)` adds an imported module.

<!-- snippet: components-mib -->
```csharp
SnmpMib mib = SnmpMib.Default;
Console.WriteLine(mib.Reference("ifInOctets.3").Oid);            // prints: 1.3.6.1.2.1.2.2.1.10.3
Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.1.5.0")));  // prints: sysName.0
```

**Composes into** a channel (`channel.WithMib(mib)`, which every channel the factory mints already carries), the
tree (`WithNames`), the configuration (`Mibs:`), and `SnmpMibSource`, which follows its directories.

## 5. `SnmpVariableSet`: one device, one moment

**Alone.** Built from varbinds or samples; typed by its `Mib`; stamped with its `Target`.

<!-- snippet: components-variable-set -->
```csharp
SnmpVariableSet data = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim-1"))], mib);
Console.WriteLine(data.Get<string>("sysName"));                 // prints: sim-1
```

**Composes into** an agent (`data.Serve(...)`), a twin (`SnmpTwin.From(data)`), a template
(`new ZabbixTemplateExporter("Acme").Export(data, mib)`), a diff (`before.Diff(after)`).

## 6. `SnmpTable`, `SnmpRow`: a walk shaped by the MIB

**Alone.** `SnmpTable.Shape(mib, "ifTable", walk)` groups a walk into rows by index.

<!-- snippet: components-table -->
```csharp
SnmpTable table = await channel.TableAsync("ifTable", mib);
foreach (SnmpRow row in table) Console.WriteLine($"{row.Index}: {row.Get<string>("ifDescr")}");   // prints: 1: lo
```

**Composes into** typed rows (`table.As<TRow>()` for a generated `IMibRowBound<TRow>`), a template.

## 7. `FathomEnvironment`, `FathomScope`, `FathomTargetNode`: the tree

**Alone.** Nodes built in code with `FathomScope.Of` and `new FathomTargetNode(target, channel)`; or the whole
tree from a configuration — written in code, or the YAML a file says for the same tree:

# [C#](#tab/csharp)

<!-- snippet: components-tree -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab.Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1").Target("core-2", "10.0.0.2")));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: components-tree -->
```yaml
Fathom:
  Environments:
    lab:
      Scopes:
        dc-a:
          Targets:
            core-1: { Address: 10.0.0.1 }
            core-2: { Address: 10.0.0.2 }
```

---

`FathomContext.From(configuration)` composes it:

<!-- snippet: components-tree-context -->
```csharp
await using FathomContext context = FathomContext.From(configuration);
Console.WriteLine(context.Environments.Targets.Count);           // prints: 2
Console.WriteLine(context.Environments["lab"]["dc-a"]["core-1"].Target.Name);   // prints: core-1
```

**Composes into** a read at any depth (`environment.GetAsync`, `environment.Targets["core-1"].GetAsync`), a poll
(`Observe(plan)`), a narrowed scope (`Where`), and the plane.

## 8. `FathomMonitor`: a poll, from now on

**Alone.** `node.Observe(plan)` starts the poll and returns the monitor: a stream, and the latest sample per
object (`Current`), the folded `Status`, `Readers`, `Leaves`.

<!-- snippet: components-monitor -->
```csharp
await using FathomMonitor monitor = context.Environments.Observe(new FathomPollPlan([mib.Reference("sysUpTime")], TimeSpan.FromSeconds(10)));
await foreach (SnmpVariableSample sample in monitor)
    Console.WriteLine($"{sample.Target}: {sample.Object.Name} = {sample.Value}");   // prints: core-1: sysUpTimeInstance = 00:00:42
```

**Composes into** the plane, windows (`Windows(width)`), a merge (`FathomMonitor.Merge`), a sink
(`sink.WriteAsync(monitor)`).

## 9. `FathomDataPlane`: the one poll everybody shares

**Alone.** Over any pollable and a plan, or over any stream (`FathomDataPlane.Over(samples)`) for a replay.

<!-- snippet: components-plane -->
```csharp
await using var plane = new FathomDataPlane(context.Environments, new FathomPollPlan([mib.Reference("ifOperStatus")], TimeSpan.FromSeconds(30)));
await foreach (SnmpVariableSample down in plane.Where("Value == 2"))
    Console.WriteLine($"{down.Target}: {down.Object.Name} is down");
```

In a container the configuration's `Variables` declare what it pulls, its `Watches` are named views of it
(`plane.Watch(name)`), and `FathomContext.Plane` hands it out.
**Composes into** rules (`Log(logger, rules)`), served twins (`Serve(...)`), the health check, the status.

## 10. `ISnmpListener`: an agent

**Alone.** A variable set served on a socket; `SnmpAgent` answers, `UdpSnmpListener` binds.

<!-- snippet: components-agent -->
```csharp
await using ISnmpListener agent = data.Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public");
Console.WriteLine(agent.EndPoint.Port > 0);                      // prints: True
```

**Composes into** the configuration's `Agents:` (`AddSnmpAgent`), access control (`agent.WithVacm(vacm)`),
communities per source network (`SnmpNetworkCommunities`).

## 11. `SnmpTwin`, `SnmpServedTwins`: a device that follows a stream

**Alone.** A twin is a variable set that follows a target's samples; a stream served is one twin per target.

<!-- snippet: components-twins -->
```csharp
await using SnmpServedTwins twins = plane.Serve(community: "public");
foreach ((string name, IPEndPoint endPoint) in twins.EndPoints) Console.WriteLine($"{name} served at {endPoint}");
```

**Composes into** a simulator, a proxy farm, a replay of a recording.

## 12. Notifications: `SnmpNotifications`, senders, receivers

**Alone.** A receiver is a stream of `SnmpNotification`; a sender sends a trap or retransmits an inform
until it is acknowledged.

<!-- snippet: components-notifications -->
```csharp
await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
bool acknowledged = await SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender).SendAsync();
await foreach (SnmpNotification notification in receiver) Console.WriteLine(notification.TrapOid);
```

**Composes into** the configuration's `Receivers:` and the senders factory (`context.Senders`).

## 13. Templates

**Alone.** `ZabbixTemplateExporter` exports a variable set, a plan or a scope; `PrometheusTemplateExporter` exports a variable set.

<!-- snippet: components-templates -->
```csharp
string yaml = new ZabbixTemplateExporter("Acme Switch", "Templates/Network").Export(plan, mib);
```

## Next

- [Composition](composition.md): the same graph by hand and through DI.
- [How watching works](watching.md): what a poll does each tick.
