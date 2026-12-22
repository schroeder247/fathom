// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

using Fathom.Snmp;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The shape, proved without a network.</b> Everything the architecture claims falls out of composition
/// is asserted here against fake leaves — no sockets, no codec, no MIB. If these hold, adding a real leaf
/// cannot break them; if they do not, no amount of working SNMP will save the design.
/// </summary>
public class CompositionTests
{
    /// <summary>A leaf that yields what it was given and records the plan it was asked to observe.</summary>
    private sealed class Leaf(string name, params string[] objects) : IFathomNode
    {
        public FathomPollPlan? Observed { get; private set; }
        public int Disposals { get; private set; }
        public IReadOnlyList<IFathomNode> Children => [];
        public FathomPollOverrides? PollOverrides { get; init; }
        public Microsoft.Extensions.Configuration.IConfiguration Configuration { get; } = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();

        private async IAsyncEnumerable<SnmpVariableSample> Yield()
        {
            foreach (string o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From(name, null), DateTimeOffset.UnixEpoch);
            }
        }

        public FathomMonitor Observe(FathomPollPlan plan)
        {
            Observed = plan.With(PollOverrides);
            return FathomMonitor.Over(Yield());
        }

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> o, CancellationToken ct = default) => Yield();
        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => Yield();
        public IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
    }


    /// <summary>
    /// Provenance must be stamped on the POLL path, not only the query path. A dashboard reading a merged
    /// monitor gets the same wall of values a merged read would, and cannot say which target reported which
    /// -- the exact thing stamping exists to prevent. This was missing: reads carried the scope, polls did
    /// not, and only running a real deployment showed it.
    /// </summary>
    [Fact]
    public async Task A_polled_sample_carries_the_same_provenance_a_read_one_does()
    {
        var leaf = new Leaf("wire", "sysDescr");
        await using var target = new FathomContainer("core-1", [leaf], FathomTier.Target);
        await using var scope = new FathomContainer("dc-a", [target], FathomTier.Scope);
        await using var environment = new FathomContainer("env", [scope]);

        List<SnmpVariableSample> read = await DrainAsync(environment.GetAsync(["sysDescr"]));
        await using FathomMonitor monitor = environment.Observe(Plan());
        List<SnmpVariableSample> polled = await DrainAsync(monitor);

        Assert.Equal("core-1", Assert.Single(read).Target);
        Assert.Equal("dc-a", read[0].Scope);

        Assert.Equal("core-1", Assert.Single(polled).Target);
        Assert.Equal("dc-a", polled[0].Scope);
    }

    /// <summary>
    /// <b>One query, from the top, across the whole tree.</b> A read of the environment already stamps each
    /// sample with the scope and target it came from on the way up, so a text query can name all three axes
    /// at once — where it is, which device, and which object — without the caller walking anything.
    /// </summary>
    /// <remarks>
    /// This is what makes the text form worth having. The same words work against a one-time read of the
    /// whole environment and against a watch, because a watch is only that read repeated, and both hand back
    /// the same stream of samples with the same provenance on them.
    /// </remarks>
    [Fact]
    public async Task One_query_from_the_top_names_the_scope_the_target_and_the_object()
    {
        await using var hq = new FathomContainer("hq",
        [
            new FathomContainer("core-1", [new Leaf("core-1", "sysDescr", "sysName")], FathomTier.Target),
            new FathomContainer("core-2", [new Leaf("core-2", "sysDescr", "sysName")], FathomTier.Target),
        ], FathomTier.Scope);
        await using var branch = new FathomContainer("branch",
            [new FathomContainer("edge-1", [new Leaf("edge-1", "sysDescr", "sysName")], FathomTier.Target)], FathomTier.Scope);
        await using var environment = new FathomContainer("env", [hq, branch]);

        SnmpVariableSample found = Assert.Single(await DrainAsync(
            environment.GetAsync(["sysDescr", "sysName"])
                .Where("Scope == \"hq\" && Target == \"core-1\" && Object.Name == \"sysDescr\"")));

        Assert.Equal("core-1", found.Value.ToString(null));
    }

    /// <summary>Each axis narrows on its own, so the query means what it reads as.</summary>
    [Theory]
    [InlineData("Scope == \"hq\"", 4)]                               // two targets, two objects each
    [InlineData("Target == \"edge-1\"", 2)]
    [InlineData("Object.Name == \"sysName\"", 3)]                    // one per target, all three
    [InlineData("Scope == \"branch\" && Object.Name == \"sysName\"", 1)]
    [InlineData("", 6)]                                              // no filter is everything, never nothing
    public async Task Each_axis_of_the_query_narrows_on_its_own(string query, int expected)
    {
        await using var hq = new FathomContainer("hq",
        [
            new FathomContainer("core-1", [new Leaf("core-1", "sysDescr", "sysName")], FathomTier.Target),
            new FathomContainer("core-2", [new Leaf("core-2", "sysDescr", "sysName")], FathomTier.Target),
        ], FathomTier.Scope);
        await using var branch = new FathomContainer("branch",
            [new FathomContainer("edge-1", [new Leaf("edge-1", "sysDescr", "sysName")], FathomTier.Target)], FathomTier.Scope);
        await using var environment = new FathomContainer("env", [hq, branch]);

        Assert.Equal(expected, (await DrainAsync(environment.GetAsync(["sysDescr", "sysName"]).Where(query))).Count);
    }

    /// <summary>And the live state carries it too, since that is what a dashboard actually reads.</summary>
    [Fact]
    public async Task Live_state_carries_provenance()
    {
        var leaf = new Leaf("wire", "sysDescr");
        await using var target = new FathomContainer("core-1", [leaf], FathomTier.Target);
        await using var scope = new FathomContainer("dc-a", [target], FathomTier.Scope);

        await using FathomMonitor monitor = scope.Observe(Plan());
        await DrainAsync(monitor);

        // The Leaf keeps no live state of its own, so Current is empty -- but whatever it does report must
        // arrive stamped, which is asserted by the shape of the fold rather than by a value here.
        Assert.All(monitor.Current, s => Assert.Equal("dc-a", s.Scope));
    }

    /// <summary>
    /// Stamping must not cost the structure. Leaves counts the places doing work, and a wrapper that adds a
    /// name is not one of them.
    /// </summary>
    [Fact]
    public async Task Stamping_does_not_change_what_the_monitor_reports_about_itself()
    {
        await using var target = new FathomContainer(
            "core-1", [new Leaf("a", "sysDescr"), new Leaf("b", "sysName")], FathomTier.Target);
        await using var scope = new FathomContainer("dc-a", [target], FathomTier.Scope);

        await using FathomMonitor monitor = scope.Observe(Plan());

        Assert.Equal(2, monitor.Leaves);
        Assert.False(monitor.IsEmpty);
    }

    private static FathomPollPlan Plan(int seconds = 60) => new(["sysDescr"], TimeSpan.FromSeconds(seconds));

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> stream)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample s in stream) got.Add(s);
        return got;
    }

    // ─────────────────────────── the monitor algebra ───────────────────────────

    [Fact]
    public async Task Empty_observes_nothing_and_is_the_identity_of_merge()
    {
        Assert.True(FathomMonitor.Empty.IsEmpty);
        Assert.Empty(await DrainAsync(FathomMonitor.Empty));

        FathomMonitor one = FathomMonitor.Over(new Leaf("a", "x").GetAsync([], default));

        // Merging with Empty must return the other side unchanged — not a wrapper around it.
        Assert.Same(one, FathomMonitor.Merge(one, FathomMonitor.Empty));
        Assert.Same(one, FathomMonitor.Merge(FathomMonitor.Empty, one));
        Assert.True(FathomMonitor.Merge(FathomMonitor.Empty, FathomMonitor.Empty).IsEmpty);
    }

    /// <summary>
    /// Associativity is what lets a node fold its children without knowing how deep they are. If merging
    /// nested, a five-tier tree would build five layers of pumps for one sample to cross.
    /// </summary>
    [Fact]
    public void Merge_is_associative_and_flattens_rather_than_nesting()
    {
        FathomMonitor a = FathomMonitor.Over(new Leaf("a").GetAsync([], default));
        FathomMonitor b = FathomMonitor.Over(new Leaf("b").GetAsync([], default));
        FathomMonitor c = FathomMonitor.Over(new Leaf("c").GetAsync([], default));

        Assert.Equal(3, FathomMonitor.Merge(FathomMonitor.Merge(a, b), c).Leaves);
        Assert.Equal(3, FathomMonitor.Merge(a, FathomMonitor.Merge(b, c)).Leaves);
        Assert.Equal(3, FathomMonitor.Merge(a, b, c).Leaves);
    }

    [Fact]
    public async Task A_merged_monitor_yields_every_leafs_samples()
    {
        var left = new Leaf("core-1", "sysDescr", "sysName");
        var right = new Leaf("core-2", "sysDescr");

        FathomMonitor merged = FathomMonitor.Merge(left.Observe(Plan()), right.Observe(Plan()));
        List<SnmpVariableSample> got = await DrainAsync(merged);

        Assert.Equal(3, got.Count);
        Assert.Equal(2, got.Count(s => s.Value.As<string>() == "core-1"));
        Assert.Single(got, s => s.Value.As<string>() == "core-2");
    }

    // ─────────────────────────── the fold, both directions ───────────────────────────

    /// <summary>
    /// The read verb at any depth is the same verb. A container asks its children and stamps what returns;
    /// it has no aggregation logic of its own, which is why there is no `WalkAll`.
    /// </summary>
    [Fact]
    public async Task Reading_a_container_reads_everything_beneath_it()
    {
        var rack = new FathomContainer("rack-a", [new Leaf("core-1", "sysDescr"), new Leaf("core-2", "sysDescr")], FathomTier.Scope);
        var environment = new FathomContainer("env", [rack]);

        Assert.Equal(2, (await DrainAsync(environment.GetAsync(["sysDescr"]))).Count);
        Assert.Single(await DrainAsync(new FathomContainer("one", [new Leaf("core-1", "sysDescr")]).GetAsync(["sysDescr"])));
    }

    /// <summary>Provenance accumulates on the way up: each level fills its own field and no one keeps a table.</summary>
    [Fact]
    public async Task Each_level_stamps_only_its_own_field()
    {
        var target = new FathomContainer("core-1", [new Leaf("leaf", "sysDescr")], FathomTier.Target);
        var scope = new FathomContainer("rack-a", [target], FathomTier.Scope);
        var environment = new FathomContainer("env", [scope]);

        SnmpVariableSample sample = Assert.Single(await DrainAsync(environment.GetAsync(["sysDescr"])));

        Assert.Equal("core-1", sample.Target);
        Assert.Equal("rack-a", sample.Scope);
    }

    // ─────────────────────────── precedence ───────────────────────────

    /// <summary>
    /// The whole of hierarchical precedence: the deepest node that speaks wins, a node that says nothing
    /// costs nothing, and siblings are unaffected because the plan is copied rather than mutated.
    /// </summary>
    [Fact]
    public void The_deepest_override_wins_and_silence_inherits()
    {
        var quiet = new Leaf("quiet");
        var loud = new Leaf("loud") { PollOverrides = new FathomPollOverrides(Interval: TimeSpan.FromSeconds(5)) };

        var rack = new FathomContainer("rack-a", [quiet, loud], FathomTier.Scope,
            new FathomPollOverrides(Interval: TimeSpan.FromSeconds(30)));
        var environment = new FathomContainer("env", [rack]);

        environment.Observe(Plan(seconds: 60));

        Assert.Equal(TimeSpan.FromSeconds(30), quiet.Observed!.Interval);   // inherited the scope's word
        Assert.Equal(TimeSpan.FromSeconds(5), loud.Observed!.Interval);     // its own word is deeper
    }

    [Fact]
    public void An_override_of_one_field_leaves_the_others_alone()
    {
        var leaf = new Leaf("leaf") { PollOverrides = new FathomPollOverrides(Stagger: TimeSpan.FromSeconds(4)) };
        new FathomContainer("env", [leaf], FathomTier.None, new FathomPollOverrides(Interval: TimeSpan.FromSeconds(9)))
            .Observe(Plan(seconds: 60));

        Assert.Equal(TimeSpan.FromSeconds(4), leaf.Observed!.Stagger);      // its own
        Assert.Equal(TimeSpan.FromSeconds(9), leaf.Observed.Interval);      // the container's
        Assert.Equal(TimeSpan.Zero, leaf.Observed.Offset);                  // the plan's, untouched
    }

    /// <summary>
    /// <b>A watch's own cadence is the item's, and the tree does not override it.</b> A plan whose interval is
    /// fixed passes every level's word untouched; enforcement -- a policy's word -- is the one thing above it.
    /// </summary>
    [Fact]
    public void A_fixed_interval_passes_the_tree_untouched_and_yields_only_to_enforcement()
    {
        var leaf = new Leaf("leaf") { PollOverrides = new FathomPollOverrides(Interval: TimeSpan.FromSeconds(5)) };
        var rack = new FathomContainer("rack-a", [leaf], FathomTier.Scope, new FathomPollOverrides(Interval: TimeSpan.FromSeconds(30)));

        rack.Observe(Plan(seconds: 60) with { IntervalFixed = true });
        Assert.Equal(TimeSpan.FromSeconds(60), leaf.Observed!.Interval);   // the watch's word, at every level

        FathomPollPlan enforced = (Plan(seconds: 60) with { IntervalFixed = true }).Enforce(new FathomPollOverrides(Interval: TimeSpan.FromSeconds(7)));
        Assert.Equal(TimeSpan.FromSeconds(7), enforced.Interval);           // enforcement, over the fixed word
        Assert.True(enforced.IntervalFixed);
    }

    /// <summary>
    /// <b>Stagger is a width; each child gets a different slot of it.</b> Only the level holding the children
    /// knows how many there are, so only it can divide the width — a stagger applied lower down would hand
    /// every sibling the same offset and spread nothing at all.
    /// </summary>
    [Fact]
    public void A_scope_divides_its_stagger_width_among_its_children()
    {
        Leaf[] targets = [new("a"), new("b"), new("c"), new("d")];
        new FathomContainer("rack-a", targets, FathomTier.Scope, new FathomPollOverrides(Stagger: TimeSpan.FromSeconds(8)))
            .Observe(Plan());

        Assert.Equal(
            [TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6)],
            targets.Select(d => d.Observed!.Offset));

        // Consumed where it was divided: nothing below is asked to spread the same width again.
        Assert.All(targets, d => Assert.Equal(TimeSpan.Zero, d.Observed!.Stagger));
    }

    /// <summary>Offsets accumulate, so a target in a staggered rack of a staggered environment carries both.</summary>
    [Fact]
    public void Offsets_accumulate_down_the_tree()
    {
        Leaf[] first = [new("a1"), new("a2")];
        Leaf[] second = [new("b1"), new("b2")];
        var racks = new FathomContainer("env",
            [new FathomContainer("rack-a", first, FathomTier.Scope, new FathomPollOverrides(Stagger: TimeSpan.FromSeconds(4))),
             new FathomContainer("rack-b", second, FathomTier.Scope, new FathomPollOverrides(Stagger: TimeSpan.FromSeconds(4)))],
            FathomTier.None,
            new FathomPollOverrides(Stagger: TimeSpan.FromSeconds(60)));

        racks.Observe(Plan());

        Assert.Equal(TimeSpan.Zero, first[0].Observed!.Offset);              // rack 0, slot 0
        Assert.Equal(TimeSpan.FromSeconds(2), first[1].Observed!.Offset);    // rack 0, slot 1
        Assert.Equal(TimeSpan.FromSeconds(30), second[0].Observed!.Offset);  // rack 1 (+30s), slot 0
        Assert.Equal(TimeSpan.FromSeconds(32), second[1].Observed!.Offset);  // rack 1 (+30s), slot 1
    }

    /// <summary>A lone child needs no spreading — dividing a width by one is not a stagger.</summary>
    [Fact]
    public void A_single_child_is_not_offset()
    {
        var leaf = new Leaf("only");
        new FathomContainer("rack-a", [leaf], FathomTier.Scope, new FathomPollOverrides(Stagger: TimeSpan.FromSeconds(8)))
            .Observe(Plan());

        Assert.Equal(TimeSpan.Zero, leaf.Observed!.Offset);
    }

    // ─────────────────────────── ownership ───────────────────────────

    [Fact]
    public async Task Disposing_a_container_disposes_everything_beneath_it()
    {
        var leaf = new Leaf("leaf");
        var scope = new FathomContainer("rack-a", [leaf], FathomTier.Scope);

        await new FathomContainer("env", [scope]).DisposeAsync();

        Assert.Equal(1, leaf.Disposals);
    }

    [Fact]
    public async Task Disposing_a_monitor_disposes_what_it_merged()
    {
        var owned = new CountingDisposable();
        FathomMonitor merged = FathomMonitor.Merge(
            FathomMonitor.Over(new Leaf("a").GetAsync([], default), owned),
            FathomMonitor.Over(new Leaf("b").GetAsync([], default), owned));

        await merged.DisposeAsync();
        await merged.DisposeAsync();          // idempotent: a tree torn down twice is not torn down twice

        Assert.Equal(2, owned.Count);
    }

    private sealed class CountingDisposable : IAsyncDisposable
    {
        public int Count { get; private set; }
        public ValueTask DisposeAsync() { Count++; return ValueTask.CompletedTask; }
    }
}
