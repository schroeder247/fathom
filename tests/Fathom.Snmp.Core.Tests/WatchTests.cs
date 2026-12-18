// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What is pulled, and what is watched.</b> A variable is what a level pulls: said on an environment, a scope
/// or a target, it is pulled at every target beneath, the levels adding up going down; its cadence is its own, the
/// tree's words the default for one that names none. A watch is a named subscription to what was pulled: which
/// samples, the sinks they feed, the rules on them. A watch never polls, so naming one changes no poll.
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
            .Policy("sited", p => p.Where("Tag(\"site\") != null").Modify(s => s.Retries = 9))
            .Environment("lab", lab => lab.Assign("a-only", "sited"));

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

    // ── what is pulled ─────────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<string> Pulled(FathomContext context, string target)
        => [.. context.Environments.Targets[target].Pulls.Select(pull => pull.Name).Order(StringComparer.Ordinal)];

    /// <summary>A variable said at a level is pulled at every target beneath it, and nowhere else: nothing is in force everywhere.</summary>
    [Fact]
    public async Task A_variable_is_pulled_beneath_the_level_that_says_it_and_only_there()
    {
        FathomConfiguration configuration = Estate();
        configuration.Environments["lab"].Scopes["dc-a"].Variable("sysUpTime.0");
        await using FathomContext context = FathomContext.From(configuration);

        Assert.Equal(["sysUpTime.0"], Pulled(context, "core-1"));
        Assert.Equal(["sysUpTime.0"], Pulled(context, "core-2"));
        Assert.Empty(Pulled(context, "edge-1"));
        Assert.Empty(Pulled(context, "core-9"));
        Assert.Equal(2, context.Plane!.Leaves);                                              // one poll per device that pulls
    }

    /// <summary>The levels add up going down: what the environment pulls, what the scope adds, what the device adds.</summary>
    [Fact]
    public async Task Variables_add_up_going_down()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab
                .Variable("sysUpTime.0")
                .Scope("hq", hq => hq.Variable("ifInOctets.1").Target("core-1", "10.0.0.1").Target("sw-1", "10.0.0.2"))
                .Target("edge-1", "10.1.0.9", t => t.Variable("ifInOctets.1"))
                .Target("edge-2", "10.1.0.10")));

        Assert.Equal(["ifInOctets.1", "sysUpTime.0"], Pulled(context, "core-1"));
        Assert.Equal(["ifInOctets.1", "sysUpTime.0"], Pulled(context, "edge-1"));
        Assert.Equal(["sysUpTime.0"], Pulled(context, "edge-2"));
        Assert.Equal(4 + 3, context.Plane!.Leaves);                                          // system at four, ports at three
    }

    /// <summary>
    /// <b>A device says what is in force there and which level put it there</b>: each variable by the level that
    /// declared it or the policy that appended it, each policy by the nearest level that assigns it, an observed policy
    /// as armed. One record, decided when the tree was composed.
    /// </summary>
    [Fact]
    public async Task A_device_says_what_is_in_force_there_and_who_put_it_there()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Policy("deep", p => p.Where("Name == \"core-1\"").Append(a => a.Variables.Add(new SnmpVariableOptions { Name = "neighbours", Objects = { "lldpRemTable" } })))
            .Policy("flapping", p => p.Observing("Object.Name == \"ifOperStatus.1\" && Value == 2").Audit("port 1 is flapping"))
            .Environment("lab", lab => lab
                .Variable("sysUpTime.0")
                .Assign("deep")
                .Scope("hq", hq => hq
                    .Assign("flapping")
                    .Target("core-1", "10.0.0.1", t => t.Variable("ifInOctets.1")))));

        IReadOnlyList<FathomInForce> inForce = context.Environments.Targets["core-1"].InForce;

        Assert.Equal(
            ["Variable sysUpTime.0 at environment lab", "Variable ifInOctets.1 at target row", "Variable neighbours at policy deep",
             "Policy deep at environment lab", "Policy flapping at scope lab/hq"],
            inForce.Select(entry => $"{entry.Kind} {entry.Name} at {entry.AssignedAt}"));
        Assert.Equal(["lldpRemTable"], inForce[2].Objects);
        Assert.True(inForce[4].Armed);
        Assert.False(inForce[3].Armed);
    }

    /// <summary>Said again nearer with its own cadence, the same object is re-paced there, not pulled twice.</summary>
    [Fact]
    public async Task A_nearer_variable_repaces_the_same_object()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab
                .Variable("ifTable", v => v.WithInterval(TimeSpan.FromMinutes(1)))
                .Target("core-1", "10.0.0.1", t => t.Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(5))))
                .Target("core-2", "10.0.0.2")));

        FathomPull near = Assert.Single(context.Environments.Targets["core-1"].Pulls);
        Assert.Equal(TimeSpan.FromSeconds(5), near.Interval);
        Assert.Equal(TimeSpan.FromMinutes(1), Assert.Single(context.Environments.Targets["core-2"].Pulls).Interval);
    }

    /// <summary>A configuration that pulls nothing has no plane: there is nothing to subscribe to.</summary>
    [Fact]
    public async Task Nothing_pulled_is_no_plane()
    {
        await using FathomContext context = FathomContext.From(Estate().Watch("all", w => w.Where("Object.Name != null")));

        Assert.Null(context.Plane);
    }

    // ── what is watched ────────────────────────────────────────────────────────────────────────────

    /// <summary>A watch is a view of the plane by name: declaring one adds no poll, and naming one the configuration does not have says which it has.</summary>
    [Fact]
    public async Task A_watch_is_a_named_view_of_the_plane_and_polls_nothing()
    {
        FathomConfiguration pulling = Estate().Environment("lab", lab => lab.Variable("sysUpTime.0"));
        await using FathomContext bare = FathomContext.From(pulling);
        await using FathomContext watched = FathomContext.From(Estate()
            .Environment("lab", lab => lab.Variable("sysUpTime.0"))
            .Watch("cores", w => w.Where("Target.StartsWith(\"core\")")));

        Assert.Equal(bare.Plane!.Leaves, watched.Plane!.Leaves);
        Assert.Equal(4, watched.Plane.Leaves);
        Assert.Contains("cores", watched.Plane.Watches.Keys);
        Assert.NotNull(watched.Plane.Watch("cores"));
        KeyNotFoundException unknown = Assert.Throws<KeyNotFoundException>(() => watched.Plane.Watch("ghost"));
        Assert.Contains("cores", unknown.Message, StringComparison.Ordinal);
    }

    /// <summary>A watch admits the samples its Where holds for; one its Where cannot judge is not admitted, never a fault.</summary>
    [Fact]
    public void A_watch_admits_what_its_where_holds_for()
    {
        FathomWatch cores = Assert.Single(FathomEnvironmentComposition.Watches(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1"))
            .Watch("up", w => w.Where("Object.Name == \"sysUpTime.0\" && Value.ToInt64() > 100"))));

        Assert.True(cores.Admits(Sample("sysUpTime.0", SnmpValue.TimeTicks(500))));
        Assert.False(cores.Admits(Sample("sysUpTime.0", SnmpValue.TimeTicks(5))));
        Assert.False(cores.Admits(Sample("sysName.0", SnmpValue.OctetString("core-1"))));
    }

    private static SnmpVariableSample Sample(string name, SnmpValue value)
    {
        SnmpObjectReference reference = SnmpMib.Default.Reference(name);
        return new SnmpVariableSample(reference, value, DateTimeOffset.UnixEpoch) { Target = "core-1" };
    }

    /// <summary>A watch's Where is a predicate over a sample; one that does not parse is refused by its key at start.</summary>
    [Fact]
    public void A_watch_where_that_does_not_parse_is_refused_by_its_key()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(Estate()
            .Environment("lab", lab => lab.Variable("sysUpTime.0"))
            .Watch("broken", w => w.Where("Object.Nme == 1"))));

        Assert.Contains("Fathom:Watches:broken:Where", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A sink no watch names receives nothing, and the composition says so rather than leave it silent.</summary>
    [Fact]
    public async Task A_sink_no_watch_feeds_is_said()
    {
        await using FathomContext context = FathomContext.From(Estate()
            .Environment("lab", lab => lab.Variable("sysUpTime.0"))
            .Sink("orphan", s => s.WithKind("log")), services => services.AddLogging(logging => logging.AddFakeLogging()));

        _ = context.Environments.Targets;
        FakeLogRecord said = Assert.Single(context.Services.GetRequiredService<FakeLogCollector>().GetSnapshot(), r => r.Id.Id == 1038);
        Assert.Contains("Fathom:Sinks:orphan: no watch feeds it", said.Message, StringComparison.Ordinal);
    }

    /// <summary>A lambda Where composes through the container and is refused where only a configuration can be carried.</summary>
    [Fact]
    public async Task A_lambda_where_composes_through_the_container_and_is_refused_by_a_configuration()
    {
        FathomConfiguration configuration = Estate()
            .Environment("lab", lab => lab.Variable("ifInOctets.1"))
            .Watch("cores", w => w.Where(sample => sample.Target?.StartsWith("core", StringComparison.Ordinal) == true));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(configuration));
        Assert.Contains("Fathom:Watches:cores:Where", refused.Message, StringComparison.Ordinal);

        await using FathomContext context = FathomContext.From(new Dictionary<string, object?>(), services => services.AddFathom(snmp =>
        {
            foreach ((string name, FathomEnvironmentOptions environment) in configuration.Environments) snmp.Environments[name] = environment;
            foreach ((string name, FathomWatchOptions watch) in configuration.Watches) snmp.Watches[name] = watch;
        }));
        Assert.Contains("cores", context.Plane!.Watches.Keys);
    }

    // ── the cadence ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>A variable's own cadence wins over the tree's.</b> The tree's words are the default for one that names
    /// none — the device's polling interval is the default for a sensor with no word of its own.
    /// </summary>
    [Fact]
    public void A_variable_with_a_cadence_polls_at_it_and_one_without_takes_the_trees_word()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromSeconds(7))
                .Variable("sysUpTime.0", v => v.WithInterval(TimeSpan.FromSeconds(30)))
                .Variable("sysName.0")
                .Target("core-1", "10.0.0.1"));
        using FathomContext context = FathomContext.From(configuration);
        IReadOnlyList<FathomPull> pulls = context.Environments.Targets["core-1"].Pulls;

        Assert.Equal(TimeSpan.FromSeconds(30), pulls.Single(pull => pull.Name == "sysUpTime.0").Interval);   // the variable's word
        Assert.Null(pulls.Single(pull => pull.Name == "sysName.0").Interval);                                 // none: the tree's seven seconds
        Assert.Equal(TimeSpan.FromSeconds(7), context.Environments["lab"].PollOverrides?.Interval);
    }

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
                .Policy("cores", p => p.Where("Tags.ContainsKey(\"core\")").Modify(set => set.WithRetries(1)))
                .Environment("lab", e => e.Assign("cores")));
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
            .Environment("lab", lab => lab.Assign("b-second", "a-first").Target("t", "10.0.0.1", t => t.WithTags("t")));

        FathomConfiguration bound = FathomConfiguration.Bind(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Policies:b-second:When"] = "Tag(\"t\") != null",
                    ["Policies:b-second:Set:Community"] = "second",
                    ["Policies:a-first:When"] = "Tag(\"t\") != null",
                    ["Policies:a-first:Set:Community"] = "first",
                    ["Environments:lab:Policies:0"] = "b-second",
                    ["Environments:lab:Policies:1"] = "a-first",
                    ["Environments:lab:Targets:0:Name"] = "t",
                    ["Environments:lab:Targets:0:Address"] = "10.0.0.1",
                    ["Environments:lab:Targets:0:Tags:t"] = "",
                }).Build());

        Assert.Equal(Named(bound, "t").Community.Reveal(), Named(chained, "t").Community.Reveal());
    }
}
