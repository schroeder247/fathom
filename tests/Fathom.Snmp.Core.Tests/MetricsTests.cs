// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.Metrics;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What the SDK measures</b>, collected the framework's way: a meter from the container's factory, a
/// collector on one instrument, measurements tagged by the tree's own names.
/// </summary>
public sealed class MetricsTests
{
    private sealed class Wire : ISnmpQueryable
    {
        public bool Silent { get; init; }

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            if (Silent) throw new SnmpUnreachableException("silent");
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.Integer(1), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    /// <summary>
    /// A poll's duration is bucketed for what a poll takes, milliseconds on a LAN to seconds through a timeout, and the
    /// meter says which release it is. The default boundaries are for request latencies in milliseconds, and put
    /// every poll measured in seconds in the first bucket or two.
    /// </summary>
    [Fact]
    public async Task A_polls_duration_is_bucketed_for_polls_and_the_meter_is_versioned()
    {
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meters = services.GetRequiredService<IMeterFactory>();
        Instrument? duration = null;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (instrument is { Name: "fathom.poll.duration", Meter.Name: FathomEnvironmentMetrics.MeterName }) duration = instrument;
            },
        };
        listener.Start();

        _ = new FathomEnvironmentMetrics(meters);

        Histogram<double> histogram = Assert.IsType<Histogram<double>>(duration);
        Assert.Equal(0.001, histogram.Advice!.HistogramBucketBoundaries![0]);
        Assert.Equal(30, histogram.Advice.HistogramBucketBoundaries[^1]);
        Assert.False(string.IsNullOrEmpty(histogram.Meter.Version));
    }

    /// <summary>
    /// <b>A tick is one measurement, answered or failed</b>, so the histogram's count is the ticks taken and its
    /// <c>error.type</c> says how many failed and why. The device is named only when <c>Telemetry:PerDevice</c> asks: a
    /// series per device is more than a large estate's exporter keeps.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_tick_is_one_duration_and_names_its_device_only_when_asked(bool perDevice, bool silent)
    {
        var clock = new FakeTimeProvider();
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meters = services.GetRequiredService<IMeterFactory>();
        using var duration = new MetricCollector<double>(meters, FathomEnvironmentMetrics.MeterName, FathomTelemetryNames.PollDuration);
        var target = new SnmpTarget { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) };
        await using var node = new FathomTargetNode(target, new Wire { Silent = silent }, clock: clock, metrics: new FathomEnvironmentMetrics(meters) { PerDevice = perDevice });
        await using FathomMonitor monitor = node.Observe(new FathomPollPlan(["1.3.6.1.2.1.1.5.0"], TimeSpan.FromSeconds(5)));

        clock.Advance(TimeSpan.FromSeconds(5));
        await duration.WaitForMeasurementsAsync(1, TimeSpan.FromSeconds(10));

        CollectedMeasurement<double> tick = Assert.Single(duration.GetMeasurementSnapshot());
        Assert.Equal(perDevice ? "core-1" : null, tick.Tags.GetValueOrDefault(FathomTelemetryNames.TagNode));
        Assert.Equal(silent ? FathomErrorType.Timeout : null, tick.Tags.GetValueOrDefault(FathomTelemetryNames.TagErrorType));
    }

    /// <summary>The word is the configuration's, and a tree already composed takes it when it changes.</summary>
    [Fact]
    public async Task The_configuration_says_whether_metrics_name_each_device_and_a_running_tree_follows()
    {
        await using ServiceProvider services = new ServiceCollection()
            .AddFathom(graph => graph.WithTelemetry(telemetry => telemetry.PerDevice = true).Environment("lab", lab => lab.Target("core-1", "10.0.0.1")))
            .BuildServiceProvider();
        FathomEnvironments root = services.GetRequiredService<FathomEnvironments>();
        FathomEnvironmentMetrics metrics = services.GetRequiredService<FathomEnvironmentMetrics>();
        Assert.True(metrics.PerDevice);

        root.Reconcile(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", "10.0.0.1")));

        Assert.False(metrics.PerDevice);
    }

    /// <summary>
    /// A changed configuration that is refused is measured with why, beside the ones that were taken: the reload is the
    /// one thing here with no container to ask for a meter, so it is heard by the meter's name.
    /// </summary>
    [Fact]
    public async Task A_refused_configuration_is_a_reload_with_its_error_type()
    {
        List<string?> reloads = [];
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, listening) => { if (instrument.Name == FathomTelemetryNames.ConfigurationReloadDuration) listening.EnableMeasurementEvents(instrument); },
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            string? error = null;
            foreach (KeyValuePair<string, object?> tag in tags) if (tag.Key == FathomTelemetryNames.TagErrorType) error = (string?)tag.Value;
            lock (reloads) reloads.Add(error);
        });
        listener.Start();
        var source = new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource { InitialData = [new("Environments:lab:Targets:core-1:Address", "10.0.0.1")] };
        Microsoft.Extensions.Configuration.IConfigurationRoot configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Add(source).Build();
        await using FathomContext context = FathomContext.From(configuration);

        configuration["Environments:lab:Targets:core-1:Adress"] = "10.0.0.2";                                    // no such key
        configuration.Reload();

        lock (reloads) Assert.Contains(typeof(InvalidOperationException).FullName, reloads);
    }

    /// <summary>What SNMP or the SDK has a word for is that word; anything else is its full type name, as the conventions ask.</summary>
    [Fact]
    public void A_failure_is_called_by_its_word_or_its_full_type_name()
    {
        var at = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161);
        Assert.Equal("timeout", FathomErrorType.Of(new SnmpUnreachableException("silent")));
        Assert.Equal("timeout", FathomErrorType.Of(new SnmpUnreachableException(SnmpUnreachableReason.DeadlineExceeded, at)));
        Assert.Equal("circuit_open", FathomErrorType.Of(new SnmpUnreachableException(SnmpUnreachableReason.CircuitOpen, at)));
        Assert.Equal("send_failed", FathomErrorType.Of(new SnmpUnreachableException(SnmpUnreachableReason.SendFailed, at)));
        Assert.Equal("overloaded", FathomErrorType.Of(new SnmpOverloadedException()));
        Assert.Equal("auth_failed", FathomErrorType.Of(new SnmpAuthenticationException()));
        Assert.Equal("noAccess", FathomErrorType.Of(new SnmpErrorException(SnmpErrorStatus.NoAccess, 1)));
        Assert.Equal("System.IO.IOException", FathomErrorType.Of(new IOException()));
    }

    /// <summary>
    /// <b>Every instrument a composed host creates is named by a constant</b> (<see cref="FathomTelemetryNames"/>), and every
    /// instrument constant names one it creates: a dashboard written against the constants cannot drift from the meters.
    /// Each is on the meter named after the package that owns it, so <see cref="FathomTelemetryNames.All"/> hears them all.
    /// </summary>
    [Fact]
    public async Task Every_instrument_is_named_by_a_telemetry_constant_and_every_constant_by_an_instrument()
    {
        var created = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter.Name is "Fathom.Snmp.Core" or "Fathom.Snmp.Hosting" or "Fathom.Snmp.Environment") created[instrument.Name] = instrument.Meter.Name;
            },
        };
        listener.Start();
        await using ServiceProvider services = new ServiceCollection()
            .AddFathom(graph => graph.Environment("lab", lab => lab.Variable("sysUpTime.0").Target("core-1", "10.0.0.1")))
            .BuildServiceProvider();
        _ = services.GetRequiredService<FathomDataPlane>();
        SmiImporter.Import([]);
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(FathomConfiguration).Assembly.GetType("Fathom.FathomHostingTelemetry", throwOnError: true)!.TypeHandle);

        string[] named = [.. typeof(FathomTelemetryNames).GetFields()
            .Where(field => field.IsLiteral && field.Name != nameof(FathomTelemetryNames.All) && !field.Name.StartsWith("Tag", StringComparison.Ordinal) && !field.Name.StartsWith("Span", StringComparison.Ordinal) && !field.Name.StartsWith("Event", StringComparison.Ordinal))
            .Select(field => (string)field.GetRawConstantValue()!)];

        named = [.. named.Except([FathomTelemetryNames.MibCompileDuration])];                      // the compiler's package, whose own tests hold it

        Assert.Equal(named.Order(StringComparer.Ordinal), created.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Fathom.Snmp.Environment", created[FathomTelemetryNames.PollDuration]);
        Assert.Equal("Fathom.Snmp.Hosting", created[FathomTelemetryNames.DiscoveryDuration]);
        Assert.Equal("Fathom.Snmp.Core", created[FathomTelemetryNames.MibImportDuration]);
    }
}
