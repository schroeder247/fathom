<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Test SNMP code

A test needs a device, a clock and a wire it controls. Fathom gives all three without a mock framework: an
agent served on loopback is a real device, `TimeProvider` is the clock, and `ISnmpExchange` is the wire.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `factory`, `mib`, `target`, plus
`using Microsoft.Extensions.Time.Testing;` for `FakeTimeProvider`, `using Microsoft.Extensions.Diagnostics.Metrics.Testing;`
for `MetricCollector<T>`, and `System.Net`, `System.Runtime.CompilerServices`, `System.Diagnostics.Metrics` and
`Microsoft.Extensions.DependencyInjection`.

- **Minimum:** an `SnmpVariableSet`, `values.Serve()` and one channel.
- **Fits into:** a context over several served agents, and the podman lab for an independent
  implementation — see [Verify a template in Zabbix](verify-in-zabbix.md).

## 1. Serve a fixture on loopback

<!-- snippet: test-snmp-code-serve-a-fixture -->
```csharp
SnmpVariableSet values = SnmpVariableSet.From(
    [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("fixture-1"))], mib);
await using ISnmpListener device = values.Serve();                           // loopback, any free port

ISnmpChannel channel = factory.Create(new SnmpTarget { Name = "fixture", EndPoint = device.EndPoint, Community = "public" });
string name = (await channel.ReadAsync(["sysName"])).Get<string>("sysName");
```

`name` is `fixture-1`, and the bytes crossed a real socket, so the codec, the correlation and the timeout
are all under test. A context over a served address is the whole tree under test:

<!-- snippet: test-snmp-code-context-over-a-fixture -->
```csharp
await using FathomContext context = FathomContext.From(new FathomConfiguration()
    .Environment("test", test => test.Target("fixture", $"127.0.0.1:{device.EndPoint.Port}", t => t.WithCommunity("public"))));
```

### Record a real device, and replay it

A served set needs writing by hand; a recording does not. `fathom snapshot 10.0.0.1 --out edge-1.snmprec` (or
`Export-SnmpSnapshot`, or `channel.SnapshotAsync(...)` and `set.SaveSnmprec(path)`) records what a real device
answers in snmpsim's `.snmprec` format, and the recording is served the same way:

<!-- snippet: test-snmp-code-replay-a-recording -->
```csharp
await using ISnmpListener edge = SnmpRecording.LoadSnmprec("fixtures/edge-1.snmprec", mib).Serve();
```

The device's real tables, real vendor objects and real oddities are then a fixture that runs on every push — and
snmpsim's and LibreNMS's recordings (LibreNMS keeps over a thousand) read the same way. `fathom serve edge-1.snmprec`
answers as the device from the command line, for anything that is not a .NET test.

## 2. Fake the channel

A node takes any `ISnmpQueryable`, so a class that yields samples is a device that never touches a socket:

<!-- snippet: test-snmp-code-fake-channel -->
```csharp
private sealed class Wire : ISnmpQueryable
{
    public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (SnmpObjectReference o in objects)
        {
            await Task.Yield();
            yield return new SnmpVariableSample(o, SnmpValue.Integer(1), DateTimeOffset.UnixEpoch);
        }
    }

    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
}
```

A node over it is a target in the tree:

<!-- snippet: test-snmp-code-fake-channel-node -->
```csharp
await using var node = new FathomTargetNode(new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161") }, new Wire());
```

An `SnmpTwin` is the same thing with state: write samples into it and it answers them, as a channel or
served — the [Cookbook](../cookbook.md), recipe 23.

## 3. Control time

Every cadence runs on the `TimeProvider` the node was given. Advance a `FakeTimeProvider` and a tick
happens now:

<!-- snippet: test-snmp-code-control-time -->
```csharp
var clock = new FakeTimeProvider();
await using var node = new FathomTargetNode(target, new Wire(), clock: clock, mib: mib);
await using FathomMonitor monitor = node.Observe(new FathomPollPlan(["sysName"], TimeSpan.FromSeconds(5)));

ValueTask<SnmpVariableSample> next = monitor.FirstAsync();     // attached before the tick: a monitor is hot
clock.Advance(TimeSpan.FromSeconds(5));
SnmpVariableSample first = await next;
```

In a container, register the clock before `AddFathom()`: `services.AddSingleton<TimeProvider>(clock)`. The
retransmit, the breaker's break and the deadline run on the same clock — `tests/Fathom.Snmp.Core.Tests/ResilienceTests.cs`.

## 4. Control the wire

`ISnmpExchange` is the socket: bytes in, bytes out. An exchange that stays silent a set number of times is
a flaky device, and the resilience pipeline is tested against it without a timeout ever elapsing:

<!-- snippet: test-snmp-code-control-the-wire -->
```csharp
private sealed class Silent(int failures) : ISnmpExchange
{
    private int _remaining = failures;

    public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        => Interlocked.Decrement(ref _remaining) >= 0
            ? throw new SnmpUnreachableException($"'{target}' did not answer")
            : ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 0x30, 0x00 });

    public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

Registered before `AddFathom()`, `services.AddSingleton<ISnmpExchange>(new Silent(2))` puts it under every
channel the container mints. `FixedRequestIdSource(first: 1)` numbers requests predictably when a test
asserts on encoded bytes.

## 5. Measure

`MetricCollector<T>` from the framework's metrics testing package reads any instrument the SDK publishes:

<!-- snippet: test-snmp-code-measure -->
```csharp
await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
IMeterFactory meters = provider.GetRequiredService<IMeterFactory>();
using var ticks = new MetricCollector<long>(meters, FathomMetrics.MeterName, "fathom.poll.ticks");
```

`tests/Fathom.Snmp.Core.Tests/MetricsTests.cs` is the whole pattern.

## 6. Use net-snmp as the oracle

The lab facts in `tests/Fathom.Snmp.Integration.Tests` run against net-snmp agents in podman containers: a
served set walked by `snmpwalk`, and a real agent read by Fathom, so the serializer is audited against an
independent implementation rather than against itself. `docker compose --profile lab up -d` then `docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh`
runs them; without the lab they skip.

## The shape of a good Fathom test

- **One device per fact**, served on port 0, disposed with `await using`.
- **Assert on the model**: a sample's `Object.Name` and `Value`, a status record, a collected measurement.
- **No sleeps**: advance a `FakeTimeProvider`, or await the stream.
- **The real socket for the wire, a fake exchange for the faults.**

## Next steps

- [Troubleshoot](troubleshoot.md)
- [Verify a template in Zabbix](verify-in-zabbix.md)
