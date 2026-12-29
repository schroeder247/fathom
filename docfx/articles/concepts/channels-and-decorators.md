# Channels and decorators

A channel is one device on the wire. Everything that changes what a channel does, without changing what a
channel *is*, is a decorator: the same `ISnmpChannel` around another one. This page explains the channel,
the decorator shape, the ordering rule the factory applies, and why resilience is not a decorator.

## Where this sits

```mermaid
flowchart LR
    X["ISnmpExchange (UdpSnmpExchange · ResilientSnmpExchange)"] --> C["SnmpChannel · V3SnmpChannel"]
    C -->|WithMib| M["names on reception (innermost)"]
    M -->|"AddSnmpTarget().AddDecorator()"| D["a device's own decorators"]
    D -->|AddSnmpChannelDecorator| P["global defaults: AsReadOnly · WithinSubtree (outermost)"]
    P --> N["FathomTargetNode"]
```

## The channel

`ISnmpChannel` is `ISnmpQueryable` (reads) and `ISnmpWritable` (`SetAsync`), as every level above it is, with a `Target`:

| Member | What it does |
| --- | --- |
| `Target` | the `SnmpTarget` this channel speaks to: endpoint, version, credential, wire words |
| `GetAsync(objects)` | one sample per object in request order, using as many GET requests as needed |
| `WalkAsync(root)` | GETBULK after GETBULK from `root` (GETNEXT on v1) until the subtree ends; a stream of samples |
| `SetAsync(varbinds)` | one SET; the agent's answers as samples (`SetAsync(handle, value)` is the typed, awaited write over it) |

The engine uses `SnmpChannel` for community messages and `V3SnmpChannel` for USM.
For v3 over TLS or DTLS it pairs `SnmpChannel` with `TsmCodec` and a secure exchange.
The [wire guide](wire-and-protocol.md#4-choose-an-exchange) explains the combinations.

A channel borrows its exchange. Disposing a built-in channel leaves the exchange open for other
channels. Dispose an exchange you create yourself, even when you pass it to an engine. An engine
that creates its own exchange disposes it with the engine. A shared engine also keeps USM peer
state and per-target resilience pipelines across calls.

## The decorator shape

A decorator derives from `SnmpChannelDecorator`, holds an `Inner`, and overrides the verbs it changes. The
base forwards `Target`, `GetAsync`, `WalkAsync`, `SetAsync` and `DisposeAsync`, and exposes the inner
breaker's `Circuit` when there is one, so a decorator that only cares about writes overrides one method:

<!-- snippet: channels-and-decorators-audited -->
```csharp
sealed partial class Audited(ISnmpChannel inner, ILogger logger) : SnmpChannelDecorator(inner)
{
    public override IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
    {
        LogSet(values.Count, Target.Name);
        return base.SetAsync(values, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "SET {Count} on {Target}")]
    private partial void LogSet(int count, string target);
}
```

The SDK ships three, all extension methods. `AsReadOnly` and `WithinSubtree` are on a module client, a branch, a target,
a scope and an environment too, where they hold for everything beneath:

| Decorator | Effect |
| --- | --- |
| `WithMib(mib)` | names every sample on reception; `Object.Name`, `Definition` and typed `SnmpValue` reading come from here |
| `AsReadOnly()` | `SetAsync` throws `SnmpRefusedException`; reads pass through |
| `WithinSubtree(subtrees)` | every verb is confined to the named subtrees; an object outside throws `SnmpRefusedException`, a walk stops at the edge |

A refusal is an exception, not silence, so a caller learns at once that the environment is read-only. The hierarchy
is in [Errors](../reference/errors.md).

## The ordering rule

Decorators wrap in a fixed order, and the factory applies it the same way for every channel:

1. **The MIB is innermost.** The factory follows the current MIB and names incoming samples before
   other decorators see them.
2. **Device decorators wrap the MIB.** Use `AddSnmpTarget(name, …).AddDecorator(…)` for a single device.
3. **Global decorators wrap the device decorators.** Use `AddSnmpChannelDecorator(decorate)` to
   apply one to every channel the factory creates.

Within each group, the first registered decorator receives the request first. Put `AsReadOnly()`
before an audit decorator if the audit should record only writes that pass the guard.

By hand, chaining reads inside-out instead: `channel.WithMib(mib).AsReadOnly()` puts `WithMib` innermost and
`AsReadOnly` outermost.

## The wire's words are not decorators

Retries, the circuit breaker, the deadline, the in-flight cap and the rate are **the target's words**
(`SnmpTarget.Retries`, `Breaker`, `Deadline`, `InFlight`, `Rate`), applied at the exchange beneath the
channel by `ResilientSnmpExchange` and `FathomRateLimits`. They are not decorators for one reason: a retry is
RFC 3413 §3's retransmit, the same bytes with the same request id, and only the exchange has the bytes. A
decorator that retried would mint a new request id and the agent would see two requests.

So the two questions have two homes. *How the wire behaves* is the target, cascading from `Retries`,
`Breaker`, `Deadline`, `InFlight` and `Rate` on the environment down to the scope and the target row, and
settled last by any [policy](../reference/config-file.md#policies) that selects the target. *What the
channel may do* is a decorator. [Resilience](../how-to/resilience.md) shows the first; this page the second.

## Tier decorators

The same shape exists one level up. `WithNames(mib)` and `Logged(logger)` decorate a node, a scope, a target
node, a variable scope or the environment, returning the same interface, so a whole subtree can be logged or
renamed without touching its channels. They compose the same way: the tree is built, then wrapped.

## The agent side follows the same rule

An `ISnmpAgent` answers requests; `VacmAgent` (through `agent.WithVacm(vacm)`) and `SnmpNetworkCommunities`
wrap one the way a channel decorator wraps a channel, and what refuses sits outermost. [Security](security.md)
explains what they refuse.

## Next

- [Composition](composition.md): where decorators are registered.
- [Write safely](../how-to/write-safely.md): read-only and confined environments in practice.
