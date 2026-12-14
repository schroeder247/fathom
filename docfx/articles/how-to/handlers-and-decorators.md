<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Write handlers and decorators

Behaviour composes over interfaces: a channel decorator changes one verb and forwards the rest, a node
decorator wraps a tier of the tree and follows navigation, an agent decorator vets a request before the
agent sees it. There is no pipeline framework and no new hierarchy; a new behaviour costs one class and one
method.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `channel`, `factory`,
`target`, `context`, `services` (an `IServiceCollection` with `AddFathom()`); for §4 `loggers`, an `ILoggerFactory`;
for §5 `values`, the `SnmpVariableSet` an agent serves ([Serve an agent](serve-an-agent.md)).

## 1. Stack the built-in channel decorators

<!-- snippet: handlers-and-decorators-built-in -->
```csharp
ISnmpChannel careful = factory.Create(target)
    .WithinSubtree("system", "ifTable")          // refuses anything outside
    .AsReadOnly();                               // refuses SET
```

The last one applied is the outermost, so a request meets `AsReadOnly` first and `WithinSubtree` next.

## 2. Write your own channel decorator

`SnmpChannelDecorator` is `DelegatingHandler`'s shape for a channel: it holds `Inner`, forwards `Target`,
`GetAsync`, `WalkAsync`, `SetAsync`, `DisposeAsync` and the breaker's `Circuit`, so a decorator declares only
what it changes.

<!-- snippet: handlers-and-decorators-counting -->
```csharp
public sealed class Counting(ISnmpChannel inner) : SnmpChannelDecorator(inner)
{
    public int Reads { get; private set; }

    public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        Reads++;
        return base.GetAsync(objects, cancellationToken);
    }
}
```

Around a channel, it counts the GETs that pass through it:

<!-- snippet: handlers-and-decorators-counting-read -->
```csharp
await using var counting = new Counting(factory.Create(target));
await counting.ReadAsync(["sysName"]);
Console.WriteLine(counting.Reads);              // prints: 1
```

## 3. Apply a decorator to every channel the container mints

`AddSnmpChannelDecorator` registers a `Func<ISnmpChannel, ISnmpChannel>`; the factory applies every
registered one, in registration order, to every channel it creates — the tree's channels and a channel
asked for by name alike.

<!-- snippet: handlers-and-decorators-every-channel -->
```csharp
services.AddFathom()
    .AddSnmpChannelDecorator(channel => new Counting(channel))
    .AddSnmpChannelDecorator(channel => channel.AsReadOnly());
```

The MIB is the innermost decoration: every sample is deserialized on reception, so a decorator sees names,
never bare OIDs.

## 4. Decorate a tier of the tree

A node decorator wraps a scope, a target node or the environment and follows navigation: the scope you
reach through a decorated environment is decorated too.

<!-- snippet: handlers-and-decorators-node -->
```csharp
IFathomScope logged = context.Environments.Logged(loggers.CreateLogger("reads"));
await foreach (SnmpVariableSample _ in logged["core-1"].GetAsync(["sysName"])) { }
```

Output:

```text
dbug: reads[1000] core-1: get sysName
dbug: reads[1001] core-1: get yielded 1 sample(s) in 0.2ms
```

`Logged` exists for `IFathomEnvironment`, `IFathomScope`, `IFathomTargetNode` and any `ISnmpQueryable`.

## 5. Decorate an agent

An `ISnmpAgent` decorator sees the request and its `SnmpRequestContext` — the security model, the
principal, the source address — and hands on, narrows, or answers with silence. Two ship with the SDK:

<!-- snippet: handlers-and-decorators-agent -->
```csharp
ISnmpAgent agent = new SnmpAgent(values, community: "public");

ISnmpAgent viewed = agent.WithVacm(new Vacm()
    .AddCommunity("public", "readers")
    .AddView("systemOnly", view => view.Include("1.3.6.1.2.1.1"))
    .Grant("readers", readView: "systemOnly"));                          // VacmAgent: RFC 3415 views

ISnmpAgent guarded = new SnmpNetworkCommunities(agent, new Dictionary<string, string>
{
    ["10.0.0.0/8"] = "ops",
    ["0.0.0.0/0"] = "public",
});                                                                       // a community per source network
```

Your own is the interface: implement `HandleAsync(SnmpMessage, SnmpRequestContext, CancellationToken)` and
return `null` to answer nothing, which is what an agent does for a bad community. `context with
{ PrincipalVetted = true }` tells the agent beneath that the principal has been accepted already.

## 6. Know the order

| Layer | What it sees | Where it is applied |
| --- | --- | --- |
| channel decorators | one target's requests and samples | `AddSnmpChannelDecorator`, or `.AsReadOnly()` on a channel |
| the resilience pipeline | one target's datagrams: retransmit, breaker, deadline, limits | beneath every channel, from the target's words — [Add resilience](resilience.md) |
| node decorators | a tier of the tree and everything navigated from it | `.Logged(...)` |
| agent decorators | every request an agent receives | `.WithVacm(...)`, `SnmpNetworkCommunities`, or the configuration's `Communities:` |

## Next steps

- [Write safely](write-safely.md)
- [Control access (VACM)](access-control.md)
- [Add resilience](resilience.md)
