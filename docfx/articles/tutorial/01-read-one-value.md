<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# 1. Read one value

One device, one object, one round trip. This step is the wire with nothing above it, so every later step
is this plus one idea.

## Prerequisites

The [Setup](index.md#setup) block: `core1` served on `127.0.0.1:17161`.

## The smallest read

A channel speaks to one target over the exchange, the one socket set every channel shares. Nothing is
registered and nothing is resolved by name yet: the object is its OID.

<!-- snippet: tutorial-read-one-value-smallest-read -->
```csharp
await using var exchange = new UdpSnmpExchange();
var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("127.0.0.1:17161"), Community = "public" };
await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());

SnmpVariableSet read = await channel.ReadAsync(["1.3.6.1.2.1.1.5.0"]);
Console.WriteLine(read.Get<string>("1.3.6.1.2.1.1.5.0"));
```

Output:

```text
core-1
```

`ReadAsync` sends one GET carrying every object asked for and answers with an `SnmpVariableSet`: the
device's variables, keyed by OID, each an `SnmpValue` that `As<T>()` converts. A device that does not
answer within the target's `Timeout` is asked again `Retries` times with the same bytes and the same
request id, as RFC 3413 requires, and then throws `SnmpUnreachableException` — the one thing every caller
filters on.

## The same read, through the container

An application does not build exchanges. `AddFathom()` registers the exchange, the codec, the MIB corpus and
the channel factory; the factory mints a channel over the shared substrate, with the target's resilience
words applied. The container needs `using Microsoft.Extensions.DependencyInjection;`.

<!-- snippet: tutorial-read-one-value-container -->
```csharp
await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();

await using ISnmpChannel channel = factory.Create(target);
Console.WriteLine((await channel.ReadAsync(["1.3.6.1.2.1.1.5.0"])).Get<string>("1.3.6.1.2.1.1.5.0"));
```

Output:

```text
core-1
```

## What a target is

`SnmpTarget` is a value: where and how to reach one device. `EndPoint` may be a literal or a host name (a
`DnsEndPoint`, resolved through discovery before the tree composes); `Version` is v1, v2c or v3; `Community`
is a `ProtectedSecret` that renders as `***`; `User` names a USM user for v3; `Timeout`, `Retries`,
`Deadline`, `Breaker`, `InFlight` and `Rate` are its wire words. Two targets with the same values are the
same target.

## Next steps

[2. Read by name](02-read-by-name.md): the OID above is `sysName.0`, and the corpus knows it.
