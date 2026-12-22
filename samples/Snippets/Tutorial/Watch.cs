// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
#region tutorial-watch-usings
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
#endregion

namespace Snippets.Tutorial;

// docfx/articles/tutorial/05-watch.md: the environment polled on a plan, the stream queried, the plane shared.
internal static class Watch
{
    public static async Task WatchAsync(FathomEnvironment environment, Func<FathomMonitor, Task> steps)
    {
        #region tutorial-watch-watch
        var plan = new FathomPollPlan(["sysName", "sysUpTime", "ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromSeconds(10));
        await using FathomMonitor monitor = environment.Watch(plan);
        Console.WriteLine($"{monitor.Leaves} leaves polling");

        await foreach (SnmpVariableSample sample in monitor.Take(4))
            Console.WriteLine($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value} at {sample.At:ss.fff}");
        #endregion
        await steps(monitor);
    }

    public static async Task LinqAsync(FathomMonitor monitor)
    {
        #region tutorial-watch-linq
        await foreach (SnmpVariableSample sample in monitor
            .Where(sample => sample.Scope == "dc-a" && sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal))
            .Take(2))
            Console.WriteLine($"{sample.Target}: {sample.Object.Name} = {sample.Value}");
        #endregion
    }

    public static void Current(FathomMonitor monitor)
    {
        #region tutorial-watch-current
        foreach (SnmpVariableSample sample in monitor.Current.OrderBy(s => s.Target).ThenBy(s => s.Object.Oid))
            Console.WriteLine($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value}");
        Console.WriteLine(monitor.Status);
        #endregion
    }

    public static async Task PlaneAsync(FathomEnvironment environment)
    {
        #region tutorial-watch-plane
        await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)) { IntervalFixed = true });

        await foreach (SnmpVariableSampleBatch window in plane.Windows(TimeSpan.FromSeconds(1)).Take(2))
            Console.WriteLine($"{window}: {string.Join("; ", window.Targets.Select(t => $"{t} " + string.Join(", ", window.For(t).Entries)))}");

        await foreach (SnmpVariableSample sample in plane.Where("Object.Name == \"ifInOctets.1\" && Value > 18161").Take(1))
            Console.WriteLine($"filtered {sample.Target} {sample}");
        #endregion
    }

    [ConfigurationExample("tutorial-watch-rules")]
    public static FathomConfiguration Rules()
    {
        #region tutorial-watch-rules
        FathomConfiguration watched = new FathomConfiguration()
            .Environment("lab", lab => lab.WithCommunity("public")
                .Variable("ifOperStatus.1", port => port.WithInterval(TimeSpan.FromMilliseconds(500)))   // port 1: this rule is about one row
                .Scope("dc-b", dc => dc.Target("edge-1", "127.0.0.1:17163")))
            .Watch("ports", w => w
                .Rule("Object.Name == \"ifOperStatus.1\" && Value == 2", LogLevel.Warning, "port 1 is down"));
        #endregion
        return watched;
    }

    public static async Task StartAsync(FathomConfiguration watched)
    {
        #region tutorial-watch-start
        await using FathomContext watching = FathomContext.From(watched, services => services.AddLogging(logging => logging.AddConsole()));
        await watching.StartAsync();                 // the polls begin, and the rules with them
        await Task.Delay(TimeSpan.FromSeconds(1));   // a service runs until it is stopped; this program, for a second
        #endregion
    }
}
