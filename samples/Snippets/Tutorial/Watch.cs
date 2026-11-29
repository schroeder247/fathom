// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

namespace Fathom.Samples.Snippets.Tutorial;

// docfx/articles/tutorial/05-watch.md: the environment polled on a plan, the stream queried, the plane shared.
internal static class Watch
{
    public static async Task ObserveAsync(SnmpEnvironment environment, Func<SnmpMonitor, Task> steps)
    {
        #region tutorial-watch-observe
        var plan = new SnmpPollPlan(["sysName.0", "sysUpTime.0", "ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromSeconds(10));
        await using SnmpMonitor monitor = environment.Observe(plan);
        Console.WriteLine($"{monitor.Leaves} leaves polling");

        await foreach (SnmpVariableSample sample in monitor.Take(4))
            Console.WriteLine($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value} at {sample.At:ss.fff}");
        #endregion
        await steps(monitor);
    }

    public static async Task LinqAsync(SnmpMonitor monitor)
    {
        #region tutorial-watch-linq
        await foreach (SnmpVariableSample sample in monitor
            .Where(sample => sample.Scope == "dc-a" && sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal))
            .Take(2))
            Console.WriteLine($"{sample.Target}: {sample.Object.Name} = {sample.Value}");
        #endregion
    }

    public static void Current(SnmpMonitor monitor)
    {
        #region tutorial-watch-current
        foreach (SnmpVariableSample sample in monitor.Current.OrderBy(s => s.Target).ThenBy(s => s.Object.Oid))
            Console.WriteLine($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value}");
        Console.WriteLine(monitor.Status);
        #endregion
    }

    public static async Task PlaneAsync(SnmpEnvironment environment)
    {
        #region tutorial-watch-plane
        await using var plane = new SnmpDataPlane(environment, new SnmpPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)) { IntervalFixed = true });

        await foreach (SnmpVariableSampleBatch window in plane.Windows(TimeSpan.FromSeconds(1)).Take(2))
            Console.WriteLine($"{window}: {string.Join("; ", window.Targets.Select(t => $"{t} " + string.Join(", ", window.For(t).Entries)))}");

        await foreach (SnmpVariableSample sample in plane.Where("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 18161").Take(1))
            Console.WriteLine($"filtered {sample.Target} {sample}");
        #endregion
    }

    public static FathomConfiguration Rules()
    {
        #region tutorial-watch-rules
        FathomConfiguration configuration = /* step 4 */ new FathomConfiguration()
            .Watch("ports", w => w.WithInterval(TimeSpan.FromMilliseconds(500)).WithObjects("ifOperStatus.1")
                .Rule("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2", LogLevel.Warning, "port 1 is down"));
        #endregion
        return configuration;
    }
}
