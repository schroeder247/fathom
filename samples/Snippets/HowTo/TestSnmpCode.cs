// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.Metrics;
using System.Net;
using System.Runtime.CompilerServices;
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Snippets.HowTo;

// docfx/articles/how-to/test-snmp-code.md: a device, a clock and a wire a test controls.
internal static class TestSnmpCode
{
    public static async Task<string> ServeAFixtureAsync(ISnmpChannelFactory factory, SnmpMib mib)
    {
        #region test-snmp-code-serve-a-fixture
        SnmpVariableSet values = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("fixture-1"))], mib);
        await using ISnmpListener device = values.Serve();                           // loopback, any free port

        ISnmpChannel channel = factory.Create(new SnmpTarget { Name = "fixture", EndPoint = device.EndPoint, Community = "public" });
        string name = (await channel.ReadAsync(["sysName"])).Get<string>("sysName");
        #endregion
        return name;
    }

    public static async Task ContextOverAFixtureAsync(ISnmpListener device)
    {
        #region test-snmp-code-context-over-a-fixture
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("test", test => test.Target("fixture", $"127.0.0.1:{device.EndPoint.Port}", t => t.WithCommunity("public"))));
        #endregion
    }

    public static async Task ReplayARecordingAsync(SnmpMib mib)
    {
        #region test-snmp-code-replay-a-recording
        await using ISnmpListener edge = SnmpRecording.LoadSnmprec("fixtures/edge-1.snmprec", mib).Serve();
        #endregion
    }

    public static async Task<SnmpMessage> ControlTheAgentAsync(ISnmpChannelFactory factory, SnmpVariableSet values)
    {
        #region test-snmp-code-fake-agent
        var fake = new FakeSnmpAgent(values);
        await using ISnmpListener device = fake.Serve();                       // a real agent, on loopback

        await factory.Create(device.Target).ReadAsync(["sysName", "sysUpTime"]);
        SnmpMessage asked = fake.Requests[0];                                    // one GetRequest, two varbinds
        #endregion
        return asked;
    }

    public static async Task<string> AFlakyTargetAsync(ISnmpChannelFactory factory, FakeSnmpAgent fake, ISnmpListener device)
    {
        #region test-snmp-code-flaky-target
        fake.Decline(2);                                                         // the next two requests go unanswered
        ISnmpChannel channel = factory.Create(device.Target with { Retries = 2 });
        string name = (await channel.ReadAsync(["sysName"])).Get<string>("sysName");   // answered on the second retransmit
        #endregion
        return name;
    }

    public static async Task CheckAgainstTheControlAsync(ISnmpChannelFactory factory, SnmpMib mib)
    {
        #region test-snmp-code-the-control
        SnmpVariableSet recorded = SnmpRecording.LoadSnmprec("fixtures/edge-1.snmprec", mib);
        await using ISnmpListener fathom = recorded.Serve();                     // Fathom's agent, in process
        await using SnmpSimContainer control = await SnmpSimContainer.StartAsync(recorded);   // snmpsim's, in a container

        foreach (ISnmpListener agent in (ISnmpListener[])[fathom, control])
        {
            string name = (await factory.Create(agent.Target).ReadAsync(["sysName"])).Get<string>("sysName");
            // ...the code under test reads agent.Target, and the same assertions hold against both
        }
        #endregion
    }

    #region test-snmp-code-fake-channel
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
    #endregion

    public static async Task FakeChannelNodeAsync()
    {
        #region test-snmp-code-fake-channel-node
        await using var node = new FathomTargetNode(new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161") }, new Wire());
        #endregion
    }

    public static async Task<SnmpVariableSample> ControlTimeAsync(SnmpTarget target, SnmpMib mib)
    {
        #region test-snmp-code-control-time
        var clock = new FakeTimeProvider();
        await using var node = new FathomTargetNode(target, new Wire(), clock: clock, mib: mib);
        await using FathomMonitor monitor = node.Observe(new FathomPollPlan(["sysName"], TimeSpan.FromSeconds(5)));

        ValueTask<SnmpVariableSample> next = monitor.FirstAsync();     // attached before the tick: a monitor is hot
        clock.Advance(TimeSpan.FromSeconds(5));
        SnmpVariableSample first = await next;
        #endregion
        return first;
    }

    #region test-snmp-code-control-the-wire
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
    #endregion

    // The page's prose: registered before AddFathom(), the exchange is under every channel the container mints.
    public static IServiceCollection RegisterTheWire(IServiceCollection services)
        => services.AddSingleton<ISnmpExchange>(_ => new Silent(2)).AddFathom();

    public static async Task MeasureAsync()
    {
        #region test-snmp-code-measure
        await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
        IMeterFactory meters = provider.GetRequiredService<IMeterFactory>();
        using var ticks = new MetricCollector<long>(meters, FathomMetrics.MeterName, "fathom.poll.ticks");
        #endregion
    }
}
