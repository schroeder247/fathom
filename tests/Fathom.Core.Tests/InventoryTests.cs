// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An environment's targets are a set, and the identity is the conversation and the name.</b> A target is
/// where it is reached, which version it speaks, which credential it answers to and what it is called — never
/// its timing words. The same target declared twice in one address space is one target, composed once, on one
/// channel, however many places in the configuration happened to name it; two names on one device are two targets,
/// each reachable by its name; a row that names nothing joins the target already at its conversation. The same
/// address in two environments is two devices.
/// </summary>
/// <remarks>
/// <para>
/// It was not. Three rows naming one box built three nodes over three channels and polled it three times, and
/// every one of them reported the same values — so nothing downstream could tell there was a problem, and the
/// only symptom was a device complaining about load.
/// </para>
/// <para>
/// This is what makes a declarative inventory possible at all: a range that explodes into rows, a discovery
/// service, and a hand-written row may all name the same device without anyone reconciling them, because
/// naming it twice and naming it once mean the same thing.
/// </para>
/// </remarks>
public sealed class InventoryTests
{
    /// <summary>One device, named in two scopes and again at the environment: one node, one conversation.</summary>
    [Fact]
    public void One_device_declared_in_several_places_is_composed_once()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .Scope("east", east => east.Target("core-1", "10.0.0.1"))
            .Scope("west", west => west.Target("core-1", "10.0.0.1"))
            .Target("core-1", "10.0.0.1"));

        using FathomContext context = FathomContext.From(configuration);

        Assert.Single(context.Environments);
        Assert.Equal("core-1", Assert.Single(context.Environments.Targets).Name);
    }

    /// <summary>
    /// <b>And two that differ in the conversation are two targets, deliberately.</b> A second credential against
    /// one agent — Cisco's <c>community@vlan</c> is exactly that — or a second port on one host is a second
    /// conversation the operator meant. Two rows that differ only in a timing word are one device with one word
    /// too many, and the first declared wins.
    /// </summary>
    [Theory]
    [InlineData("Community", 2)]
    [InlineData("Port", 2)]
    [InlineData("Version", 2)]
    [InlineData("Retries", 1)]
    public void Two_that_differ_in_the_conversation_stay_two_and_two_that_differ_in_timing_are_one(string difference, int expected)
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .Target("core-1", "10.0.0.1")
            .Target("core-1", difference == "Port" ? "10.0.0.1:1161" : "10.0.0.1", t =>
            {
                if (difference == "Community") t.WithCommunity("other");
                if (difference == "Version") t.Version = SnmpVersion.V1;
                if (difference == "Retries") t.WithChannel(c => c.Retries = 9);
            }));

        using FathomContext context = FathomContext.From(configuration);

        Assert.Equal(expected, context.Environments.Count);
    }

    /// <summary>The same address in two environments is two devices: an environment is an address space.</summary>
    [Fact]
    public void The_same_address_in_two_environments_is_two_devices()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme.Target("core-1", "10.0.0.1"))
            .Environment("globex", globex => globex.Target("core-1", "10.0.0.1"));

        using FathomContext context = FathomContext.From(configuration);

        Assert.Equal(2, context.Environments.Count);
        Assert.Single(context.Environments["acme"]);
        Assert.Single(context.Environments["globex"]);
    }

    /// <summary>
    /// The collapse happens after the policies have spoken, so two rows differing only in what a policy sets are
    /// one target — the policy settles them into the same conversation before anything compares them.
    /// </summary>
    [Fact]
    public void Rows_a_policy_settles_the_same_way_are_one_target()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Policy("settle", p => p.Where("Name.StartsWith(\"core-\")").Modify(s => s.Community = "settled"))
            .Environment("lab", lab => lab
                .Target("core-1", "10.0.0.1", t => t.WithCommunity("one"))
                .Target("core-1", "10.0.0.1", t => t.WithCommunity("another")));

        using FathomContext context = FathomContext.From(configuration);

        Assert.Single(context.Environments);
        Assert.Equal("settled", Assert.Single(context.Environments.Targets.Select(node => node.Target)).Community.Reveal());
    }

    /// <summary>
    /// A device keeps the place it was first declared, so provenance stays deterministic: the walk is ordered,
    /// and a later duplicate never moves what is already composed.
    /// </summary>
    [Fact]
    public void A_device_keeps_the_place_it_was_first_declared()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .Scope("east", east => east.Target("core-1", "10.0.0.1"))
            .Scope("west", west => west.Target("core-1", "10.0.0.1")));

        using FathomContext context = FathomContext.From(configuration);

        Assert.Single(context.Environments["lab"].Scopes["east"]);
        Assert.Empty(context.Environments["lab"].Scopes["west"]);
    }

    /// <summary>
    /// <b>A name is part of what a target is.</b> Two targets the configuration names differently are two targets,
    /// even on one address: two views of one agent (one watching the system group, one the interfaces) are
    /// what an operator meant, and each is reachable by the name the configuration gave it. Collapsing them by
    /// address silently lost the later one — its name, its variables, its watches.
    /// </summary>
    [Fact]
    public void Two_names_on_one_address_in_different_scopes_are_two_targets_each_reachable_by_its_name()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .Scope("a", a => a.Target("ta", "127.0.0.1:20161"))
            .Scope("b", b => b.Target("tb", "127.0.0.1:20162"))
            .Scope("c", c => c.Target("tc", "127.0.0.1:20161")));

        using FathomContext context = FathomContext.From(configuration);

        Assert.Equal(["ta", "tb", "tc"], context.Environments.Targets.Select(node => node.Name));
        Assert.True(context.Environments.TryGet("tc", out ISnmpTargetNode? tc));
        Assert.Equal("127.0.0.1:20161", tc.Target.EndPoint.ToString());
        Assert.Single(context.Environments["lab"].Scopes["c"]);
        Assert.Equal(["ta", "tb", "tc"], FathomConfiguration.Targets(configuration).Select(target => target.Name));
    }

    /// <summary>And within one scope, the same: three names on one address are three targets.</summary>
    [Fact]
    public void Two_names_on_one_address_in_one_scope_are_two_targets()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .Target("system-view", "10.0.0.1", t => t.Variable("system"))
            .Target("ports-view", "10.0.0.1", t => t.Variable("ifTable")));

        using FathomContext context = FathomContext.From(configuration);

        Assert.Equal(["system-view", "ports-view"], context.Environments.Targets.Select(node => node.Name));
        Assert.Equal("1.3.6.1.2.1.2.2", Assert.Single(context.Environments.Targets["ports-view"].Variables).Branch.Oid.ToString());
    }

    /// <summary>
    /// A row that names nothing — a discovered address, a row with only an <c>Address</c> — is the device by its
    /// conversation alone, so it joins a target already declared there instead of polling it a second time.
    /// That is the reconciliation a declarative inventory relies on, and the name it keeps is the one an
    /// operator gave.
    /// </summary>
    [Fact]
    public void A_row_that_names_nothing_is_the_target_declared_at_its_address()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab =>
        {
            lab.Target("core-1", "10.0.0.1");
            lab.Targets.Add(new SnmpTargetOptions { Address = "10.0.0.1" });
            lab.Targets.Add(new SnmpTargetOptions { Address = "10.0.0.1", Name = "10.0.0.1" });
        });

        using FathomContext context = FathomContext.From(configuration);

        Assert.Equal("core-1", Assert.Single(context.Environments.Targets).Name);
    }

    // ── a source of devices, rather than a device ──────────────────────────────────────────────────

    /// <summary>Poll until a sweep has resolved: discovery runs off the composition, not inside it.</summary>
    private static async Task<bool> Until(Func<bool> condition)
    {
        for (int i = 0; i < 200; i++)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }

        return condition();
    }

    /// <summary>
    /// <b>A swept range explodes into individually addressable devices, and the labels come with them.</b>
    /// A sweep produces addresses, and an address says nothing about what a device is for — so without a
    /// label there is no way to say "the ones we found in the branches", only "the ones whose address starts
    /// with", which is the network's accident rather than anyone's intent.
    /// </summary>
    [Fact]
    public async Task A_swept_range_explodes_into_devices_that_carry_the_sources_labels()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .Scope("branch", branch => branch.Discover("10.99.7.0/29", d => d.WithTags("candidate", "branch"))));

        using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();

        // a /29 is eight addresses; the network and broadcast ones are not hosts
        Assert.True(await Until(() => context.Environments.Targets.Count == 6), "the sweep did not resolve");
        Assert.Contains(context.Environments.Targets, target => target.Name == "10.99.7.1");
        Assert.All(context.Environments.Targets.Select(node => node.Target), target => Assert.Equal(["branch", "candidate"], target.Tags.Keys.Order(StringComparer.Ordinal)));

        await context.StopAsync();
    }

    /// <summary>
    /// And the labels are what make the range selectable afterwards — by a watch, by a policy, or by a view at
    /// run time — without anyone naming one of its members, which is the whole point of exploding a range.
    /// </summary>
    [Fact]
    public async Task A_swept_range_is_selectable_by_its_label()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Target("core-1", "10.0.0.1", t => t.WithTags("core"))
                .Scope("branch", branch => branch.Discover("10.99.7.0/30", d => d.WithTags("candidate"))))
            .Watch("probe", w => w.WithObjects("sysUpTime.0").Where("Tags.ContainsKey(\"candidate\")"));

        using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();

        Assert.True(await Until(() => context.Environments.Where(t => t.Tags.ContainsKey("candidate")).Count == 2), "the sweep did not resolve");
        Assert.Equal(
            ["10.99.7.1", "10.99.7.2"],
            context.Environments.Where(t => t.Tags.ContainsKey("candidate")).Targets.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Contains("probe", context.Environments.Targets["10.99.7.1"].Watches);
        Assert.DoesNotContain("probe", context.Environments.Targets["core-1"].Watches);

        await context.StopAsync();
    }
}
