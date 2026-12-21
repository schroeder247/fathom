// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The fluent configuration, top to bottom, and where every word lands.</b> One expression writes the whole
/// graph; the context composes it; each word is then read back from the thing that carries it -- the target
/// record for the reach words, the node for the cadence, the branch for its own word, the profile for a minted
/// channel, the host's logging for the levels, the plane for the rules. The same graph a YAML file binds to, so
/// what holds here holds for a file.
/// </summary>
public sealed class FluentTests
{
    private static FathomConfiguration Configuration() => new FathomConfiguration()
        .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
        .Environment("lab", lab => lab
            .WithInterval(TimeSpan.FromSeconds(2)).WithStagger(TimeSpan.FromSeconds(1))
            .WithTimeout(TimeSpan.FromSeconds(1)).WithRetries(1)
            .WithDeadline(TimeSpan.FromSeconds(4)).WithInFlight(4).WithRate(50)
            .WithBreaker(b => { b.FailureRatio = 0.5; b.MinimumThroughput = 4; b.BreakDuration = TimeSpan.FromSeconds(10); })
            .WithLogging(l => l.WithLevel(LogLevel.Warning).WithKind(FathomLogKind.Wire, LogLevel.Error))
            .Scope("dc-a", dc => dc
                .WithInterval(TimeSpan.FromSeconds(1))
                .Variable("system")
                .Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(3)))
                .Target("core-1", "10.0.0.1")
                .Target("core-2", "10.0.0.2", t => t.WithCommunity("private").WithChannel(c => c.WithInFlight(1).WithRate(5).WithDeadline(TimeSpan.FromSeconds(2)))))
            .Scope("dc-b", dc => dc
                .WithRetries(0).WithTimeout(TimeSpan.FromMilliseconds(500)).WithBreaker(b => b.FailureRatio = 0.9)
                .WithLogging(l => l.WithLevel(LogLevel.Debug))
                .Target("edge-1", "10.0.1.1", t => t.WithVersion(SnmpVersion.V3).WithUser("ops").WithInterval(TimeSpan.FromSeconds(3)))))
        .Target("vault", "10.0.0.9", t => t.WithCommunity("vault-ro").WithChannel(c => c.WithDeadline(TimeSpan.FromSeconds(2)).WithRate(1)))
        .Receiver("traps", r => r.WithBind("127.0.0.1:0").WithBuffer(256))
        .Environment("lab", e => e.Variable("sysUpTime.0", v => v.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromSeconds(1))))
        .Watch("counters", w => w.Rule("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 1000", LogLevel.Warning, "busy port"));

    [Fact]
    public void The_reach_words_cascade_and_the_nearest_wins()
    {
        using FathomContext context = FathomContext.From(Configuration());
        FathomEnvironments root = context.Environments;

        SnmpTarget coreOne = root.Targets["core-1"].Target;                                         // says nothing: the environment's words
        FathomTargetResilience coreOneWords = root.Targets["core-1"].Resilience;
        Assert.Equal(TimeSpan.FromSeconds(1), coreOne.Timeout);
        Assert.Equal(1, coreOne.Retries);
        Assert.Equal(TimeSpan.FromSeconds(4), coreOneWords.Deadline);
        Assert.Equal(4, coreOneWords.InFlight);
        Assert.Equal(50, coreOneWords.Rate);
        Assert.Equal(0.5, coreOneWords.Breaker!.FailureRatio);
        Assert.Equal(4, coreOneWords.Breaker.MinimumThroughput);
        Assert.Equal(FathomCircuit.Closed, ((FathomTargetNode)root.Targets["core-1"]).Circuit);       // and they reached its channel: the tree's wire has the breaker

        SnmpTarget coreTwo = root.Targets["core-2"].Target;                                         // its own channel words win
        FathomTargetResilience coreTwoWords = root.Targets["core-2"].Resilience;
        Assert.Equal(1, coreTwoWords.InFlight);
        Assert.Equal(5, coreTwoWords.Rate);
        Assert.Equal(TimeSpan.FromSeconds(2), coreTwoWords.Deadline);
        Assert.Equal(TimeSpan.FromSeconds(1), coreTwo.Timeout);                             // what it left unsaid is still the environment's
        Assert.Equal("private", coreTwo.Community.Reveal());

        SnmpTarget edge = root.Targets["edge-1"].Target;                                            // dc-b's words, over the environment's
        Assert.Equal(0, edge.Retries);
        Assert.Equal(TimeSpan.FromMilliseconds(500), edge.Timeout);
        Assert.Equal(0.9, root.Targets["edge-1"].Resilience.Breaker!.FailureRatio);
        Assert.Equal(SnmpVersion.V3, edge.Version);
        Assert.Equal("ops", edge.User!.UserName);
        Assert.Equal(AuthProtocol.HmacSha1, edge.User.Auth);
        Assert.Equal(PrivProtocol.Aes128, edge.User.Priv);
    }

    [Fact]
    public void The_cadence_lands_on_the_node_and_the_branch_keeps_its_own_word()
    {
        using FathomContext context = FathomContext.From(Configuration());
        FathomEnvironment lab = context.Environments["lab"];

        Assert.Equal(TimeSpan.FromSeconds(2), lab.PollOverrides!.Interval);
        Assert.Equal(TimeSpan.FromSeconds(1), lab.PollOverrides.Stagger);
        Assert.Equal(TimeSpan.FromSeconds(1), lab.Scopes["dc-a"].PollOverrides!.Interval);
        Assert.Equal(TimeSpan.FromSeconds(3), lab.Targets["edge-1"].PollOverrides!.Interval);

        IFathomTargetNode coreOne = lab.Targets["core-1"];
        Assert.Equal(4, coreOne.Variables.Count);                                            // lab's two objects and dc-a's two branches reached it
        ISnmpVariableScope ifTable = coreOne.Variables.Single(branch => branch.Branch.Name == "ifTable");
        Assert.Equal(TimeSpan.FromSeconds(3), ifTable.PollOverrides!.Interval);
        Assert.Null(coreOne.Variables.Single(branch => branch.Branch.Name == "system").PollOverrides?.Interval);

        // A plan with no cadence of its own arriving at the ifTable branch takes the branch's word over dc-a's over the environment's.
        FathomPollPlan plan = new FathomPollPlan([context.Mib.Reference("ifInOctets")], TimeSpan.FromMinutes(5))
            .With(lab.PollOverrides).With(lab.Scopes["dc-a"].PollOverrides).With(coreOne.PollOverrides);
        Assert.Equal(TimeSpan.FromSeconds(3), ifTable.Refine(plan).Interval);
        // A variable's own cadence passes every one of them untouched.
        FathomPollPlan fixedPlan = new FathomPollPlan([context.Mib.Reference("ifInOctets")], TimeSpan.FromMinutes(5)) { IntervalFixed = true };
        Assert.Equal(TimeSpan.FromMinutes(5), ifTable.Refine(fixedPlan.With(lab.PollOverrides).With(lab.Scopes["dc-a"].PollOverrides)).Interval);
    }

    [Fact]
    public void A_breaker_named_without_settings_is_still_a_breaker()
    {
        // The word alone means "a breaker, with the defaults" -- it must not depend on a configure delegate.
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab.WithBreaker());

        Assert.NotNull(configuration.Environments["lab"].Breaker);
    }

    [Fact]
    public void A_profile_is_minted_with_its_own_words_and_is_not_polled()
    {
        using FathomContext context = FathomContext.From(Configuration());

        SnmpTarget vault = context.Channels.Create("vault").Target;
        Assert.Equal("vault-ro", vault.Community.Reveal());
        Assert.Equal(["vault"], context.Environments[FathomConfiguration.DefaultEnvironment].Targets.Select(target => target.Name));   // a top-level target is the default environment's
        Assert.Equal(context.Channels.Create("vault").Target, context.Services.GetRequiredKeyedService<ISnmpChannel>("vault").Target);   // the keyed service is the same device
    }

    [Fact]
    public void Logging_words_become_the_hosts_filter_rules_by_category()
    {
        using FathomContext context = FathomContext.From(Configuration());
        LoggerFilterOptions filters = context.Services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value;

        Assert.Contains(filters.Rules, rule => rule.CategoryName == "Fathom.Reads.lab" && rule.LogLevel == LogLevel.Warning);
        Assert.Contains(filters.Rules, rule => rule.CategoryName == "Fathom.Wire.lab" && rule.LogLevel == LogLevel.Error);
        Assert.Contains(filters.Rules, rule => rule.CategoryName == "Fathom.Polls.lab.dc-b" && rule.LogLevel == LogLevel.Debug);
    }

    [Fact]
    public void The_watch_and_its_rule_and_the_receiver_are_the_configurations()
    {
        using FathomContext context = FathomContext.From(Configuration());

        Assert.NotNull(context.Plane);                                                       // the configuration pulls, so there is a plane
        FathomWatchOptions watch = context.Options.Watches["counters"];
        SnmpVariableOptions counters = context.Options.Environments["lab"].Variables.Single(v => v.Objects[0] == "sysUpTime.0");
        Assert.Equal(["sysUpTime.0", "ifInOctets.1"], counters.Objects);
        Assert.Equal(TimeSpan.FromSeconds(1), counters.Interval);
        Assert.Equal("busy port", Assert.Single(watch.Rules).Message);
        Assert.Equal(256, context.Options.Receivers["traps"].Buffer);
    }

    [Fact]
    public void The_fluent_configuration_and_the_file_are_one_graph()
    {
        FathomConfiguration written = Configuration();
        FathomConfiguration rebound = FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(written));

        Assert.Equal(FathomConfiguration.ToJson(written), FathomConfiguration.ToJson(rebound));   // through a dictionary and back: nothing lost
        Assert.Equal(
            FathomConfiguration.Declared(written).Select(t => t.ToString()),
            FathomConfiguration.Declared(rebound).Select(t => t.ToString()));
    }
}
