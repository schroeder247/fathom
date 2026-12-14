// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
        public int Reads;

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref Reads);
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
                if (instrument is { Name: "fathom.poll.duration", Meter.Name: FathomMetrics.MeterName }) duration = instrument;
            },
        };
        listener.Start();

        _ = new FathomMetrics(meters);

        Histogram<double> histogram = Assert.IsType<Histogram<double>>(duration);
        Assert.Equal(0.001, histogram.Advice!.HistogramBucketBoundaries![0]);
        Assert.Equal(30, histogram.Advice.HistogramBucketBoundaries[^1]);
        Assert.False(string.IsNullOrEmpty(histogram.Meter.Version));
    }

    [Fact]
    public async Task A_polls_ticks_are_counted_by_node()
    {
        var clock = new FakeTimeProvider();
        await using ServiceProvider services = new ServiceCollection().AddMetrics().AddSingleton<TimeProvider>(clock).BuildServiceProvider();
        IMeterFactory meters = services.GetRequiredService<IMeterFactory>();
        var metrics = new FathomMetrics(meters);
        using var ticks = new MetricCollector<long>(meters, FathomMetrics.MeterName, FathomTelemetryNames.PollTicks);
        using var duration = new MetricCollector<double>(meters, FathomMetrics.MeterName, FathomTelemetryNames.PollDuration);
        var wire = new Wire();
        var target = new SnmpTarget { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) };
        await using var node = new FathomTargetNode(target, wire, clock: clock, metrics: metrics);
        await using FathomMonitor monitor = node.Observe(new FathomPollPlan(["1.3.6.1.2.1.1.5.0"], TimeSpan.FromSeconds(5)));

        clock.Advance(TimeSpan.FromSeconds(5));
        // Both instruments: the tick is counted a moment before its duration is recorded.
        for (int i = 0; i < 300 && (ticks.GetMeasurementSnapshot().Count == 0 || duration.GetMeasurementSnapshot().Count == 0); i++) await Task.Delay(10);

        CollectedMeasurement<long> tick = Assert.Single(ticks.GetMeasurementSnapshot());
        Assert.Equal(1, tick.Value);
        Assert.Equal("core-1", tick.Tags[FathomTelemetryNames.TagNode]);
        Assert.Single(duration.GetMeasurementSnapshot());
    }

    /// <summary>
    /// <b>Every instrument the meter creates is named by a constant</b> (<see cref="FathomTelemetryNames"/>), and every
    /// instrument constant names one it creates: a dashboard written against the constants cannot drift from the meter.
    /// </summary>
    [Fact]
    public async Task Every_instrument_is_named_by_a_telemetry_constant_and_every_constant_by_an_instrument()
    {
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var metrics = new FathomMetrics(services.GetRequiredService<IMeterFactory>());
        metrics.Readers(() => 0);
        metrics.Dropped(() => 0);
        metrics.Targets(() => 0);
        metrics.Pending(() => 0);
        var created = new HashSet<string>(StringComparer.Ordinal);
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) => { if (instrument.Meter.Name == FathomMetrics.MeterName) created.Add(instrument.Name); },
        };
        listener.Start();

        string[] named = [.. typeof(FathomTelemetryNames).GetFields()
            .Where(field => field.IsLiteral && !field.Name.StartsWith("Tag", StringComparison.Ordinal) && !field.Name.StartsWith("Span", StringComparison.Ordinal))
            .Select(field => (string)field.GetRawConstantValue()!)];

        Assert.Equal(named.Order(StringComparer.Ordinal), created.Order(StringComparer.Ordinal));
    }
}
