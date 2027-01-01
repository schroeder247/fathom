// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Analysis.Tests;

/// <summary>ML.NET scores the plane's measurements per series as they flow; a spike is a spike, and a flat series is not.</summary>
public sealed class AnomalyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);

    private static IEnumerable<FathomMeasurement> Series(string target, params double[] values)
        => values.Select((value, i) => new FathomMeasurement(new SnmpObjectReference("hrStorageUsed.1", Oid.Parse("1.3.6.1.2.1.25.2.3.1.6.1")), value, "Bytes", T0.AddSeconds(i * 10)) { Target = target, Scope = "dc-a", Environment = "lab" });

    [Fact]
    public async Task A_spike_in_one_series_is_reported_and_a_flat_series_is_not()
    {
        double[] flat = [.. Enumerable.Repeat(100.0, 40)];
        double[] spiked = [.. Enumerable.Repeat(100.0, 30), 100, 100, 5000, 100, 100, 100, 100, 100, 100, 100];
        IEnumerable<FathomMeasurement> stream = Series("quiet", flat).Concat(Series("loud", spiked));

        List<FathomAnomaly> found = await stream.ToAsyncEnumerable().Spikes(new FathomAnomalyOptions(Confidence: 99)).ToListAsync();

        FathomAnomaly spike = Assert.Single(found, a => a.Measurement.Target == "loud" && a.Measurement.Value == 5000);
        Assert.Equal("spike", spike.Kind);
        Assert.True(spike.PValue < 0.01, $"p = {spike.PValue}");
        Assert.DoesNotContain(found, a => a.Measurement.Target == "quiet");
    }

    /// <summary>The <c>spikes</c> sink, named in the config, scores what the plane admits and logs each spike.</summary>
    [Fact]
    public async Task The_spikes_sink_scores_the_plane()
    {
        var clock = new FakeTimeProvider();
        var status = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
        status["core-1"] = 100;
        await using ISnmpListener agent = SnmpServe.Serve(new SnmpTwinSet(status));
        await using FathomHost fathom = FathomHost.From(
            new FathomConfig()
                .Environment("lab", lab => lab.Scope("dc-a", dc => dc.Target("core-1", agent.EndPoint.ToString())))
                .Environment("lab", e => e.Variable("hrStorageUsed.1", v => v.WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("storage", w => w.WithSinks("odd"))
                .Sink("odd", s => s.WithKind("spikes").WithSetting("Confidence", "99").WithSetting("History", "20")),
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddFakeLogging();
                services.AddFathomAnalysis();
            });
        await fathom.StartAsync();
        FakeLogCollector log = fathom.Services.GetRequiredService<FakeLogCollector>();
        FathomDataPlane plane = Assert.IsType<FathomDataPlane>(fathom.Plane);
        Assert.True(await Eventually.TrueAsync(() => plane.Readers > 0), "The spike sink never subscribed.");

        // The timer and the request deadline share this clock. Advancing it during an in-flight
        // loopback exchange would manufacture a timeout instead of another completed sample.
        async Task PollAsync()
        {
            long previous = plane.Status.Ticks;
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.True(await Eventually.TrueAsync(() => plane.Status.Ticks > previous),
                $"The poll did not finish. {plane.Status}");
            Assert.Equal(0, plane.Status.Failures);
        }

        for (int i = 0; i < 20; i++) await PollAsync();
        status["core-1"] = 9000;
        await PollAsync();
        Assert.True(await Eventually.TrueAsync(() => log.GetSnapshot().Any(r => r.Id.Id == 1400)),
            $"The spike sink did not report the change. {plane.Status}");

        FakeLogRecord spike = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1400);
        Assert.Contains("lab/dc-a/core-1/hrStorageUsed.1 = 9000", spike.Message, StringComparison.Ordinal);
    }

    // A target whose one value the test moves.
    private sealed class SnmpTwinSet(System.Collections.Concurrent.ConcurrentDictionary<string, long> status) : ISnmpAgent
    {
        private readonly Oid _used = HostResourcesMib.HrStorageUsed.Instance(1).ToOid();

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken)
            => new SnmpAgent(SnmpVariableSet.From([new Varbind(_used, SnmpValue.Integer(status["core-1"]))])).HandleAsync(request, context, cancellationToken);
    }
}
