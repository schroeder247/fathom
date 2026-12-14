// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The ask: a watch is a data collection rule.</b> What to collect and how often, declared once by name,
/// and in force wherever it is assigned, wherever its own <c>When</c> selects, and everywhere when neither is
/// said. Its cadence is the item's: the tree's words are the default for a watch that names none.
/// </summary>
public sealed class WatchTests
{
    private static FathomConfiguration Estate() => new FathomConfiguration()
        .Environment("lab", lab => lab
            .Scope("dc-a", dc => dc
                .Target("core-1", "10.0.0.1", t => t.WithTags("core", "dc-a"))
                .Target("core-2", "10.0.0.2", t => t.WithTags("core", "dc-a", "poe")))
            .Scope("east", east => east
                .Target("edge-1", "10.1.0.9", t => t.WithTags("edge")))
            .Scope("west", west => west.Target("core-9", "192.168.4.4", t => t.WithTags("core", "dc-b"))));

    private static SnmpTarget Named(FathomConfiguration configuration, string name)
        => FathomConfiguration.Targets(configuration).Single(target => target.Name == name);

    // ── a label is the open end of the grammar ─────────────────────────────────────────────────────

    /// <summary>A tag survives composition onto the target itself, which is what lets a condition select on a fact no address or name encodes.</summary>
    [Fact]
    public void A_tag_reaches_the_target_it_was_written_on()
    {
        Assert.Equal(["core", "dc-a", "poe"], Named(Estate(), "core-2").Tags.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(FathomConfiguration.Targets(new FathomConfiguration().Environment("lab", lab => lab.Target("bare", "10.0.0.5"))).Single().Tags);
    }

    /// <summary>
    /// <b>A set, so a label is on a device or it is not.</b> Stating one twice says nothing more than stating
    /// it once, and no order between labels means anything — so two targets tagged the same in different
    /// orders are one target, and must hash alike or a dictionary keyed by target loses one of them.
    /// </summary>
    [Fact]
    public void Tags_are_a_set_and_carry_no_order()
    {
        SnmpTarget one = Named(new FathomConfiguration().Environment("lab", lab => lab.Target("a", "10.0.0.1", t => t.WithTags("core", "poe"))), "a");
        SnmpTarget same = Named(new FathomConfiguration().Environment("lab", lab => lab.Target("a", "10.0.0.1", t => t.WithTags("poe", "core", "core"))), "a");
        SnmpTarget other = Named(new FathomConfiguration().Environment("lab", lab => lab.Target("a", "10.0.0.1", t => t.WithTags("core"))), "a");

        Assert.Equal(one, same);
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(one, other);
        Assert.Contains("Tags = [core, poe]", one.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>A label may carry a value, and a condition reads it without throwing.</b> <c>site=dc-a</c> is how
    /// <c>az … --tags</c> spells it and how Azure Resource Graph asks for it. Over a fleet where most devices
    /// have no <c>site</c> at all, an indexer would throw for every one of them; <see cref="SnmpTarget.Tag"/>
    /// answers <see langword="null"/> instead, so the condition simply does not hold.
    /// </summary>
    [Fact]
    public void A_label_with_a_value_is_read_by_key_and_absent_reads_as_no_match()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Target("a", "10.0.0.1", t => t.WithTags("site=dc-a", "role=core"))
                .Target("b", "10.0.0.2", t => t.WithTags("site=dc-b"))
                .Target("c", "10.0.0.3", t => t.WithTags("poe")))
            .Policy("a-only", p => p.Where("Tag(\"site\") == \"dc-a\"").Modify(s => s.Community = "a-only"))
            .Policy("sited", p => p.Where("Tag(\"site\") != null").Modify(s => s.Retries = 9));

        Assert.Equal("a-only", Named(configuration, "a").Community.Reveal());
        Assert.NotEqual("a-only", Named(configuration, "b").Community.Reveal());
        Assert.NotEqual("a-only", Named(configuration, "c").Community.Reveal());          // no site at all: not a throw, not a match
        Assert.Equal(9, Named(configuration, "a").Retries);
        Assert.Equal(9, Named(configuration, "b").Retries);
        Assert.NotEqual(9, Named(configuration, "c").Retries);

        Assert.Equal("dc-a", Named(configuration, "a").Tag("site"));
        Assert.Equal("", Named(configuration, "c").Tag("poe"));
        Assert.Null(Named(configuration, "c").Tag("site"));
        Assert.Contains("Tags = [role=core, site=dc-a]", Named(configuration, "a").ToString(), StringComparison.Ordinal);
    }

    // ── where a watch is in force ──────────────────────────────────────────────────────────────────

    /// <summary>A watch assigned nowhere and selecting nothing is in force at every device.</summary>
    [Fact]
    public async Task A_watch_assigned_nowhere_is_in_force_everywhere()
    {
        await using FathomContext context = FathomContext.From(Estate().Watch("system", w => w.WithObjects("sysUpTime.0")));

        Assert.All(context.Environments, node => Assert.Contains("system", node.Watches));
        Assert.Equal(4, context.Plane!.Leaves);                                              // one poll per device
    }

    /// <summary>A watch's own selection puts it in force at the devices it selects, wherever the tree put them.</summary>
    [Fact]
    public async Task A_watch_selects_its_own_devices_by_condition()
    {
        await using FathomContext context = FathomContext.From(Estate()
            .Watch("core-ifs", w => w.WithObjects("ifInOctets.1").Where("Tag(\"core\") != null")));

        Assert.Contains("core-ifs", context.Environments.Targets["core-1"].Watches);
        Assert.Contains("core-ifs", context.Environments.Targets["core-9"].Watches);                 // the other branch entirely
        Assert.DoesNotContain("core-ifs", context.Environments.Targets["edge-1"].Watches);
        Assert.Equal(3, context.Plane!.Leaves);
    }

    /// <summary>Assigned at a node, a watch is in force beneath that node — and only there.</summary>
    [Fact]
    public async Task A_watch_assigned_at_a_scope_is_in_force_beneath_it_only()
    {
        FathomConfiguration configuration = Estate().Watch("dc-a-only", w => w.WithObjects("sysUpTime.0"));
        configuration.Environments["lab"].Scopes["dc-a"].Watches.Add("dc-a-only");
        await using FathomContext context = FathomContext.From(configuration);

        Assert.Contains("dc-a-only", context.Environments.Targets["core-1"].Watches);
        Assert.Contains("dc-a-only", context.Environments.Targets["core-2"].Watches);
        Assert.DoesNotContain("dc-a-only", context.Environments.Targets["edge-1"].Watches);
        Assert.DoesNotContain("dc-a-only", context.Environments.Targets["core-9"].Watches);
        Assert.Equal(2, context.Plane!.Leaves);
    }

    /// <summary>The same, said in the chain: <c>.Watch("name")</c> at a scope or a target is the association.</summary>
    [Fact]
    public async Task An_association_is_a_word_in_the_path()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Watch("system", w => w.WithObjects("sysUpTime.0"))
            .Watch("ports", w => w.WithObjects("ifInOctets.1"))
            .Environment("lab", lab => lab
                .Scope("hq", hq => hq.WithWatches("ports").Target("core-1", "10.0.0.1").Target("sw-1", "10.0.0.2"))
                .Target("edge-1", "10.1.0.9", t => t.WithWatches("ports"))
                .Target("edge-2", "10.1.0.10")));

        Assert.Equal(["ports", "system"], context.Environments.Targets["core-1"].Watches.Order(StringComparer.Ordinal));
        Assert.Equal(["ports", "system"], context.Environments.Targets["edge-1"].Watches.Order(StringComparer.Ordinal));
        Assert.Equal(["system"], context.Environments.Targets["edge-2"].Watches.Order(StringComparer.Ordinal));
        Assert.Equal(4 + 3, context.Plane!.Leaves);                                          // system everywhere, ports at three
    }

    /// <summary>A watch assigned somewhere is not in force everywhere: naming a node is what narrows it.</summary>
    [Fact]
    public async Task Assigning_a_watch_anywhere_takes_it_out_of_force_everywhere_else()
    {
        FathomConfiguration configuration = Estate().Watch("narrow", w => w.WithObjects("sysUpTime.0"));
        configuration.Environments["lab"].Scopes["west"].Watches.Add("narrow");
        await using FathomContext context = FathomContext.From(configuration);

        Assert.DoesNotContain("narrow", context.Environments.Targets["core-1"].Watches);
        Assert.Contains("narrow", context.Environments.Targets["core-9"].Watches);
    }

    /// <summary>An association names a watch the configuration declares, or it is a typo refused where it is.</summary>
    [Fact]
    public void Naming_an_undeclared_watch_is_refused_where_it_is()
    {
        FathomConfiguration configuration = Estate();
        configuration.Environments["lab"].Scopes["west"].Watches.Add("ghost");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary(configuration)));

        Assert.Contains("Fathom:Environments:lab:Scopes:west:Watches", refused.Message, StringComparison.Ordinal);
        Assert.Contains("ghost", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The same selection written as a lambda selects identically through the container, and is refused where only a configuration can be carried.</summary>
    [Fact]
    public async Task A_lambda_selection_composes_through_the_container_and_is_refused_by_a_configuration()
    {
        FathomConfiguration configuration = Estate().Watch("core-ifs", w => w.WithObjects("ifInOctets.1").Where(t => t.Tags.ContainsKey("core")));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(configuration));
        Assert.Contains("Fathom:Watches:core-ifs:Where", refused.Message, StringComparison.Ordinal);

        await using FathomContext context = FathomContext.From(new Dictionary<string, object?>(), services => services.AddFathom(snmp =>
        {
            foreach ((string name, FathomEnvironmentOptions environment) in configuration.Environments) snmp.Environments[name] = environment;
            foreach ((string name, FathomWatchOptions watch) in configuration.Watches) snmp.Watches[name] = watch;
        }));
        Assert.Contains("core-ifs", context.Environments.Targets["core-1"].Watches);
        Assert.DoesNotContain("core-ifs", context.Environments.Targets["edge-1"].Watches);
    }

    // ── the cadence ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The watch's own cadence wins over the tree's.</b> The tree's words are the default for a watch that
    /// names none — the device's polling interval is the default for a sensor with no word of its own.
    /// </summary>
    [Fact]
    public void A_watch_with_a_cadence_polls_at_it_and_one_without_takes_the_trees_word()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Watch("own", w => w.WithInterval(TimeSpan.FromSeconds(30)).WithObjects("sysUpTime.0"))
            .Watch("inherits", w => w.WithObjects("sysName.0"))
            .Environment("lab", lab => lab.WithInterval(TimeSpan.FromSeconds(7)).Target("core-1", "10.0.0.1"));
        using FathomContext context = FathomContext.From(configuration);
        FathomPollOverrides? tree = context.Environments["lab"].PollOverrides;

        FathomPollPlan own = Plan(context, "own");
        FathomPollPlan inherits = Plan(context, "inherits");
        Assert.True(own.IntervalFixed);
        Assert.Equal(TimeSpan.FromSeconds(30), own.With(tree).Interval);                     // the watch's word, at every level
        Assert.False(inherits.IntervalFixed);
        Assert.Equal(TimeSpan.FromSeconds(7), inherits.With(tree).Interval);                 // the tree's word, for a watch that has none
        Assert.Equal(TimeSpan.FromMinutes(1), inherits.Interval);                            // and a minute where the tree says nothing either
    }

    private static FathomPollPlan Plan(FathomContext context, string watch)
        => FathomEnvironmentComposition.Watches(context.Options, context.Mib).Single(w => w.Name == watch).Plan;

    // ── a view is not a place ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A selection at run time is <c>Where</c> on the tree — LINQ, not configuration. The view keeps the nodes
    /// that were already there, so a read through it reaches the target on the channel it already had — and
    /// disposing the view disposes nothing, because a view owns nothing.
    /// </summary>
    [Fact]
    public async Task A_view_narrows_to_the_nodes_that_were_already_there_and_owns_none_of_them()
    {
        using FathomContext context = FathomContext.From(Estate());

        IFathomScope cores = context.Environments.Where(t => t.Tags.ContainsKey("core"));
        Assert.Equal(["core-1", "core-2", "core-9"], cores.Targets.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Same(context.Environments.Targets["core-1"], cores["core-1"]);

        await cores.DisposeAsync();
        Assert.Same(context.Environments.Targets["core-1"], context.Environments["lab"].Scopes["dc-a"]["core-1"]);   // still there, still the same node
    }

    /// <summary>
    /// A text predicate reads a tag with <c>Tag(name)</c>: a lookup on the tag map itself is refused by Dynamic LINQ, which
    /// admits a dictionary's lookups only on the BCL's mutable and read-only dictionaries, and the refusal says the word.
    /// </summary>
    [Fact]
    public async Task A_text_predicate_that_looks_up_the_tag_map_is_refused_naming_Tag()
    {
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using FathomContext context = FathomContext.From(Estate()
                .Watch("core-ifs", w => w.WithObjects("ifInOctets.1").Where("Tags.ContainsKey(\"core\")")));
        });

        Assert.Contains("'Tags.ContainsKey(\"core\")' is not a predicate over a target", refused.Message, StringComparison.Ordinal);
        Assert.Contains("read a tag with Tag(\"name\")", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A configuration and a chain settle a device identically, whichever face wrote the watches and the policies.</summary>
    [Fact]
    public void Sibling_definitions_settle_the_same_way_whichever_face_wrote_them()
    {
        FathomConfiguration chained = new FathomConfiguration()
            .Policy("b-second", p => p.Where("Tag(\"t\") != null").Modify(s => s.Community = "second"))
            .Policy("a-first", p => p.Where("Tag(\"t\") != null").Modify(s => s.Community = "first"))
            .Environment("lab", lab => lab.Target("t", "10.0.0.1", t => t.WithTags("t")));

        FathomConfiguration bound = FathomConfiguration.Bind(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Policies:b-second:When"] = "Tag(\"t\") != null",
                    ["Policies:b-second:Set:Community"] = "second",
                    ["Policies:a-first:When"] = "Tag(\"t\") != null",
                    ["Policies:a-first:Set:Community"] = "first",
                    ["Environments:lab:Targets:0:Name"] = "t",
                    ["Environments:lab:Targets:0:Address"] = "10.0.0.1",
                    ["Environments:lab:Targets:0:Tags:t"] = "",
                }).Build());

        Assert.Equal(Named(bound, "t").Community.Reveal(), Named(chained, "t").Community.Reveal());
    }
}
