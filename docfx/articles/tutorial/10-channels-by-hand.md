# 10. Channels by hand

Everything so far went through the host, and the host built the pieces underneath for you. This step builds
them by hand: an exchange, a target, a channel, and an object named by its OID. You need this layer when you write a
decorator, test against a fake, extend Fathom, or want one channel with nothing else. Most programs never do.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines: `core-1` served on `127.0.0.1:17161`. The container needs one more
line at the top:

<!-- snippet: tutorial-channels-by-hand-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
```

## The smallest read

A channel speaks to one target over the exchange, the one socket set every channel shares. Nothing is
registered and nothing is resolved by name yet: the object is its OID. Outside tests or custom exchanges, `SnmpEngine`
([step 2 of Build with the parts](../parts/02-engine-and-channel.md)) bundles the exchange, codec, v3 peer state, and
resilience pipelines for you.

<!-- snippet: tutorial-channels-by-hand-smallest-read -->
```csharp
await using var exchange = new UdpSnmpExchange();
var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("127.0.0.1:17161"), Community = "public" };
await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());

SnmpVariableSet read = await channel.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"]);
Console.WriteLine(read.Get<string>("1.3.6.1.2.1.1.5.0"));
```

Output:

```text
core-1
```

`GetVariablesAsync` sends one GET carrying every object asked for and answers with an `SnmpVariableSet`: the
device's variables, keyed by OID, each an `SnmpValue` that `As<T>()` converts. A device that does not
answer within the target's `Timeout` is asked again `Retries` times with the same bytes and the same
request id, as RFC 3413 requires, and then throws `SnmpUnreachableException` — the one thing every caller
filters on.

## The same read, through the container

An application does not build exchanges: this is what `FathomHost` does for you, and `fathom.Channels` is the
same factory. `AddSnmp()`, which `AddFathom()` includes, registers one `SnmpEngine` (the sockets, the engine ID, the
v3 peers), the MIB corpus and the channel factory; the factory mints a channel from the engine, with the target's
resilience applied.

<!-- snippet: tutorial-channels-by-hand-container -->
```csharp
await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();

await using ISnmpChannel minted = factory.Create(target);
Console.WriteLine((await minted.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"])).Get<string>("1.3.6.1.2.1.1.5.0"));
```

Output:

```text
core-1
```

## What a target is

`SnmpTarget` is a value: where and how to reach one device. `EndPoint` may be a literal or a host name (a
`DnsEndPoint`, resolved through discovery before the tree composes); `Version` is v1, v2c or v3; `Community`
is a `ProtectedSecret` that renders as `***`; `User` names a USM user for v3; `Timeout` and `Retries` are its wire
words (RFC 3413). Deadline, breaker, in-flight and rate limits are resilience, which the config sets per
target and the engine applies. Two targets with the same values are the same target.

## Read by name

A channel the factory minted carries the container's corpus, so `GetVariablesAsync` takes names, as a node of the tree does:

<!-- snippet: tutorial-channels-by-hand-names -->
```csharp
SnmpVariableSet system = await minted.GetVariablesAsync(["sysName", "sysUpTime"]);
Console.WriteLine($"{system.Get<string>("sysName")} up {system.Get<TimeSpan>("sysUpTime")}");
```

Output:

```text
core-1 up 00:20:34.5600000
```

## Next steps

- [Tutorial: build with the parts](../parts/index.md): the same layer climbed from the bottom, an engine to a tree.
- [Components](../concepts/components.md): every piece used alone at its smallest, then composed.
- [Write handlers and decorators](../how-to/handlers-and-decorators.md): change what every channel does.
- [Test SNMP code](../how-to/test-snmp-code.md): a fake in place of the wire.
