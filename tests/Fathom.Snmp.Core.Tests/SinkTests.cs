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
