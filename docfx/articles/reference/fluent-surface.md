# The fluent surface

Fathom composes with chains, and every chain writes the same thing: the options graph
(`FathomConfiguration`) that a file binds. A verb is *chainable* when it returns the type it was called
on, so a configuration can be written top to bottom in one expression and handed to `FathomContext.From(...)` or
bound by `AddFathom`. This page lists every chainable verb on the branch, with the type it extends and the key
it writes; the source is `FathomConfigurationExtensions` in `Fathom.Snmp.Hosting`, and every identifier here exists there.

## The configuration

`new FathomConfiguration()` is the empty configuration. **The root is properties, one per concern** — the shape
`HostApplicationBuilder` recommends — and beneath a property the chain descends the tree it describes: a noun
(`Scope`, `Target`, `Variable`) descends, a verb binds to the noun it follows, and a verb is its key prefixed
`With` (`WithInterval` writes `Interval`), so a reader of the YAML finds the C# and the reverse. The prefix is
C#'s: a method may not share its name with a property on the same type, and `RouteHandlerBuilder` answers the
same constraint the same way (`WithName`, `WithTags`). Two words are not keys because they already have a
native name: `Where` selects, as in LINQ, and writes a policy's `When` (a watch's key is `Where` itself). Below,
`services` is an application's `IServiceCollection`.

# [C#](#tab/csharp)

<!-- snippet: fluent-surface-configuration -->
```csharp
services.AddFathom(snmp =>
{
    snmp.AddUser("ops", AuthProtocol.HmacSha256, "auth-pass", PrivProtocol.Aes128, "priv-pass");
    snmp.Environments.Add("acme", acme => acme
        .WithTimeout(TimeSpan.FromSeconds(2))
        .Variable("ifTable", ifs => ifs.WithInterval(TimeSpan.FromSeconds(30)))
        .Scope("hq", hq => hq
            .WithCommunity("hq-ro")
            .Assign("v3-for-core")
            .Target("core-1", "10.40.1.1", t => t.WithTags("role=core", "vendor=cisco"))));
    snmp.Watches.Add("core-ifs", w => w.Where("Scope == \"hq\""));
    snmp.Policies.Add("v3-for-core", p => p.Where("Tag(\"role\") == \"core\"").Modify(s => s.WithUser("ops")));
});
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: fluent-surface-configuration -->
```yaml
Fathom:
  Security:
    Users:
      - { Name: ops, Auth: HmacSha256, AuthPassword: auth-pass, Priv: Aes128, PrivPassword: priv-pass }
  Environments:
    acme:
      Timeout: 00:00:02
      Variables:
        - { Objects: [ifTable], Interval: 00:00:30 }
      Scopes:
        hq:
          Community: hq-ro
          Policies: [v3-for-core]
          Targets:
            core-1: { Address: 10.40.1.1, Tags: { role: core, vendor: cisco } }
  Watches:
    core-ifs: { Where: Scope == "hq" }
  Policies:
    v3-for-core: { When: Tag("role") == "core", Effect: Modify, Set: { User: ops } }
```

---

`Where` takes the selection as text, as here, so a file can say it too; `Where(t => t.Tag("role") == "core")` selects
the same as a lambda, which only code can hold.

| On a named section (`snmp.Environments`, `.Targets`, `.Watches`, `.Policies`, `.Receivers`, `.Agents`) | Returns | Meaning |
| --- | --- | --- |
| `Add(name, configure)` | the section | a row, configured; a second call with the name continues it (the `AddHttpClient` rule) |
| `Add(name)` | the row | the handle, to descend from later: `var hq = acme.Scopes.Add("hq");` |
| `Targets.Add(name, address)` | the target | the same, for a target |

| Verb on `FathomConfiguration` | Writes | Meaning |
| --- | --- | --- |
| `Environment(name, configure)` · `Watch(name, configure)` · `Policy(name, configure)` · `Target(name, address, configure)` · `Receiver(name, configure)` · `Agent(name, configure)` | the section's row | the same rows as the properties reach, as verbs that keep the root, so one expression can say a whole configuration |
| `SecretStore(name, configure)` | `Secrets` | a store a secret may refer to (`secret://name/path`) — `WithKind`, `WithSetting`, `WithRefresh`, `WithAllowed` |
| `AddUser(name, auth, authPassword, priv, privPassword)` | `Security:Users` | a USM user a v3 target may name |
| `WithSecurity(configure)` · `WithMibs(configure)` · `WithExchange(configure)` · `WithLogging(configure)` · `WithTelemetry(configure)` | the section | the root's own sections |

| Verb on an environment or a scope (`IFathomScopeWords`) | Writes |
| --- | --- |
| `WithName`, `WithInterval`, `WithStagger`, `WithLogging` | the level's cadence and logging words, cascading to everything beneath |
| `WithCommunity`, `WithVersion`, `WithUser` | the credential every device beneath is spoken to with |
| `WithTimeout`, `WithRetries`, `WithMaxRepetitions`, `WithDeadline`, `WithInFlight`, `WithRate`, `WithBreaker` | the wire words, cascading to every device's channel |
| `Scope(name, configure)` | `Scopes:{name}` — a scope beneath; the chain stays here, so a sibling follows |
| `Target(name, address, configure)` | `Targets` |
| `Variable(object, configure)` | `Variables` — what every target beneath pulls, added to what the levels above pull |
| `Discover(service, configure)` | `Discover` — targets from a service: configuration's `Services:`, a hostname, a network |
| `Assign(names...)` · `Exempt(names...)` | `Policies` · `Exempt` — policies in force beneath, or lifted beneath |
| `WithExchange(configure)` (an environment) | `Exchange` — its own sockets, `Bind` to the address that reaches it |

| Verb on `SnmpTargetOptions` | Writes |
| --- | --- |
| `WithInterval`, `WithStagger`, `WithLogging` | the device's own words |
| `WithCommunity`, `WithVersion`, `WithUser` | its credential |
| `WithChannel(configure)` | `Channel` — `WithPort`, `WithTimeout`, `WithRetries`, `WithMaxRepetitions`, `WithBreaker`, `WithDeadline`, `WithInFlight`, `WithRate` |
| `WithTags("role=core", "poe")` | `Tags` — what the device is, for a condition to select on |
| `Variable(object, configure)` | `Variables` — added to the levels above; an object named again re-paces it |
| `Assign`, `Exempt` | policy assignments at this device |

| Verb on `SnmpVariableOptions` | Writes |
| --- | --- |
| `WithObjects(names...)` | `Objects` — more objects pulled at the same cadence |
| `WithInterval`, `WithStagger`, `WithLogging` | the variable's own cadence, the finest tree word |
| `Assign`, `Exempt` | policies in force on what it pulls: a cadence enforced on it, or a denial |

| Verb on `FathomWatchOptions` | Writes |
| --- | --- |
| `Where(predicate)` · `Where(text)` | `Where` — which samples, a predicate over the sample; it polls nothing |
| `WithSinks(names...)` | `Sinks` — the sinks it feeds |
| `Rule(when, level, message)` | `Rules` — a predicate over a sample, a level, a message |

| Verb on `FathomConfiguration` (the root) | Writes |
| --- | --- |
| `WithIdentify(every, hops)` | `Identify` — identify at start, again every so often, explore that many hops |

| Verb on `FathomPolicyOptions` | Writes |
| --- | --- |
| `Where(condition)` · `Where(text)` | `When` — which devices |
| `Observing(condition)` · `Observing(text)` | `Observed` — which samples put it in force, at the device that reported them |
| `WithHolds(duration)` | `Holds` — how long it stays in force after the last matching sample |
| `Modify(set)` | `Effect: Modify`, `Set` — `WithCommunity`, `WithVersion`, `WithUser`, the wire words, `WithInterval`, `WithStagger` |
| `Append(add)` | `Effect: Append`, `Add` — `WithTags`, `Variable` |
| `Deny()` | `Effect: Deny` |
| `Audit(message, level)` | `Effect: Audit`, `Log` |

| Verb on `SnmpReceiverOptions` · `SnmpAgentOptions` · `FathomLoggingOptions` | Writes |
| --- | --- |
| `WithBind(bind)`, `WithBuffer(capacity, whenFull)` | a receiver's `Bind`, `Buffer` and `WhenFull` |
| `WithBind(bind)`, `WithCommunity`, `WithWriteCommunity`, `WithWriteUsers`, `WithServes(path)`, `WithEngineId`, `WithConcurrency` | an agent's words |
| `WithLevel`, `WithKind(kind, level)`, `WithProvider(alias, level)`, `WithBuffer(level)` | `Level`, `Kinds[kind]`, `Providers[alias]`, `Buffer` |

The reach words cascade: `Community`, `User`, `Timeout`, `Retries`, `Breaker`, `Deadline`, `InFlight` and
`Rate` at the environment reach every device beneath, a scope's word wins over the environment's, a device's
own over its scope's. `FathomConfiguration.Declared(configuration)` shows the cascade's result as `SnmpTarget`
records, exactly as the tree settles them — policies applied.

## Realising a configuration

| Verb | Returns | Meaning |
| --- | --- | --- |
| `FathomContext.From(configuration)` | `FathomContext` | the configuration realised in an embedded host: `Environments` (the root), `Plane`, `Channels`, `Receivers`, `Agents`, `Senders`, `Mib`, `Status`, `Services`; `StartAsync`/`StopAsync` |
| `FathomContext.From(IConfiguration)` / `From(IDictionary)` | `FathomContext` | the same, from a bound section or a hashtable |
| `services.AddFathom()` | `IServiceCollection` | the host's own `Fathom` section is the configuration, followed as the host reloads it |
| `services.AddFathom(section)` | `IServiceCollection` | a section given explicitly |
| `FathomConfiguration.Bind(section)` / `Bind(dictionary)` | `FathomConfiguration` | the graph, validated |
| `FathomEnvironments.Build(section, mib, channels, ...)` | `FathomEnvironments` | the tree without a container: every environment, as one scope |
| `FathomConfiguration.ToDictionary(configuration)` / `ToJson(configuration)` | a dictionary / JSON | the configuration as a hashtable, or as text |

## Writing the graph from a container

The DI verbs write the same graph, so a verb and a file compose in either order.

| Verb on `IServiceCollection` | Writes |
| --- | --- |
| `AddFathom()`, `AddFathom(section)`, `AddFathom(mib)` | the SDK, bound to a configuration |
| `AddFathom(snmp => …)` | the one door for a configuration written in code: the same graph, layered onto whatever a file said |
| `AddSnmpMib(configure)`, `AddMibDirectory(directory)`, `AddMibModuleFile(path)`, `AddMibModule(name, text)` | `Mibs` |
| `AddSnmpChannelDecorator(decorate)` | a decorator applied to every channel the factory mints — what a file cannot carry |
| `AddSnmpNotificationSender()` | the sender factory |
| `AddSnmpAgent(name, agent, configure)` | `Agents:{name}`, with the agent code supplies |

## Chains over what a configuration produced

| Receiver | Chainable verbs | Read |
| --- | --- | --- |
| `IFathomScope` (`FathomEnvironments`, `FathomEnvironment`, a scope, a target node) | `Where(predicate)` · `this[name]` · `TryGet` · `Scopes[name]` · `Targets` · `GetAsync` · `SetAsync` · `WalkAsync` · `Watch(plan)` · `AsReadOnly()` · `WithinSubtree(subtrees)` | [Composition](../concepts/composition.md) |
| `IFathomNode` and every tier | `Logged(logger)` · `WithNames(mib)` | [Channels and decorators](../concepts/channels-and-decorators.md) |
| `ISnmpChannel` | `AsReadOnly()` · `WithinSubtree(subtrees)` · `GetAsync` · `WalkAsync` · `SetAsync` | [Channels and decorators](../concepts/channels-and-decorators.md) |
| `ISnmpQueryable` (a channel, a node) | `GetVariablesAsync(names)` · `GetSubtreeAsync(...)` — a set, or one set per target on a scope · `GetTableAsync(...)` | [The model](../concepts/model.md) |
| `IAsyncEnumerable<SnmpVariableSample>` (a monitor, the plane, a walk) | the BCL's async LINQ · `Windows(width)` · `Paced()` · `Serve(...)` · `sink.WriteAsync(samples)` | [Streams and queries](../concepts/streams-and-queries.md) |
| `FathomDataPlane` | `Watch(name)` · `Subscribe(watches)` · `Watches` · `Where(string)` · `Select(string)` · `Log(logger, rules)` · `Windows(width)` · `Serve(...)` · `Current` · `Readers` · `Status` | [How watching works](../concepts/watching.md) |
| `FathomMonitor` | `Current` · `Status` · `Readers` · `Leaves` · `StampedBy` · `Merge` | [How watching works](../concepts/watching.md) |
| `SnmpVariableSampleBatch` | `For(target)` · `Subtree(branch)` | [How watching works](../concepts/watching.md) |
| `SnmpVariableSet` | `Subtree(branch)` · `Diff(later)` · `Get<T>` · `TryGet<T>` · `ToNameDictionary()` · `Serve(...)` | [The model](../concepts/model.md) |
| `SnmpTable` / `SnmpRow` | `this[index]` · `TryGetRow` · `As<TRow>()` · `Get<T>(column)` | [The model](../concepts/model.md) |
| `SnmpMib` → `MibSubtree` → `MibModule` → `MibNode` | `Reference` · `Find` · `Describe` · `Subtree` · `With(nodes)` · `Modules[name]` · `Identity` | [The MIB and names](../concepts/mib-and-names.md) |
| `SnmpNotificationBuilder` (`SnmpNotifications.Trap(new IfMib.LinkDownNotification { … })`, `Trap(oid)`, and `Inform` the same) | `Add` · `WithUptime` · `WithCommunity` · `WithVersion` · `Build` · `SendAsync` | [Traps and informs](../how-to/traps-and-informs.md) |
| `ISnmpAgent` | `WithVacm(vacm)` · `Serve(bind, ...)` | [Serve an agent](../how-to/serve-an-agent.md) |
| `ISnmpNotificationSender` / `SnmpNotificationSenderCollection` | `WithVacm(vacm)` | [Control access](../how-to/access-control.md) |
| `Vacm` / `VacmView` | `AddCommunity` · `AddUser` · `AddView` · `AddContext` · `Exclude` · `Grant` · `ResolveSubtreesWith` · `Include` · `Exclude` | [Control access](../how-to/access-control.md) |
