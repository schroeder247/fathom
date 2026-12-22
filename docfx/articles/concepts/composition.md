# Composition

Fathom builds one graph, and there are two ways to build it: **by hand**, constructing each component and
passing it to the next, and **through the container**, where a configuration describes the same graph and
`AddFathom` composes it. The two produce the same objects. This page shows the same graph both ways and
explains what the container adds.

## Where this sits

```mermaid
flowchart LR
    D["FathomConfiguration (the configuration)"] -->|FathomContext.From| C["FathomContext"]
    D -->|AddFathom| S["IServiceCollection"]
    S -->|FathomEnvironmentComposition.Compose| E["FathomEnvironment"]
    H["new FathomTargetNode / FathomScope.Of"] --> E
    E -->|Watch| P["FathomDataPlane"]
```

## The same graph, two ways

**By hand.** Every component is a constructor or a static; nothing is hidden.

<!-- snippet: composition-by-hand -->
```csharp
await using var exchange = new UdpSnmpExchange();
SnmpMib mib = SnmpMib.Default;
var core1 = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "public" };
var core2 = new SnmpTarget { Name = "core-2", EndPoint = IPEndPoint.Parse("10.0.0.2:161"), Community = "public" };

FathomScope dcA = FathomScope.Of("dc-a",
[
    new FathomTargetNode(core1, new SnmpChannel(core1, exchange, new BerSnmpCodec()).WithMib(mib)),
    new FathomTargetNode(core2, new SnmpChannel(core2, exchange, new BerSnmpCodec()).WithMib(mib)),
]);
await using var environment = new FathomEnvironment([dcA], mib: mib, name: "lab");

await foreach (SnmpValueSample<TimeSpan> up in environment.Watch(SnmpV2Mib.SysUpTime, TimeSpan.FromSeconds(10)))
    Console.WriteLine($"{up.Target} has been up {up.Value}");
```

**Through the configuration.** The same words, once, as data. The configuration is `FathomConfiguration`, written
fluently in code, or the YAML a file says for the same graph:

# [C#](#tab/csharp)

<!-- snippet: composition-through-configuration -->
```csharp
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab
        .Variable("sysUpTime", up => up.WithInterval(TimeSpan.FromSeconds(10)))      // what every target beneath pulls
        .Scope("dc-a", scope => scope
            .Target("core-1", "10.0.0.1")
            .Target("core-2", "10.0.0.2")));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: composition-through-configuration -->
```yaml
Fathom:
  Environments:
    lab:
      Variables:
        - { Objects: [sysUpTime], Interval: 00:00:10 }   # what every target beneath pulls: the plane polls it
      Scopes:
        dc-a:
          Targets:
            core-1: { Address: 10.0.0.1 }
            core-2: { Address: 10.0.0.2 }
```

---

The context realises either one — `FathomContext.From(configuration)` for the code, `FathomContext.From(section)` for
the file's `Fathom` section — and its plane is the watch, running:

<!-- snippet: composition-context -->
```csharp
await using FathomContext context = FathomContext.From(configuration);
await context.StartAsync();
await foreach (SnmpVariableSample sample in context.Plane!) Console.WriteLine(sample);
```

`FathomContext.From` is the container in one line: it builds a host, calls `AddFathom`, and hands out what the
configuration declared through `Environments`, `Plane`, `Channels`, `Receivers`, `Agents`, `Senders`, `Mib` and
`Status`. In an application that already has a host, the same happens with `services.AddFathom(configuration)`, which reads the configuration's `Fathom` section,
and the root is injected as `FathomEnvironments`, `IFathomScope`, `IFathomNode` or `ISnmpQueryable`; one environment by name as `[FromKeyedServices("lab")] FathomEnvironment` (or `IFathomEnvironment`).

The tree the container builds is `FathomEnvironmentComposition.Compose(options, mib, channels, ...)`: a
`FathomTargetNode` per target row, a `FathomScope` per scope, and a `SnmpVariableScope` per branch a target ends
up watching. Branches union, so that last one is every level's `Variables:` rows added together, a prefix
named at more than one level staying one branch that takes the nearest level's words, ordered by OID. There is no second model; the fluent verbs in [Fluent surface](../reference/fluent-surface.md)
write the same options types the configuration binder fills.

## What the container adds

By hand you own the lifetime and the wiring. The container adds five things you would otherwise write:

1. **Validation at build.** The configuration is bound with `ErrorOnUnknownConfiguration`, every section is
   validated by its generated validator, and `ValidateOnStart` refuses a host whose configuration is wrong before a
   socket opens. An unknown key, a `FailureRatio` above one, a `Deadline` shorter than a `Timeout`: each names
   its key.
2. **Reload.** `FathomEnvironments` follows `IOptionsMonitor<FathomConfiguration>`. When the file changes,
   `Reconcile` adds the targets that appeared, retires the ones that left, and keeps every reader attached; a
   running `FathomMonitor` sees the new leaves on its next tick. [Run as a service](../how-to/run-as-a-service.md) shows it.
3. **Discovery.** A scope may say `Discover: { Service: "snmp://switches" }` instead of listing targets.
   `FathomDiscovery` resolves the name through the framework's service discovery (the `Services:` section, DNS
   SRV, a bare host name) and asks the environment to compose again when the answer changes.
4. **The shared wire.** One `UdpSnmpExchange` for every channel, one `FathomRateLimits` for every target's
   `Rate` and `InFlight`, one `ISnmpChannelFactory` that applies the target's `Retries`, `Breaker` and
   `Deadline` at its exchange and wraps every channel with the MIB and the registered decorators.
5. **Hosting.** What the configuration declares runs with the host: the agents bind and the receivers open
   (registered by `AddSnmp`), then the tree composes and the plane watches (registered by `AddFathom`), when the
   host starts, never when the first consumer asks. The health check `fathom` reports
   the fold of every poll's `FathomPollStatus`.

## Named things are keyed services

Every name in the configuration is a key. A target node, a target's channel, an agent and a receiver inject by name:

<!-- snippet: composition-keyed-services -->
```csharp
public sealed record Uplinks([FromKeyedServices("core-1")] IFathomTargetNode Core, [FromKeyedServices("uplink")] ISnmpChannel Channel);
```

`context.Channels.Create("uplink")` and `context.Environments.Targets["core-1"]` are the same lookups by hand. A
keyed channel names any target the configuration declares, the tree's own when there is a tree, and so does a module's client (`[FromKeyedServices("core-1")] AcmeFanMib.Client`
after `AddSnmpClient<AcmeFanMib.Client>()`); [Inject devices into an app](../how-to/inject-devices.md) injects every part of
the tree this way.
An unknown name fails at resolution with the factory's message naming the configuration; the container cannot
validate a key it has never seen.

## Adding to the graph in code

The `Add*` verbs write the same configuration the file does, so code and configuration compose:

| Verb | Writes |
| --- | --- |
| `AddFathom(snmp => …)` | the configuration in code: `snmp.Environments`, `snmp.Targets`, `snmp.Watches`, `snmp.Policies`, `snmp.Receivers`, `snmp.Agents` — one door, layered onto whatever a file said |
| `AddSnmpChannelDecorator(decorate)` | a decorator applied to every channel the factory mints |
| `AddSnmpNotificationSender()` | the `ISnmpNotificationSenderFactory` |
| `AddSnmpAgent(name, agent, configure)` | an `Agents:` entry served from the `ISnmpAgent` the delegate returns; returns the agent's builder |
| `.AddVacm(vacm => …)`, `.RequireCommunity(…)`, `.AddDecorator(…)` on that builder | that agent's views (names resolved through the container's MIB), its community, its decorators — no other agent's |
| `AddSnmpTarget(name, address, configure)` | a top-level `Targets:` entry; its builder's `.AddDecorator(…)` wraps that device's channels only |
| `AddSnmpNotificationReceiver(name, configure)` | a `Receivers:` entry |
| `AddSnmpMib(configure)`, `AddMibDirectory`, `AddMibModuleFile`, `AddMibModule` | the corpus every channel names with |

Order matters only for decorators: the first registered is outermost, so registration reads top-down along a
request's path, and the defaults for every channel sit outside the ones a single target adds.

## Removing is composition too

A read-only environment is `AddSnmpChannelDecorator(channel => channel.AsReadOnly())`; a confined one is
`WithinSubtree("interfaces")`. Nothing is configured off; a capability is absent because the decorator that
refuses it is present. [Channels and decorators](channels-and-decorators.md) explains the rule.

## Next

- [Fluent surface](../reference/fluent-surface.md): every verb, per options type.
- [Config file](../reference/config-file.md): the same configuration as YAML.
- [Run as a service](../how-to/run-as-a-service.md): the graph inside a generic host.
