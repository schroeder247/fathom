# 3. Typed clients

A MIB module compiles to a client, as a gRPC service compiles to its client: the module's objects become methods,
its tables become dictionaries of typed rows. A client is a view over a channel you already have. It owns nothing
and is not disposable, so make as many as you like, and dispose the channel when you are done with it.

## Prerequisites

The `channel` from [step 2](02-engine-and-channel.md#read-by-name) (any channel works; `WithMib` is not required for
compiled methods, though it names the untyped walk below). The code needs `using Fathom;` and `using Fathom.Mibs;`: the
standard modules ship compiled in `Fathom.Snmp.Core`.

## A module as methods

<!-- snippet: parts-client -->
```csharp
var system = new SnmpV2Mib.Client(channel);
var interfaces = new IfMib.Client(channel);

Console.WriteLine(await system.GetSysNameAsync());
foreach ((int index, IfMib.IfEntry row) in await interfaces.GetIfTableAsync())
    Console.WriteLine($"{index}: {row.IfDescr} {row.IfOperStatus}");
```

Output:

```text
core-1
1: eth0 Up
2: eth1 Up
```

`GetIfTableAsync` walks `ifTable` and answers its rows keyed by `ifIndex`, each an `IfMib.IfEntry` with typed columns.
Two clients over one channel share it: neither opens anything of its own.

## What the module does not know

A client reads the way a channel does, so an object no compiled module defines is still one call away, named as far
as the MIB knows. The rest of the channel, a `SET` or the target, is on `client.Channel`.

<!-- snippet: parts-client-untyped -->
```csharp
await foreach (SnmpVariableSample sample in interfaces.WalkAsync("1.3.6.1.4.1.99999"))
    Console.WriteLine(sample);
```

Output:

```text
enterprises.99999.7.2.1.3.1.1 = 4200
enterprises.99999.7.2.1.3.1.2 = 3900
```

## Next steps

- [4. Decorators](04-decorators.md): change what a channel does.
- [MIBs as types](../reference/mibs-as-types.md): compile your own vendor MIB into a client.
