// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An environment, not a device.</b> Thousands of targets composed from one configuration, polled on one cadence,
/// reconciled when one more arrives -- timed at every stage, so what does not scale is a number rather than
/// a feeling. Two thousand in the suite; <c>FATHOM_SCALE=20000</c> for the real size.
/// </summary>
[Collection("scale")]
public sealed class ScaleTests(ITestOutputHelper output)
{
    private static int Size => int.TryParse(Environment.GetEnvironmentVariable("FATHOM_SCALE"), out int size) ? size : 2000;

    [Fact]
    public async Task An_estate_of_thousands_composes_polls_and_reconciles_in_bounded_time()
    {
        int size = Size;
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("lab"u8.ToArray()))], SnmpMib.Default).Serve();
        // A device is the conversation -- where, which version, which credential -- so two thousand rows at one
        // address are two thousand credentials: the served agent answers any community, and each row's own makes
        // it a conversation of its own, the way community@vlan does on a real switch.
        string address = $"127.0.0.1:{device.EndPoint.Port}";
        string Address(int i) => $"127.0.{1 + i / 250}.{1 + i % 250}:{device.EndPoint.Port}";

        // Two ways an environment arrives: a row per target in the configuration, or a service the scope discovers
        // (here the Services: section, one key per endpoint). FATHOM_SCALE_MODE=rows|discover.
        bool rows = Environment.GetEnvironmentVariable("FATHOM_SCALE_MODE") != "discover";
        var configuration = new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Interval"] = "00:00:05",
            ["Fathom:Environments:lab:Stagger"] = "00:00:03",
            ["Fathom:Environments:lab:Timeout"] = "00:00:02",
            ["Fathom:Environments:lab:Retries"] = "1",
            ["Fathom:Environments:lab:Variables:0:Objects:0"] = "sysName.0",
        };
        if (rows)
        {
            for (int i = 0; i < size; i++)
            {
                configuration[$"Fathom:Environments:lab:Scopes:lab:Targets:{i}:Name"] = $"t{i}";
                configuration[$"Fathom:Environments:lab:Scopes:lab:Targets:{i}:Address"] = address;
                configuration[$"Fathom:Environments:lab:Scopes:lab:Targets:{i}:Community"] = $"c{i}";
            }
        }
        else
        {
            configuration["Fathom:Environments:lab:Scopes:lab:Discover:Service"] = "snmp://lab";
            configuration["Fathom:Environments:lab:Scopes:lab:Discover:Community"] = "public";
            for (int i = 0; i < size; i++) configuration[$"Services:lab:snmp:{i}"] = Address(i);
        }

        long before = GC.GetTotalMemory(forceFullCollection: true);
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(configuration);
        builder.Services.AddFathom();
        using IHost host = builder.Build();

        long binding = Stopwatch.GetTimestamp();
        FathomConfiguration bound = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<FathomConfiguration>>().Value;
        TimeSpan boundIn = Stopwatch.GetElapsedTime(binding);
        long discovering = Stopwatch.GetTimestamp();
        await host.Services.GetRequiredService<FathomDiscovery>().RefreshAsync(CancellationToken.None);
        TimeSpan discoveredIn = Stopwatch.GetElapsedTime(discovering);

        long composing = Stopwatch.GetTimestamp();
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        TimeSpan composed = Stopwatch.GetElapsedTime(composing);
        Assert.Equal(size, environment.Targets.Count);
        _ = bound;

        long starting = Stopwatch.GetTimestamp();
        await host.StartAsync();
        TimeSpan started = Stopwatch.GetElapsedTime(starting);
        FathomDataPlane plane = host.Services.GetRequiredService<FathomDataPlane>();
        long after = GC.GetTotalMemory(forceFullCollection: false);

        long polling = Stopwatch.GetTimestamp();
        using var give_up = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        while (plane.Status.Answering < size && !give_up.IsCancellationRequested) await Task.Delay(100);
        TimeSpan answered = Stopwatch.GetElapsedTime(polling);
        FathomPollStatus status = plane.Status;

        // One more target: the configuration changes, the tree reconciles, everything else keeps its poll.
        if (rows)
        {
            builder.Configuration[$"Fathom:Environments:lab:Scopes:lab:Targets:{size}:Name"] = "late";
            builder.Configuration[$"Fathom:Environments:lab:Scopes:lab:Targets:{size}:Address"] = address;
            builder.Configuration[$"Fathom:Environments:lab:Scopes:lab:Targets:{size}:Community"] = "late";
        }
        else
        {
            builder.Configuration[$"Services:lab:snmp:{size}"] = Address(size);
        }
        long reconciling = Stopwatch.GetTimestamp();
        ((IConfigurationRoot)builder.Configuration).Reload();
        while (environment.Targets.Count < size + 1 && Stopwatch.GetElapsedTime(reconciling) < TimeSpan.FromSeconds(60)) await Task.Delay(20);
        TimeSpan reconciled = Stopwatch.GetElapsedTime(reconciling);

        // A policy speaks about every target, so a changed policy shapes them all and every node is composed
        // afresh. This is the price of the second axis, measured rather than assumed.
        builder.Configuration["Fathom:Environments:lab:Policies:0"] = "p0";
        builder.Configuration["Fathom:Policies:p0:When"] = "Name.StartsWith(\"t\")";
        builder.Configuration["Fathom:Policies:p0:Set:Retries"] = "3";
        long policing = Stopwatch.GetTimestamp();
        ((IConfigurationRoot)builder.Configuration).Reload();
        while (environment.Targets[0].Target.Retries != 3 && Stopwatch.GetElapsedTime(policing) < TimeSpan.FromSeconds(60)) await Task.Delay(20);
        TimeSpan policed = Stopwatch.GetElapsedTime(policing);
        Assert.Equal(3, environment.Targets[0].Target.Retries);

        // To the console too: a passing run keeps its test output to itself.
        void Say(string line) { output.WriteLine(line); Console.WriteLine("SCALE " + line); }
        Say($"targets={size} mode={(rows ? "rows" : "discover")} bound={boundIn.TotalMilliseconds:0}ms discovered={discoveredIn.TotalMilliseconds:0}ms composed={composed.TotalMilliseconds:0}ms started={started.TotalMilliseconds:0}ms memory={(after - before) / 1024 / 1024}MB ({(after - before) / size / 1024}KB/target)");
        Say($"all answered after {answered.TotalSeconds:0.0}s: {status}");
        Say($"reconcile with one more target: {reconciled.TotalMilliseconds:0}ms; targets now {environment.Targets.Count}");
        Say($"reconcile after a policy change (every target reshaped): {policed.TotalMilliseconds:0}ms");

        await host.StopAsync();
        Assert.Equal(size, status.Answering);
        // A reconcile re-binds the configuration, and rows-mode binding is quadratic in the framework's binder
        // (how-to/scale-an-environment.md), so the bound follows the bind we just measured rather than
        // pretending it does not. The graph is bound more than once on the way and the plane is polling meanwhile: CI's
        // runners take two to three binds, whether a bind is 1 s or 8 s, so the bound is that many and not one.
        Assert.True(reconciled < (boundIn * 3) + TimeSpan.FromSeconds(10), $"reconcile took {reconciled} against a {boundIn} bind");

        // The one thing this test can regress: a policy speaks about every target, so shaping them all must
        // stay lost in the noise of the re-bind rather than becoming a cost of its own. Measured at 20,000
        // rows: 16.7s against 16.5s for adding a single target.
        Assert.True(
            policed <= (reconciled * 2) + TimeSpan.FromSeconds(1),
            $"shaping every target cost {policed}, against {reconciled} for a reconcile that shaped none");
    }
}

/// <summary>Thousands of polls at once starve the rest of the suite's timing-sensitive facts; the environment runs on its own.</summary>
[CollectionDefinition("scale", DisableParallelization = true)]
public sealed class ScaleIsolation;
