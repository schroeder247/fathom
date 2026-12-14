<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Extend Fathom

Every layer is an interface resolved at composition. These are the seams, what each is for, and how to
replace one without forking. The rule the SDK follows and asks of you: if .NET already provides the
mechanism, use it — an extension is a minimal adapter over a built-in interface, not a private framework.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `context`, `channel`, `mib`, plus a
`services` collection and `using Microsoft.Extensions.DependencyInjection.Extensions;` for `Replace`.

- **Minimum:** a service registered before `AddFathom()` — one interface, one registration.
- **Fits into:** the whole container: every channel, receiver, agent and node the factories mint sees the
  replacement — see [Composition](../concepts/composition.md).

| Seam | Replace it to | Default |
| --- | --- | --- |
| `ISnmpExchange` | change the substrate: a tunnel, a capture, a test double | `UdpSnmpExchange` over `SnmpSocketSet` |
| `ISnmpCodec` | change the encoding path | `BerSnmpCodec` |
| `ISnmpChannel` | wrap every channel: `AddSnmpChannelDecorator` | the factory's channel; `V3SnmpChannel` for v3 |
| `ISnmpQueryable` | stand in for a device under a node: a twin, a fake | the channel |
| `ISnmpAgent` | serve something that is not an `SnmpVariableSet` | `SnmpAgent` |
| `SnmpMib` | add or replace the corpus: `AddSnmpMib(mib => ...)` | the embedded standard modules |
| `IUsmUserStore` | source v3 credentials | inline, the configuration, a directory, a keyring |
| `IFathomSampleSink` | keep samples somewhere else | a twin; `FathomSampleStore` |
| `IRequestIdSource` / `ISaltSource` | determinism in tests, capture-friendly numbering | random |
| `TimeProvider` | virtual time | `TimeProvider.System` |
| `ISnmpTemplateExporter` | a new export format | Zabbix, Prometheus |

`AddFathom` registers with `TryAdd`, so a service you register before it wins.

## 1. Wrap the wire

`ISnmpExchange` is bytes in, bytes out: `ExchangeAsync` for a request that expects a reply, `SendAsync` for
a datagram that does not. Decorate rather than rebuild, so a replacement someone else registered is wrapped
and not obliterated.

<!-- snippet: extend-fathom-capturing-exchange -->
```csharp
public sealed class Capturing(ISnmpExchange inner) : ISnmpExchange
{
    public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"{request.Length} bytes to {target}, request-id {requestId}");
        return await inner.ExchangeAsync(request, requestId, target, timeout, cancellationToken);
    }

    public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => inner.SendAsync(datagram, target, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
```

Registered before `AddFathom()`, it is the exchange every channel the container mints speaks through:

<!-- snippet: extend-fathom-register-exchange -->
```csharp
services.AddSingleton<ISnmpExchange>(_ => new Capturing(new UdpSnmpExchange()));
services.AddFathom();
```

Output:

```text
43 bytes to 10.0.0.1:161, request-id 1868261965
```

The resilience pipeline sits above the exchange and below the channel, so a wrapped exchange sees every
retransmit as its own call — see [Add resilience](resilience.md).

## 2. Add to the corpus

`SnmpMib` is immutable and composes: `With(nodes)` is a corpus with more in it, and `AddSnmpMib` takes the
function that builds the container's one.

<!-- snippet: extend-fathom-add-to-corpus -->
```csharp
services.AddSnmpMib(mib => mib.With(MibDirectoryLoader.Load("./vendor-mibs", mib)));
```

A function is code; a directory is configuration. `AddMibDirectory(path)` writes the configuration's `Mibs:`
section, the same words a file says, and the corpus follows the directory — a module written there re-imports it:

# [C#](#tab/csharp)

<!-- snippet: extend-fathom-mib-directory -->
```csharp
services.AddMibDirectory("./vendor-mibs");
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: extend-fathom-mib-directory -->
```yaml
Fathom:
  Mibs:
    Directories: [ ./vendor-mibs ]
```

---

`AddMibModuleFile(path)` and `AddMibModule(name, text)` are the same registration for the other two shapes a
module arrives in — see [Use and author typed MIBs](typed-mibs.md#5-import-vendor-mib-text).

## 3. Keep samples somewhere else

`IFathomSampleSink` is one method, `WriteAsync(sample)`, and `FathomSinks.WriteAsync(sink, stream)` feeds it a
whole stream:

<!-- snippet: extend-fathom-console-sink -->
```csharp
public sealed class ConsoleSink : IFathomSampleSink
{
    public ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"{sample.At:HH:mm:ss} {sample.Target} {sample}");
        return ValueTask.CompletedTask;
    }
}
```

Inside a `BackgroundService`, its `ExecuteAsync(stoppingToken)` feeds it the plane until the host stops:

<!-- snippet: extend-fathom-feed-sink -->
```csharp
await new ConsoleSink().WriteAsync(context.Plane!, stoppingToken);
```

The [durable store](durability.md) is the same verb over a database.

## 4. Add an export format

`ISnmpTemplateExporter` self-describes (`Format`, `FileExtension`) and exports a variable set; the CLI's
`--format` and the shell's `-Format` address the built-in two by name.

```csharp
public sealed class DatadogProfileExporter(string name) : ISnmpTemplateExporter
{
    public string Format => "datadog";
    public string FileExtension => ".yaml";
    public string Export(SnmpVariableSet data, SnmpMib mib) => ...;
}
```

Whatever the format, it exports what a channel reads:

<!-- snippet: extend-fathom-export -->
```csharp
string profile = new DatadogProfileExporter("core-1").Export(await channel.SnapshotAsync("1.3.6.1.2.1"), mib);
```

An exporter covers a walked device (what the device implements) and a schema alone (`mib.Subtree("ifMIB")`
for everything the MIB defines before any device is reachable) without knowing which it was handed. The
Zabbix exporter also exports an `FathomPollPlan`, with its interval — see
[Verify a template in Zabbix](verify-in-zabbix.md).

## 5. Serve from your own source

Implement `ISnmpAgent` and register it with `AddSnmpAgent("name", provider => new MyAgent(...))` — see
[Serve an agent](serve-an-agent.md#4-serve-from-the-configuration). A user store is one method — see
[Manage credentials at scale](credentials-at-scale.md#4-write-your-own-store).

## 6. Build a graph of your own

There is no pipeline package. The plane is an `IAsyncEnumerable<SnmpVariableSample>`, and a topology of
your own is `System.Threading.Channels` or TPL Dataflow with the plane at its head — see
[Build a pipeline over the plane](dataflow.md).

## If you are contributing

[Design conventions](../reference/conventions.md) is the binding contract. The short version:

1. Investigate the built-in first; hand-rolling is the last resort.
2. Design around the protocol, express it in the most native C#.
3. Decorators over interfaces plus fluent extensions, not pipeline frameworks.
4. Everything DI-composable, `Add{Feature}` in the library's own root namespace.
5. Handlers live on the channel; reactions are async LINQ over the stream above.
6. Names come from the RFCs, then C# conventions on top.
7. Selection over data is LINQ; strategy the engine implements is a closed policy type.

## Next steps

- [Write handlers and decorators](handlers-and-decorators.md)
- [Test SNMP code](test-snmp-code.md)
- [Architecture](../reference/architecture.md)
