// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A candidate for the cascade, tested rather than argued</b> (general XIV.2). Today every level's word is
/// laid over the one above by hand: <c>Wire</c>, the channel block in <c>ToTarget</c> and a policy's overlay
/// each restate the same seven words and spend a <c>??</c> on each. The candidate is to write none of them
/// and let <see cref="ConfigurationBinder"/> do it: bind each level's section onto <b>one</b> instance, in
/// order, nearest last.
/// <para>
/// These pin the two properties the candidate rests on, then measure it against the incumbent on the same
/// configuration. What is being decided: whether the framework's own binder already is the cascade.
/// </para>
/// </summary>
public sealed class CascadeCandidateTests
{
    /// <summary>The words a level may say about the wire, which is exactly <see cref="SnmpChannelOptions"/>'s shape.</summary>
    private static readonly string[] Levels = ["Fathom:Environments:lab", "Fathom:Environments:lab:Scopes:dc-a"];

    private static IConfiguration Configuration(int targets = 1) => new ConfigurationBuilder().AddInMemoryCollection(Keys(targets)).Build();

    private static Dictionary<string, string?> Keys(int targets)
    {
        var configuration = new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Timeout"] = "00:00:05",                                               // the environment
            ["Fathom:Environments:lab:Retries"] = "1",
            ["Fathom:Environments:lab:InFlight"] = "4",
            ["Fathom:Environments:lab:Scopes:dc-a:Timeout"] = "00:00:02",                                   // a site, nearer
            ["Fathom:Environments:lab:Scopes:dc-a:Retries"] = "3",
            ["Fathom:Policies:p0:When"] = "Name.StartsWith(\"core-\")",                               // and the second axis, last
            ["Fathom:Policies:p0:Set:InFlight"] = "9",
        };
        for (int i = 0; i < targets; i++)
        {
            configuration[$"Fathom:Environments:lab:Scopes:dc-a:Targets:{i}:Name"] = $"core-{i}";
            configuration[$"Fathom:Environments:lab:Scopes:dc-a:Targets:{i}:Address"] = $"10.0.{i / 250}.{1 + i % 250}";   // a device is its conversation, so two rows at one address are one device
            configuration[$"Fathom:Environments:lab:Scopes:dc-a:Targets:{i}:Channel:Deadline"] = "00:00:09";   // the row's own
        }

        return configuration;
    }

    /// <summary>The candidate: no cascade written, only sections bound onto one instance in order.</summary>
    private static SnmpChannelOptions Bound(IConfiguration configuration, int target)
    {
        var settled = new SnmpChannelOptions();
        foreach (string level in Levels) configuration.GetSection(level).Bind(settled);         // outermost first
        configuration.GetSection($"Fathom:Environments:lab:Scopes:dc-a:Targets:{target}:Channel").Bind(settled);
        configuration.GetSection("Fathom:Policies:p0:Set").Bind(settled);                        // the policy speaks last
        return settled;
    }

    // ── the two properties the candidate rests on ──────────────────────────────────────────────────

    /// <summary>A level that says nothing about a word assigns nothing: the binder writes only the keys it has.</summary>
    [Fact]
    public void Silence_costs_nothing()
    {
        var settled = new SnmpChannelOptions { Timeout = TimeSpan.FromSeconds(7), Retries = 3 };

        Configuration().GetSection("Fathom:Policies:p0:Set").Bind(settled);                      // says only InFlight

        Assert.Equal(TimeSpan.FromSeconds(7), settled.Timeout);
        Assert.Equal(3, settled.Retries);
        Assert.Equal(9, settled.InFlight);
    }

    /// <summary>
    /// <b>The binder already is the cardinality law.</b> A scalar takes the nearest source because the last
    /// bind overwrites it; a collection takes every source because the binder appends to it. That is the rule
    /// this SDK derived from SNMP's own MIBs, and it did not have to be written.
    /// </summary>
    [Fact]
    public void A_scalar_takes_the_nearest_source_and_a_collection_takes_every_source()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["root:Variables:0:OidPrefix"] = "system",
            ["root:Interval"] = "00:01:00",
            ["scope:Variables:0:OidPrefix"] = "ifTable",
            ["scope:Interval"] = "00:00:05",
        }).Build();

        var settled = new FathomScopeOptions();
        configuration.GetSection("root").Bind(settled);
        configuration.GetSection("scope").Bind(settled);

        Assert.Equal(TimeSpan.FromSeconds(5), settled.Interval);                           // scalar: the nearest
        Assert.Equal(["system", "ifTable"], settled.Variables.Select(v => v.OidPrefix));   // collection: every one
    }

    // ── the candidate against the incumbent ────────────────────────────────────────────────────────

    /// <summary>Both ways settle the same target, which is what makes the comparison a comparison.</summary>
    [Fact]
    public void The_candidate_and_the_incumbent_settle_the_same_words()
    {
        IConfiguration configuration = Configuration();
        SnmpTarget incumbent = FathomConfiguration.Targets(FathomConfiguration.Bind(configuration.GetSection("Fathom"))).Single();
        SnmpChannelOptions candidate = Bound(configuration, 0);

        Assert.Equal(incumbent.Timeout, candidate.Timeout);                                // dc-a's two seconds
        Assert.Equal(incumbent.Retries, candidate.Retries);                                // dc-a's three
        Assert.Equal(incumbent.Deadline, candidate.Deadline);                              // the row's nine
        Assert.Equal(incumbent.InFlight, candidate.InFlight);                              // the policy's nine

        Assert.Equal(TimeSpan.FromSeconds(2), candidate.Timeout);                          // and the words are the ones the configuration said
        Assert.Equal(3, candidate.Retries);
        Assert.Equal(TimeSpan.FromSeconds(9), candidate.Deadline);
        Assert.Equal(9, candidate.InFlight);
    }

    /// <summary>
    /// <b>Why the candidate loses, measured rather than assumed.</b> The incumbent spends a handful of
    /// <c>??</c> per target. The candidate spends five <c>Bind</c> calls, and a provider answers a section's
    /// children by <b>scanning every key it holds</b> — so the cost is quadratic in the size of the configuration,
    /// for exactly the reason binding the configuration is quadratic (<c>how-to/scale-an-environment.md</c>).
    /// <para>
    /// This test fails if the candidate ever becomes affordable, which is the point: a losing candidate is
    /// recorded so nobody re-tries it <i>without new information</i>, and a faster binder would be the new
    /// information. Read the failure as "go and re-run this experiment", not as a defect.
    /// </para>
    /// </summary>
    [Fact]
    public void The_candidate_is_quadratic_in_the_configuration_and_that_is_why_it_lost()
    {
        // A measurement, not a check: a ratio of wall-clock times depends on the machine (21.8x on a laptop, 4.1x on
        // a shared CI runner), so it runs only when asked, as the lab facts do. FATHOM_BENCHMARKS=1 runs it.
        Assert.SkipUnless(Environment.GetEnvironmentVariable("FATHOM_BENCHMARKS") == "1",
            "a benchmark: set FATHOM_BENCHMARKS=1 to measure the binder cascade against the hand-written one");
        const int Targets = 2000;
        IConfiguration configuration = Configuration(Targets);
        FathomConfiguration graph = FathomConfiguration.Bind(configuration.GetSection("Fathom"));
        _ = FathomConfiguration.Targets(graph).Count();                                        // warm both: JIT is not the cost being compared
        _ = Bound(configuration, 0);

        long incumbentAt = Stopwatch.GetTimestamp();
        int settled = FathomConfiguration.Targets(graph).Count();
        TimeSpan incumbent = Stopwatch.GetElapsedTime(incumbentAt);

        long candidateAt = Stopwatch.GetTimestamp();
        for (int i = 0; i < Targets; i++) _ = Bound(configuration, i);
        TimeSpan candidate = Stopwatch.GetElapsedTime(candidateAt);

        Assert.Equal(Targets, settled);
        double ratio = candidate.TotalMilliseconds / incumbent.TotalMilliseconds;
        Console.WriteLine($"CASCADE targets={Targets} incumbent={incumbent.TotalMilliseconds:0.0}ms candidate={candidate.TotalMilliseconds:0.0}ms ratio={ratio:0.0}x");
        Console.WriteLine($"CASCADE per target: incumbent={incumbent.TotalMicroseconds / Targets:0.0}us candidate={candidate.TotalMicroseconds / Targets:0.0}us");

        // Measured 2026-09-08: 22ms against 480ms, 21.8x, at two thousand targets. A generous floor, so this
        // says "still far too slow" rather than tracking one machine's noise.
        Assert.True(
            ratio > 5,
            $"the binder cascade now costs only {ratio:0.0}x the hand-written one. It was rejected at 21.8x on "
            + "cost alone, and it is the more elegant design: re-run the experiment (docs/PHILOSOPHY-APPLIED.md §5.9s).");
    }
}
