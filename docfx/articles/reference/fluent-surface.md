<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# The fluent surface

Fathom composes with chains, and every chain writes the same thing: the options graph
(`FathomConfiguration`) that a file binds. A verb is *chainable* when it returns the type it was called
on, so a configuration can be written top to bottom in one expression and handed to `FathomContext.From(...)` or
bound by `AddFathom`. This page lists every chainable verb on the branch, with the type it extends and the key
it writes; the source is `src/Fathom.Snmp.Core/FathomConfigurationExtensions.cs`, and every identifier here exists there.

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
        .Scope("hq", hq => hq
            .WithCommunity("hq-ro")
            .Assign("v3-for-core")
            .Target("core-1", "10.40.1.1", t => t.WithTags("role=core", "vendor=cisco"))));
    snmp.Watches.Add("core-ifs", w => w.WithInterval(TimeSpan.FromSeconds(30)).WithObjects("ifTable").Where("Tag(\"role\") == \"core\""));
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
      Scopes:
        hq:
          Community: hq-ro
          Policies: [v3-for-core]
          Targets:
            - { Name: core-1, Address: 10.40.1.1, Tags: { role: core, vendor: cisco } }
  Watches:
    core-ifs: { Interval: 00:00:30, Objects: [ifTable], Where: Tag("role") == "core" }
  Policies:
    v3-for-core: { When: Tag("role") == "core", Effect: Modify, Set: { User: ops } }
```

---

`Where` takes the selection as text, as here, so a file can say it too; `Where(t => t.Tag("role") == "core")` selects
the same as a lambda, which only code can hold.

| On a named section (`snmp.Environments`, `.Watches`, `.Policies`, `.Channels`, `.Receivers`, `.Agents`) | Returns | Meaning |
| --- | --- | --- |
| `Add(name, configure)` | the section | a row, configured; a second call with the name continues it (the `AddHttpClient` rule) |
| `Add(name)` | the row | the handle, to descend from later: `var hq = acme.Scopes.Add("hq");` |
| `Targets.Add(name, address)` | the target | the same, for a target |

| Verb on `FathomConfiguration` | Writes | Meaning |
| --- | --- | --- |
| `Environment(name, configure)` · `Watch(name, configure)` · `Policy(name, configure)` · `Channel(name, configure)` · `Receiver(name, configure)` · `Agent(name, configure)` | the section's row | the same rows as the properties reach, as verbs that keep the root, so one expression can say a whole configuration |
| `AddUser(name, auth, authPassword, priv, privPassword)` | `Security:Users` | a USM user a v3 target may name |
| `WithSecurity(configure)` · `WithMibs(configure)` · `WithExchange(configure)` · `WithLogging(configure)` | the section | the root's own sections |

| Verb on an environment or a scope (`IFathomScopeWords`) | Writes |
| --- | --- |
| `WithName`, `WithInterval`, `WithStagger`, `WithLogging` | the level's cadence and logging words, cascading to everything beneath |
| `WithCommunity`, `WithVersion`, `WithUser` | the credential every device beneath is spoken to with |
| `WithTimeout`, `WithRetries`, `WithMaxRepetitions`, `WithDeadline`, `WithInFlight`, `WithRate`, `WithBreaker` | the wire words, cascading to every device's channel |
| `Scope(name, configure)` | `Scopes:{name}` — a scope beneath; the chain stays here, so a sibling follows |
| `Target(name, address, configure)` | `Targets` |
| `Variable(oidPrefix, configure)` | `Variables` — branches every target beneath watches, added to what the levels above watch |
| `Discover(service, configure)` | `Discover` — targets from a service: configuration's `Services:`, a hostname, a network |
| `Assign(names...)` · `Exempt(names...)` | `Policies` · `Exempt` — policies in force beneath, or lifted beneath |
| `WithWatches(names...)` | `Watches` — watches associated beneath |
| `WithExchange(configure)` (an environment) | `Exchange` — its own sockets, `Bind` to the address that reaches it |

| Verb on `SnmpTargetOptions` | Writes |
| --- | --- |
| `WithInterval`, `WithStagger`, `WithLogging` | the device's own words |
| `WithCommunity`, `WithVersion`, `WithUser` | its credential |
| `WithChannel(configure)` | `Channel` — `WithPort`, `WithTimeout`, `WithRetries`, `WithMaxRepetitions`, `WithBreaker`, `WithDeadline`, `WithInFlight`, `WithRate` |
| `WithTags("role=core", "poe")` | `Tags` — what the device is, for a condition to select on |
| `Variable(oidPrefix, configure)` | `Variables` — added to the levels above; a prefix named again re-paces that one branch |
| `Assign`, `Exempt`, `Watch` | assignments at this device |

| Verb on `SnmpVariableOptions` | Writes |
| --- | --- |
| `WithInterval`, `WithStagger`, `WithLogging` | the branch's own cadence, the finest tree word |
| `Assign`, `Exempt` | policies in force at this branch: a cadence enforced on it, or a denial |

| Verb on `FathomWatchOptions` | Writes |
| --- | --- |
| `WithInterval(interval)` · `WithStagger(stagger)` | `Interval` · `Stagger` — the watch's own cadence, which wins over the tree's |
| `WithObjects(names...)` | `Objects` |
| `Where(predicate)` · `Where(text)` | `Where` — which devices, wherever the tree put them |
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
| `Append(add)` | `Effect: Append`, `Add` — `WithTags`, `WithWatches`, `Variable` |
| `Deny()` | `Effect: Deny` |
| `Audit(message, level)` | `Effect: Audit`, `Log` |

| Verb on `SnmpChannelProfileOptions` · `SnmpReceiverOptions` · `SnmpAgentOptions` · `FathomLoggingOptions` | Writes |
| --- | --- |
| `WithAddress`, `WithCommunity`, `WithVersion`, `WithUser`, `WithChannel`, `WithLogging` | a profile's words |
| `WithBind(bind)`, `WithBuffer(capacity, whenFull)` | a receiver's `Bind`, `Buffer` and `WhenFull` |
| `WithBind(bind)`, `WithCommunity`, `WithWriteCommunity`, `WithWriteUsers`, `WithServes(path)`, `WithEngineId`, `WithConcurrency` | an agent's words |
| `WithLevel`, `WithKind(kind, level)`, `WithProvider(alias, level)`, `WithBuffer(level)` | `Level`, `Kinds[kind]`, `Providers[alias]`, `Buffer` |

The reach words cascade: `Community`, `User`, `Timeout`, `Retries`, `Breaker`, `Deadline`, `InFlight` and
`Rate` at the environment reach every device beneath, a scope's word wins over the environment's, a device's
own over its scope's. `FathomConfiguration.Targets(configuration)` shows the cascade's result as `SnmpTarget`
records, exactly as the tree settles them — policies applied.

## Realising a configuration

| Verb | Returns | Meaning |
| --- | --- | --- |
| `FathomContext.From(configuration)` | `FathomContext` | the configuration realised in an embedded host: `Environments` (the root), `Plane`, `Channels`, `Receivers`, `Agents`, `Senders`, `Mib`, `Status`, `Services`; `StartAsync`/`StopAsync` |
| `FathomContext.From(IConfiguration)` / `From(IDictionary)` | `FathomContext` | the same, from a bound section or a hashtable |
| `services.AddFathom()` | `IServiceCollection` | the host's own `Fathom` section is the configuration, followed as the host reloads it |
| `services.AddFathom(section)` | `IServiceCollection` | a section given explicitly |
| `FathomConfiguration.Bind(section)` / `Bind(dictionary)` | `FathomConfiguration` | the graph, validated |
| `FathomConfiguration.Build(section, mib, channels, ...)` | `FathomEnvironments` | the tree without a container: every environment, as one scope |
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
| `IFathomScope` (`FathomEnvironments`, `FathomEnvironment`, a scope, a target node) | `Where(predicate)` · `this[name]` · `TryGet` · `Scopes[name]` · `Targets` · `GetAsync` · `WalkAsync` · `Observe(plan)` | [Composition](../concepts/composition.md) |
| `IFathomNode` and every tier | `Logged(logger)` · `WithNames(mib)` | [Channels and decorators](../concepts/channels-and-decorators.md) |
| `ISnmpChannel` | `AsReadOnly()` · `WithinSubtree(subtrees)` · `GetAsync` · `WalkAsync` · `SetAsync` | [Channels and decorators](../concepts/channels-and-decorators.md) |
| `ISnmpQueryable` (a channel, a node) | `ReadAsync(names)` · `SnapshotAsync(...)` — a set, or one set per target on a scope · `TableAsync(...)` | [The model](../concepts/model.md) |
| `IAsyncEnumerable<SnmpVariableSample>` (a monitor, the plane, a walk) | the BCL's async LINQ · `Windows(width)` · `Paced()` · `Serve(...)` · `sink.WriteAsync(samples)` | [Streams and queries](../concepts/streams-and-queries.md) |
| `FathomDataPlane` | `Where(string)` · `Select(string)` · `Log(logger, rules)` · `Windows(width)` · `Serve(...)` · `Current` · `Readers` · `Status` | [How watching works](../concepts/watching.md) |
| `FathomMonitor` | `Current` · `Status` · `Readers` · `Leaves` · `StampedBy` · `Merge` | [How watching works](../concepts/watching.md) |
| `SnmpVariableSampleBatch` | `For(target)` · `Subtree(branch)` | [How watching works](../concepts/watching.md) |
| `SnmpVariableSet` | `Subtree(branch)` · `Diff(later)` · `Get<T>` · `TryGet<T>` · `ToNameDictionary()` · `Serve(...)` | [The model](../concepts/model.md) |
| `SnmpTable` / `SnmpRow` | `this[index]` · `TryGetRow` · `As<TRow>()` · `Get<T>(column)` | [The model](../concepts/model.md) |
| `SnmpMib` → `MibSubtree` → `MibModule` → `MibNode` | `Reference` · `Find` · `Describe` · `Subtree` · `With(nodes)` · `Modules[name]` · `Identity` | [The MIB and names](../concepts/mib-and-names.md) |
| `SnmpNotificationBuilder` (`SnmpNotifications.Trap(oid)` / `Inform(oid)`) | `Add` · `WithUptime` · `WithCommunity` · `WithVersion` · `Build` · `SendAsync` | [Traps and informs](../how-to/traps-and-informs.md) |
| `ISnmpAgent` | `WithVacm(vacm)` · `Serve(bind, ...)` | [Serve an agent](../how-to/serve-an-agent.md) |
| `Vacm` / `VacmView` | `AddCommunity` · `AddUser` · `AddView` · `Exclude` · `Grant` · `ResolveSubtreesWith` · `Include` · `Exclude` | [Control access](../how-to/access-control.md) |
