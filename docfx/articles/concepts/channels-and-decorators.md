<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Channels and decorators

A channel is one device on the wire. Everything that changes what a channel does, without changing what a
channel *is*, is a decorator: the same `ISnmpChannel` around another one. This page explains the channel,
the decorator shape, the ordering rule the factory applies, and why resilience is not a decorator.

## Where this sits

```mermaid
flowchart LR
    X["ISnmpExchange (UdpSnmpExchange · ResilientSnmpExchange)"] --> C["SnmpChannel · V3SnmpChannel"]
    C -->|WithMib| M["names on reception"]
    M -->|AddSnmpChannelDecorator| D["AsReadOnly · WithinSubtree · yours"]
    D -->|profile Decorators| P["the channel a caller holds"]
    P --> N["FathomTargetNode"]
```

## The channel

`ISnmpChannel` is `ISnmpQueryable` plus `SetAsync`, with a `Target`:

| Member | What it does |
| --- | --- |
| `Target` | the `SnmpTarget` this channel speaks to: endpoint, version, credential, wire words |
| `GetAsync(objects)` | one GET for all objects; a stream of `SnmpVariableSample`, one per object |
| `WalkAsync(root)` | GETBULK after GETBULK from `root` (GETNEXT on v1) until the subtree ends; a stream of samples |
| `SetAsync(varbinds)` | one SET; the agent's answers as samples (`SetValueAsync(handle, value)` is the typed, awaited write over it) |

Two implementations exist: `SnmpChannel` for v1 and v2c, `V3SnmpChannel` for USM. Both sit on an
`ISnmpExchange`, the request-reply substrate, and an `ISnmpCodec`. Which one a target gets is decided by
`SnmpTarget.Version` in `ISnmpChannelFactory.Create(target)`; by hand you construct the one you mean.

A channel is stateless between calls except for the socket beneath it. Disposing a channel the factory made
does not close the shared exchange; disposing one you built over your own `UdpSnmpExchange` does.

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

The SDK ships three, all extension methods on `ISnmpChannel`:

| Decorator | Effect |
| --- | --- |
| `WithMib(mib)` | names every sample on reception; `Object.Name`, `Definition` and typed `SnmpValue` reading come from here |
| `AsReadOnly()` | `SetAsync` throws `SnmpRefusedException`; reads pass through |
| `WithinSubtree(subtrees)` | every verb is confined to the named subtrees; an object outside throws `SnmpRefusedException`, a walk stops at the edge |

A refusal is an exception, not silence, so a caller learns at once that the environment is read-only. The hierarchy
is in [Errors](../reference/errors.md).

## The ordering rule

Decorators wrap in a fixed order, and the factory applies it the same way for every channel:

1. **The MIB is innermost.** `WithMib` runs first so that every decorator above it sees named samples: a
   logger logs `ifInOctets.3`, not an OID; `WithinSubtree("interfaces")` compares positions the MIB resolved.
2. **Configuration-level decorators next**, in registration order: each `AddSnmpChannelDecorator(decorate)` wraps
   what the previous one returned. The last registered is outermost.
3. **Profile decorators last.** A `Channels:` profile's own decorators wrap the configuration-level ones, so a
   read-only environment can still have one profile that writes, or the reverse.

The rule to remember: **what refuses should be outermost**; a refused SET must never reach a logger that
would record it as sent. Register `AsReadOnly()` after the audit decorator, and it is.

By hand the order is the order you write: `channel.WithMib(mib).AsReadOnly()` is read-only over names.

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
