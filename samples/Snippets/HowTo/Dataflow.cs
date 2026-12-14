// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Threading.Tasks.Dataflow;
using Fathom;

namespace Snippets.HowTo;

// docfx/articles/how-to/dataflow.md: the plane at the head of async LINQ, Channels and TPL Dataflow.
internal static class Dataflow
{
    public static async Task<FathomDataPlane> HeadAsync(FathomContext context)
    {
        #region dataflow-head
        FathomDataPlane plane = context.Plane!;

        await foreach (SnmpVariableSample sample in plane
            .Where(sample => sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal))
            .Take(2))
            Console.WriteLine($"{sample.Target} {sample}");
        #endregion
        return plane;
    }

    public static async Task WindowsAsync(FathomDataPlane plane)
    {
        #region dataflow-windows
        await foreach (SnmpVariableSampleBatch window in plane.Windows(TimeSpan.FromSeconds(1)).Take(1))
            Console.WriteLine($"{window}: {string.Join("; ", window.Targets.Select(t => $"{t} " + string.Join(", ", window.For(t).Entries)))}");

        Func<SnmpVariableSample, double> score = sample => sample.Value.As<uint>() / 20000.0;
        await foreach (var alert in plane.Select(sample => (sample, score: score(sample))).Where(scored => scored.score > 0.9).Take(1))
            Console.WriteLine($"anomaly {alert.score:0.00}: {alert.sample.Scope}/{alert.sample.Target} {alert.sample}");
        #endregion
    }

    public static async Task FilterFromTextAsync(FathomDataPlane plane)
    {
        #region dataflow-filter-from-text
        await foreach (SnmpVariableSample sample in plane.Where("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 18161").Take(1))
            Console.WriteLine($"{sample.Target} {sample}");
        #endregion
    }

    public static async Task FanOutAsync(FathomDataPlane plane, IFathomSampleSink sink)
    {
        #region dataflow-fan-out
        var toSink = new ActionBlock<SnmpVariableSample>(
            async sample => await sink.WriteAsync(sample),
            new ExecutionDataflowBlockOptions { BoundedCapacity = 10_000, MaxDegreeOfParallelism = 4 });

        await foreach (SnmpVariableSample sample in plane)
            await toSink.SendAsync(sample);                      // waits when the block is full: back-pressure
        toSink.Complete();
        await toSink.Completion;
        #endregion
    }
}
