# Lifetime and thread safety

Which Fathom objects you may share between threads, who disposes each, and what disposing one ends. Every row here
is the "Threads and ownership" paragraph of that type's API documentation, and a test holds each to the code.

## The short version

- **Share everything except a notification receiver's enumeration.** Channels, the engine, the host and the data
  plane are safe to use from any number of threads at once.
- **Who made it disposes it.** What you created (`FathomHost.From`, `engine.CreateChannel`, `factory.Create`) is
  yours to dispose. What a container injected by name is the container's.
- **Disposing an injected object ends nothing.** An injected channel, listener or receiver is a view that follows the
  config, so an `await using` on one is harmless, and it keeps working across a reload.

## By type

| Type | Share between threads | Who disposes it | Disposing it |
| --- | --- | --- | --- |
| `SnmpEngine` | yes; one for the process | whoever created it: you, or the container | closes the sockets and engine cache it made; dispose it after the channels that use it |
| `ISnmpChannel` | yes; each request carries its own request ID | you, if a factory or an engine minted it for you; the container, if it was injected by name | closes nothing shared: the sockets, the v3 engine state and the breaker are the engine's |
| `ISnmpChannelFactory` | yes; one per container | the container | what `Create` returns is yours, and disposing that closes nothing shared |
| A typed client (`IfMib.Client`) | yes; it is a view over a channel | nobody: it is not disposable | |
| `IFathomTargetNode`, a scope, an environment | yes; each is a place in the configured tree, and follows it across a reload | the host or the container | leave them alone: disposing the host ends them |
| `FathomHost` | yes; `Set` and `Reload` are taken one at a time, each in force when its call returns | you, when you opened it; the host, under `builder.AddFathom()` | stops the polls, closes the agents, receivers and sockets, and ends every stream read from it |
| `FathomDataPlane` | yes; each reader has its own bounded buffer, so a slow reader holds back nobody | the host or the container | a reader stops by its cancellation token or by leaving its `await foreach` |
| `ISnmpListener` (a served agent) | it answers requests concurrently, so the agent it hosts is called from several threads | you, if you started it; the container, if injected | yours: closes its socket. Injected: not closed |
| `ISnmpNotificationReceiver` | **one reader at a time**; a second concurrent enumeration is refused. Its counters are safe to read anywhere | you, if you opened it; the container, if injected | yours: closes its socket and ends its reader. Injected: not ended |

### Concurrent host calls

Callers awaiting the same pending `StartAsync` or `StopAsync` see the same outcome. Cancelling a
second caller's wait leaves the original operation running. A stop requested during startup waits
for it, including cleanup if startup fails. Disposing an owned host releases its services even if
stopping fails. If both steps fail, the `AggregateException` contains the stop error first.

### Copying a target

A `SnmpTarget` copies IP endpoints on assignment and retrieval. Use a record copy to change the
destination. A different `EndPoint` clears the old `Resolved` address. Resolve a new hostname
before use. A copy that changes only retry settings keeps its resolution. Tag keys are ordinal,
so `site` and `Site` remain distinct.

## What this means in practice

**Register nothing per request.** The engine, the factory and the host are singletons. In a web application,
inject a device by name into a scoped or transient service freely: the channel behind it is shared and cheap.

**Write your own agent for concurrency.** An `ISnmpAgent` you serve is called from several threads at once, so guard
any state it keeps.

**Give a receiver one consumer.** To feed traps to several parts of an application, read the receiver once and fan
out yourself, with a `Channel<T>` for each consumer.

**Order of disposal by hand.** Channels first, then the engine. With `await using` declarations in one method that
is the order you get, since they dispose in reverse.

**A reload does not invalidate what you hold.** A device, a scope or an environment from the tree, a typed client a device
made, and an injected channel, listener or receiver all follow the new config: the next request goes to the
address it has now. One `await foreach` over an injected receiver reads on across the reload. A target that the new
config no longer declares fails its next request with an `InvalidOperationException` that names it, and is left out
of a read of the scope you hold.

**Disposing ends a request, and says so.** A read or a write still waiting when its host is disposed throws
`ObjectDisposedException`, across a scope too, so an answer you get is never one cut short by your own shutdown.

## Next steps

- [Dependency injection](../reference/dependency-injection.md): what each registration adds.
- [Reliability: what a restart keeps](reliability.md).
- [Composition](composition.md).
