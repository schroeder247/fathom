# Test SNMP code

A test needs a device, a clock and a wire it controls. Fathom gives all three without a mock framework, and the
devices are real: an agent Fathom serves on loopback is a real agent; `FakeSnmpAgent` is one your test controls,
records and silences; and `SnmpSimContainer` serves the same variables from snmpsim, an independent implementation, as
the control your test's answers are checked against. `TimeProvider` is the clock, and `ISnmpExchange` is the wire.

## Prerequisites

The Setup block from [Compose a request](compose-a-request.md#prerequisites): `factory`, `mib`, `target`, plus
`using Microsoft.Extensions.Time.Testing;` for `FakeTimeProvider`, `using Microsoft.Extensions.Diagnostics.Metrics.Testing;`
for `MetricCollector<T>`, and `System.Net`, `System.Runtime.CompilerServices`, `System.Diagnostics.Metrics` and
`Microsoft.Extensions.DependencyInjection`.

- For sections 2 and 3, the testing packages in your test project: `Fathom.Snmp.Testing` for `FakeSnmpAgent`, and
  `Fathom.Snmp.Testing.Containers` for `SnmpSimContainer`, which also needs a container engine Testcontainers can reach.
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

## 2. Control the agent

`FakeSnmpAgent` (`Fathom.Snmp.Testing`) answers as the agent or the set it wraps, and records every request it was
asked. Fake in the framework's sense, as `FakeTimeProvider` is: a working agent your test drives and reads back, served
on a real socket.

<!-- snippet: test-snmp-code-fake-agent -->
```csharp
var fake = new FakeSnmpAgent(values);
await using ISnmpListener device = fake.Serve();                       // a real agent, on loopback

await factory.Create(device.Target).ReadAsync(["sysName", "sysUpTime"]);
SnmpMessage asked = fake.Requests[0];                                    // one GetRequest, two varbinds
```

`Requests` is every request in the order it arrived, as the decoded message: its PDU type, its varbinds, its community.
A test that asserts the code under test sends one request rather than two reads it there.

A flaky target is one whose first attempts go unanswered. `Decline(count)` declines the next requests and then answers
again, so the retransmit, the same request sent again, is what gets the answer:

<!-- snippet: test-snmp-code-flaky-target -->
```csharp
fake.Decline(2);                                                         // the next two requests go unanswered
ISnmpChannel channel = factory.Create(device.Target with { Retries = 2 });
string name = (await channel.ReadAsync(["sysName"])).Get<string>("sysName");   // answered on the second retransmit
```

`fake.Silent = true` declines every request until it is set back: a target gone dark, or a wrong community, which on
the wire look the same, as nothing. `fake.Latency` answers late, on the clock the agent was given
(`new FakeSnmpAgent(agent, clock)`), so with a `FakeTimeProvider` the answer arrives when the test advances it.

## 3. Check against the control

A test that passes against Fathom's own agent proves the code under test and Fathom agree. The control proves more:
`SnmpSimContainer` (`Fathom.Snmp.Testing.Containers`) serves the same variables from snmpsim, an independent SNMP agent,
in a container Testcontainers starts, and it is an `ISnmpListener` too, so one test body takes either:

<!-- snippet: test-snmp-code-the-control -->
```csharp
SnmpVariableSet recorded = SnmpRecording.LoadSnmprec("fixtures/edge-1.snmprec", mib);
await using ISnmpListener fathom = recorded.Serve();                     // Fathom's agent, in process
await using SnmpSimContainer control = await SnmpSimContainer.StartAsync(recorded);   // snmpsim's, in a container

foreach (ISnmpListener agent in (ISnmpListener[])[fathom, control])
{
    string name = (await factory.Create(agent.Target).ReadAsync(["sysName"])).Get<string>("sysName");
    // ...the code under test reads agent.Target, and the same assertions hold against both
}
```

The recording is the one section 1 replays: `fathom snapshot` or `Export-SnmpSnapshot` makes one from a real device,
and snmpsim reads the same `.snmprec` format. snmpsim answers v1 and v2c reads, walks and bulk reads, and refuses
writes; `StartAsync(values, community)` serves another community than `public`.

The first start on a machine builds the snmpsim image (`fathom-snmpsim:1.3.0`, from PyPI) and keeps it, so later
starts take seconds. A container belongs to the lab tier of a test suite: Fathom's own run when `FATHOM_LAB=1`, nightly
and before every release, and its control fact reads all 62 objects of the lab's `core-2` from both agents and requires
them to be the same.

## 4. Fake the channel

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

## 5. Control time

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

## 6. Control the wire

`ISnmpExchange` is the socket: bytes in, bytes out. A flaky target on a real socket is a `FakeSnmpAgent` (section 2);
an exchange of your own is for a test with no socket at all, or for what no agent sends. One that stays silent a set
number of times fails the resilience pipeline's attempts without a timeout ever elapsing:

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

## 7. Measure

`MetricCollector<T>` from the framework's metrics testing package reads any instrument the SDK publishes:

<!-- snippet: test-snmp-code-measure -->
```csharp
await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
IMeterFactory meters = provider.GetRequiredService<IMeterFactory>();
using var ticks = new MetricCollector<long>(meters, FathomMetrics.MeterName, "fathom.poll.ticks");
```

`tests/Fathom.Snmp.Core.Tests/MetricsTests.cs` is the whole pattern.

## 8. Use net-snmp as the oracle

The lab facts in `tests/Fathom.Snmp.Integration.Tests` run against net-snmp agents in podman containers: a
served set walked by `snmpwalk`, and a real agent read by Fathom, so the serializer is audited against an
independent implementation rather than against itself. `docker compose --profile lab up -d` then `docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh`
runs them; without the lab they skip.

## The shape of a good Fathom test

- **One device per fact**, served on port 0, disposed with `await using`.
- **Assert on the model**: a sample's `Object.Name` and `Value`, a status record, a collected measurement.
- **No sleeps**: advance a `FakeTimeProvider`, or await the stream.
- **A real agent for the faults**: `FakeSnmpAgent` declines, goes silent and answers late on a real socket; an
  exchange of your own is for bytes no agent sends.
- **The control where the answers matter**: what the code under test reads from Fathom's agent, it reads from
  snmpsim's too.

## Next steps

- [Troubleshoot](troubleshoot.md)
- [Verify a template in Zabbix](verify-in-zabbix.md)
