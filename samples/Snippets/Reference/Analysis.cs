// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Snippets.Reference;

// docfx/articles/reference/analysis.md: the analysis operators, ML.NET's anomalies, and the sink kinds.
internal static class Analysis
{
    public static void Operators(SnmpDataPlane plane)
    {
        #region analysis-operators
        IAsyncEnumerable<SnmpMeasurement> quantities = plane.Measurements();            // integers, gauges, counters; ticks as seconds; text left out
        IAsyncEnumerable<SnmpMeasurement> rates = plane.Rates();                        // counters as change per second, wrap-aware; the rest unchanged
        IAsyncEnumerable<SnmpSeriesSummary> summaries = plane.Rates().Summaries(TimeSpan.FromMinutes(1));   // per series, per window: count, min, max, mean, last
        IAsyncEnumerable<SnmpSeriesSummary> same = plane.Windows(TimeSpan.FromMinutes(1)).Summaries();
        #endregion
    }

    public static async Task SpikesAsync(SnmpDataPlane plane)
    {
        #region analysis-spikes
        await foreach (SnmpAnomaly spike in plane.Rates().Spikes(new SnmpAnomalyOptions(Confidence: 99)))
            Console.WriteLine(spike);                                   // spike at lab/dc-a/core-1/ifInOctets.3 = 9200000 1/s @ 10:42:07 (p = 0)
        #endregion
    }

    public static void Sinks(HostApplicationBuilder builder)
    {
        #region analysis-sinks
        builder.Services.AddSnmpStore(db => db.UseSqlite("Data Source=history.db"));   // registers the store kind
        builder.Services.AddSnmpAnalysis();                                            // registers the spikes kind
        #endregion
    }

    // The page shows this type with the summary's use elided (`...`): writing Parquet is the reader's. This stand-in
    // has the page's members, so the registration below compiles against the same shape.
    public sealed class ParquetSink(string name, SnmpSinkOptions options, IHostEnvironment env) : ISnmpSink, ISnmpSinkKind
    {
        public static string Kind => "parquet";

        public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken stop)
        {
            await foreach (SnmpSeriesSummary summary in samples.Rates().Summaries(TimeSpan.FromMinutes(5)).WithCancellation(stop))
                Console.WriteLine($"{name} ({options.Kind}, {env.EnvironmentName}): {summary}");
        }
    }

    public static void RegisterSink(HostApplicationBuilder builder)
    {
        #region analysis-register-sink
        builder.Services.AddSnmpSink<ParquetSink>();
        #endregion
    }
}
