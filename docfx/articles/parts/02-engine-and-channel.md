# 2. An engine and a channel

An `SnmpEngine` is the SNMP entity of RFC 3411: one per process. It owns the sockets, this side's engine ID, what is
known of each v3 peer, and each target's resilience pipeline. A channel is a cheap view minted from it for one target,
so a channel to the same device made twice shares one breaker and one socket set.

## Prerequisites

The [Setup](index.md#setup) devices, and the `target` from [step 1](01-values-and-targets.md#a-target). The code needs
`using Fathom;` and `using Fathom.Snmp;` from `Fathom.Snmp.Core`.

## The smallest read

<!-- snippet: parts-engine -->
```csharp
await using var engine = new SnmpEngine();
await using ISnmpChannel rawChannel = engine.CreateChannel(target);

SnmpVariableSet read = await rawChannel.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"]);
Console.WriteLine(read.Get<string>("1.3.6.1.2.1.1.5.0"));
```

Output:

```text
core-1
```

`CreateChannel` picks the v1, v2c or v3 channel the target asks for. `GetVariablesAsync` packs the requested objects into one or more GETs. A device that does not answer within the target's `Timeout` is asked again `Retries` times, and then
`SnmpUnreachableException` is thrown.

## Read by name

`GetVariablesAsync` can resolve names with the standard MIB on its own. Wrap a channel with
`WithMib` to resolve names on the channel itself, including the `WalkAsync` call below.
Both channels share the same engine.

<!-- snippet: parts-engine-names -->
```csharp
await using ISnmpChannel channel = engine.CreateChannel(target).WithMib(SnmpMib.Default);

SnmpVariableSet named = await channel.GetVariablesAsync(["sysName", "ifNumber"]);
Console.WriteLine($"{named.Get<string>("sysName")} has {named.Get<int>("ifNumber")} interfaces");
```

Output:

```text
core-1 has 2 interfaces
```

## Walk

A walk is a stream: each sample arrives as the device answers, and nothing waits for the end.

<!-- snippet: parts-engine-walk -->
```csharp
await foreach (SnmpVariableSample sample in channel.WalkAsync("ifDescr"))
    Console.WriteLine(sample);
```

Output:

```text
ifDescr.1 = eth0
ifDescr.2 = eth1
```

## Next steps

- [3. Typed clients](03-typed-clients.md): read a module as methods.
- [Walk a subtree and read tables](../how-to/walk-and-tables.md): `GETBULK`, tables as rows.
