// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Where the data goes is the plan's word.</b> A sink kind is registered in code, the way a logging
/// provider is; the configuration names it, filters it, and gives it its words; the host feeds it from the plane
/// from the start. The plane never knows which sinks there are.
/// </summary>
public sealed class SinkTests
{
    /// <summary>A sink of a registered kind, named in the configuration, is fed the samples its Where admits and no others.</summary>
    [Fact]
    public async Task A_declared_sink_is_fed_from_the_plane_through_its_where()
    {
        var clock = new FakeTimeProvider();
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1", SysUpTime = TimeSpan.FromMinutes(3), SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10") }).Serve();
        FakeLogCollector? log = null;
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithObjects("sysUpTime.0").WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("system", w => w.WithSinks("names"))
                .Sink("names", s => s.WithKind("log").Where("Object.Name == \"sysName.0\"").WithSetting("Level", "Warning")),
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddFakeLogging();
            });
        log = context.Services.GetRequiredService<FakeLogCollector>();
        await context.StartAsync();

        for (int i = 0; i < 300 && (context.Plane?.Readers ?? 0) < 1; i++) await Task.Delay(10);
        clock.Advance(TimeSpan.FromSeconds(10));
        for (int i = 0; i < 300 && !log.GetSnapshot().Any(r => r.Id.Id == 1023); i++) await Task.Delay(10);

        FakeLogRecord fed = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1023);          // sysName, not sysUpTime: the Where held
        Assert.Equal(LogLevel.Warning, fed.Level);
        Assert.Equal("Fathom.Rules.names", fed.Category);
        Assert.Contains(fed.StructuredState!, pair => pair.Key == "ObjectName" && pair.Value == "sysName.0");
        Assert.Contains(fed.StructuredState!, pair => pair.Key == "Target" && pair.Value == "core-1");
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1025 && r.Message.Contains("'names' (log)", StringComparison.Ordinal));
    }

    /// <summary>A kind the host did not register is a startup failure naming the key, not a sink that silently takes nothing.</summary>
    [Fact]
    public async Task A_kind_nobody_registered_is_refused_by_name_at_start()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Environment("lab", e => e.Variable("sysName.0"))
            .Watch("system", w => w.WithSinks("history"))
            .Sink("history", s => s.WithKind("warehouse")));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => context.StartAsync());

        Assert.Contains("Fathom:Sinks:history:Kind", refused.Message, StringComparison.Ordinal);
        Assert.Contains("log", refused.Message, StringComparison.Ordinal);                     // what is registered, for the reader
    }

    /// <summary>A Where that is not a predicate is refused where it is written, before anything starts.</summary>
    [Fact]
    public void A_where_that_does_not_parse_is_refused_by_name()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Sink("odd", s => s.WithKind("log").Where("Nonsense..."))));

        Assert.Contains("Fathom:Sinks:odd:Where", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A sink of your own: a class with a kind, built by the container with its name and options.</summary>
    [Fact]
    public async Task A_sink_of_your_own_is_a_class_with_a_kind()
    {
        var clock = new FakeTimeProvider();
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("system", w => w.WithSinks("mine"))
                .Sink("mine", s => s.WithKind("counting").WithSetting("Tag", "x")),
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<Counter>();
                services.AddFathomSink<CountingSink>();
            });
        await context.StartAsync();
        Counter counter = context.Services.GetRequiredService<Counter>();

        for (int i = 0; i < 300 && (context.Plane?.Readers ?? 0) < 1; i++) await Task.Delay(10);
        clock.Advance(TimeSpan.FromSeconds(10));
        for (int i = 0; i < 300 && counter.Seen == 0; i++) await Task.Delay(10);

        Assert.Equal(1, counter.Seen);
        Assert.Equal("mine:x", counter.Name);
    }

    private const int Cells = 3_000;                                              // what one table of a large switch is, in one tick

    /// <summary>One device that answers <see cref="Cells"/> of <c>ifTable</c> in one tick, feeding a sink that is busy until it is let go.</summary>
    private static FathomContext Busy(ISnmpListener agent, FakeTimeProvider clock, Gate gate, Func<FathomSinkOptions, FathomSinkOptions>? more = null) => FathomContext.From(
        new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
            .Environment("lab", e => e.Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(10))))
            .Watch("system", w => w.WithSinks("busy"))
            .Sink("busy", s => (more ?? (sink => sink))(s.WithKind("busy"))),
        services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddFathomSink((_, _, _) => new BusySink(gate));
        });

    private static ISnmpListener Switch() => SnmpVariableSet.From(
        from column in (int[])[1, 4, 7]                                           // ifIndex, ifMtu, ifAdminStatus
        from port in Enumerable.Range(1, Cells / 3)
        select new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.{column}.{port}"), SnmpValue.Integer(column == 1 ? port : 1))).Serve();

    /// <summary>The tick is polled whole while the sink holds its first sample: every one of the rest waits for it.</summary>
    private static async Task PolledAsync(FathomContext context, FakeTimeProvider clock, Gate gate)
    {
        await context.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(await Eventually.TrueAsync(() => context.Plane?.Readers >= 1));
        clock.Advance(TimeSpan.FromSeconds(10));
        await gate.Holding.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(await Eventually.TrueAsync(() => context.Plane!.Status.Ticks >= 1));
    }

    /// <summary>
    /// <b>One tick of a large device reaches the sink whole.</b> The history of a 200-port switch lost 60% of its samples,
    /// because the buffer in front of every sink held 1,024 and one of its tables is four times that (beta round 3).
    /// </summary>
    [Fact]
    public async Task A_busy_sink_loses_nothing_of_a_large_devices_tick()
    {
        var clock = new FakeTimeProvider();
        var gate = new Gate();
        await using ISnmpListener agent = Switch();
        await using FathomContext context = Busy(agent, clock, gate);
        await PolledAsync(context, clock, gate);

        gate.Open();

        Assert.True(await Eventually.TrueAsync(() => gate.Seen == Cells), $"the sink saw {gate.Seen} of {Cells}");
        Assert.Equal(0, context.Plane!.DroppedCount);
    }

    /// <summary>What was polled before the host stopped is written before it has stopped, though the sink had not come to it yet.</summary>
    [Fact]
    public async Task Stopping_the_host_writes_what_was_waiting_for_the_sink()
    {
        var clock = new FakeTimeProvider();
        var gate = new Gate();
        await using ISnmpListener agent = Switch();
        await using FathomContext context = Busy(agent, clock, gate);
        await PolledAsync(context, clock, gate);

        Task stopping = context.StopAsync(TestContext.Current.CancellationToken);
        gate.Open();
        await stopping;

        Assert.Equal(Cells, gate.Seen);
    }

    /// <summary>A sink that never comes back holds a stop for the host's patience and no longer, a changed configuration's old sink included.</summary>
    [Fact]
    public async Task A_sink_that_never_comes_back_is_left_when_the_hosts_patience_runs_out()
    {
        var clock = new FakeTimeProvider();
        var gate = new Gate();
        await using ISnmpListener agent = Switch();
        await using FathomContext context = Busy(agent, clock, gate);
        await PolledAsync(context, clock, gate);
        context.Set("Sinks:busy:Buffer", 5_000);                                  // the sinks are fed again; the old one is still held
        using var patience = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await context.StopAsync(patience.Token).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal(0, gate.Seen);
        gate.Open();
    }

    /// <summary>A sink's <c>Buffer</c> is how many may wait for it; past that the oldest give way, and are counted.</summary>
    [Fact]
    public async Task A_sinks_buffer_is_the_configurations_word()
    {
        var clock = new FakeTimeProvider();
        var gate = new Gate();
        await using ISnmpListener agent = Switch();
        await using FathomContext context = Busy(agent, clock, gate, sink => sink.WithBuffer(100));
        await PolledAsync(context, clock, gate);

        gate.Open();

        Assert.True(await Eventually.TrueAsync(() => gate.Seen + context.Plane!.DroppedCount == Cells), $"saw {gate.Seen}, dropped {context.Plane!.DroppedCount}");
        Assert.InRange(gate.Seen, 100, Cells - 1);
    }

    private sealed class Gate
    {
        private readonly TaskCompletionSource _holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _seen;

        public Task Holding => _holding.Task;

        public int Seen => Volatile.Read(ref _seen);

        public void Open() => _open.TrySetResult();

        public async Task TakeAsync()
        {
            _holding.TrySetResult();
            await _open.Task;
            Interlocked.Increment(ref _seen);
        }
    }

    private sealed class BusySink(Gate gate) : IFathomSink, IFathomSinkKind
    {
        public static string Kind => "busy";

        public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
        {
            await foreach (SnmpVariableSample _ in samples.WithCancellation(cancellationToken)) await gate.TakeAsync();
        }
    }

    /// <summary>What each sink was handed, and a sink that ended in failure with why, are on the host's meter by the sink's name.</summary>
    [Fact]
    public async Task A_sinks_samples_and_its_failure_are_counted_by_its_name()
    {
        var clock = new FakeTimeProvider();
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("system", w => w.WithSinks("full"))
                .Sink("full", s => s.WithKind("failing")),
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddFathomSink((_, _, _) => new FailingSink());
            });
        System.Diagnostics.Metrics.IMeterFactory meters = context.Services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>();
        using var samples = new MetricCollector<long>(meters, FathomEnvironmentMetrics.MeterName, FathomTelemetryNames.SinkSamples);
        using var failures = new MetricCollector<long>(meters, FathomEnvironmentMetrics.MeterName, FathomTelemetryNames.SinkFailures);
        await context.StartAsync();

        for (int i = 0; i < 300 && (context.Plane?.Readers ?? 0) < 1; i++) await Task.Delay(10);
        clock.Advance(TimeSpan.FromSeconds(10));
        await failures.WaitForMeasurementsAsync(1, TimeSpan.FromSeconds(10));

        Assert.Equal("full", Assert.Single(samples.GetMeasurementSnapshot()).Tags[FathomTelemetryNames.TagSink]);
        CollectedMeasurement<long> failed = Assert.Single(failures.GetMeasurementSnapshot());
        Assert.Equal("full", failed.Tags[FathomTelemetryNames.TagSink]);
        Assert.Equal("System.IO.IOException", failed.Tags[FathomTelemetryNames.TagErrorType]);
    }

    private sealed class FailingSink : IFathomSink, IFathomSinkKind
    {
        public static string Kind => "failing";

        public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
        {
            await foreach (SnmpVariableSample _ in samples.WithCancellation(cancellationToken)) throw new IOException("the disk is full");
        }
    }

    private sealed class Counter
    {
        public int Seen;
        public string? Name;
    }

    private sealed class CountingSink(string name, FathomSinkOptions options, Counter counter) : IFathomSink, IFathomSinkKind
    {
        public static string Kind => "counting";

        public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
        {
            counter.Name = $"{name}:{options.Settings["Tag"]}";
            await foreach (SnmpVariableSample _ in samples.WithCancellation(cancellationToken)) Interlocked.Increment(ref counter.Seen);
        }
    }
}
