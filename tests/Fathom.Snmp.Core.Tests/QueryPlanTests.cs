// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Linq.Expressions;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A predicate that reaches the wire as a decision.</b> <c>GetAsync(objects).Where(predicate)</c> was
/// always correct and always read everything: <c>Scope == "hq"</c> opened a socket to every device in every
/// other scope and discarded the answers. These pin the query that is read <i>before</i> it runs.
/// </summary>
/// <remarks>
/// <para>
/// The load-bearing test here is not any single pruning case — it is
/// <see cref="Pruning_can_make_a_query_cheaper_and_can_never_change_its_answer"/>. Pruning is an optimisation,
/// and an optimisation that can change an answer is a defect however clever it is. Every other test in this
/// file measures cost; that one measures truth, over the same predicates.
/// </para>
/// <para>
/// Cost is measured the only way that means anything: by counting what each device was actually asked. A
/// device that is never asked is the entire point, and no assertion about the returned samples could tell
/// the difference between a scope that was pruned and one that was read and filtered.
/// </para>
/// </remarks>
public sealed class QueryPlanTests
{
    /// <summary>A device that remembers being asked, and answers only the objects it has.</summary>
    private sealed class Device(string name, params string[] objects) : IFathomNode
    {
        private readonly Lock _gate = new();

        /// <summary>How many times anything was read from it — zero is what a pruned subtree looks like.</summary>
        public int Reads { get; private set; }

        /// <summary>How many times it was walked rather than asked for named objects.</summary>
        public int Walks { get; private set; }

        /// <summary>Every object name it was asked for, in order.</summary>
        public List<string> Asked { get; } = [];

        public IReadOnlyList<IFathomNode> Children => [];
        public FathomPollOverrides? PollOverrides => null;
        public IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> asked, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                Reads++;
                Asked.AddRange(asked.Select(o => o.Name));
            }

            return Yield([.. asked.Select(o => o.Name).Intersect(objects)]);
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
        {
            lock (_gate) { Reads++; Walks++; }
            return Yield(objects);
        }

        private async IAsyncEnumerable<SnmpVariableSample> Yield(IReadOnlyList<string> answered)
        {
            foreach (string o in answered)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From(name, null), DateTimeOffset.UnixEpoch);
            }
        }

        public FathomMonitor Observe(FathomPollPlan plan) => FathomMonitor.Over(Yield(objects));
        public IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Two scopes, three devices, two objects each — small enough to count by hand.</summary>
    private sealed record Estate(FathomContainer Environment, Device Core1, Device Core2, Device Edge1)
        : IAsyncDisposable
    {
        public IEnumerable<Device> Devices => [Core1, Core2, Edge1];

        public ValueTask DisposeAsync() => Environment.DisposeAsync();
    }

    private static Estate Build()
    {
        Device core1 = new("core-1", "sysDescr", "sysName");
        Device core2 = new("core-2", "sysDescr", "sysName");
        Device edge1 = new("edge-1", "sysDescr", "sysName");

        FathomContainer hq = new("hq",
        [
            new FathomContainer("core-1", [core1], FathomTier.Target),
            new FathomContainer("core-2", [core2], FathomTier.Target),
        ], FathomTier.Scope);
        FathomContainer branch = new("branch",
            [new FathomContainer("edge-1", [edge1], FathomTier.Target)], FathomTier.Scope);

        return new Estate(new FathomContainer("env", [hq, branch]), core1, core2, edge1);
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        List<SnmpVariableSample> drained = [];
        await foreach (SnmpVariableSample sample in samples) drained.Add(sample);
        return drained;
    }

    // ── the invariant ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The law the whole design rests on.</b> For any predicate, the pruned query returns exactly what
    /// reading everything and filtering in memory returns. Pruning is allowed to skip a device only because
    /// no sample from it could have survived the filter — so if these two ever disagree, the planner is
    /// reading a term it does not understand, and the answer is silently wrong rather than merely slow.
    /// </summary>
    /// <remarks>
    /// Every predicate this file exercises is checked here, including the ones that must <i>not</i> prune. A
    /// planner that gave up on everything would pass this test and fail every other one; a planner that
    /// pruned too eagerly would pass every other one and fail this. Both are needed.
    /// </remarks>
    [Theory]
    [InlineData("Scope == \"hq\" && Object.Name == \"sysDescr\"")]
    [InlineData("Target == \"edge-1\" && Object.Name == \"sysName\"")]
    [InlineData("Object.Name == \"sysDescr\"")]
    [InlineData("Scope == \"hq\" && Target == \"core-2\" && Object.Name == \"sysDescr\"")]
    [InlineData("Scope == \"hq\" && Scope == \"branch\" && Object.Name == \"sysDescr\"")]
    [InlineData("(Scope == \"hq\" || Scope == \"branch\") && Object.Name == \"sysName\"")]
    [InlineData("(Scope == \"hq\" || Target == \"edge-1\") && Object.Name == \"sysDescr\"")]
    [InlineData("Object.Name == \"sysDescr\" && Value.ToString(null) == \"core-1\"")]
    [InlineData("!(Scope == \"hq\") && Object.Name == \"sysDescr\"")]
    [InlineData("Object.Name.StartsWith(\"sys\")")]
    [InlineData("Scope == \"hq\" && Object.Name.EndsWith(\"Name\")")]
    [InlineData("Object.Name == \"sysDescr\" || Object.Name.StartsWith(\"sysNam\")")]
    [InlineData("string.Equals(Target, \"EDGE-1\", StringComparison.OrdinalIgnoreCase) && Object.Name == \"sysName\"")]
    [InlineData("string.Equals(Scope, \"HQ\", StringComparison.OrdinalIgnoreCase) && string.Equals(Object.Name, \"SYSDESCR\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("string.Equals(Target, \"EDGE-1\") && Object.Name == \"sysName\"")]
    public async Task Pruning_can_make_a_query_cheaper_and_can_never_change_its_answer(string predicate)
    {
        await using Estate pruned = Build();
        await using Estate whole = Build();

        List<SnmpVariableSample> planned = await DrainAsync(pruned.Environment.Query(predicate));
        List<SnmpVariableSample> naive = await DrainAsync(
            whole.Environment.GetAsync(["sysDescr", "sysName"]).Where(predicate));

        Assert.Equal(
            naive.Select(Describe).Order(StringComparer.Ordinal),
            planned.Select(Describe).Order(StringComparer.Ordinal));

        static string Describe(SnmpVariableSample s) => $"{s.Scope}/{s.Target}/{s.Object.Name}={s.Value.ToString(null)}";
    }

    // ── what it costs ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A scope the query excludes is never asked — the difference between a filter and a plan.</summary>
    [Fact]
    public async Task A_scope_the_query_excludes_is_never_asked()
    {
        await using Estate estate = Build();

        await DrainAsync(estate.Environment.Query(s => s.Scope == "hq" && s.Object.Name == "sysDescr"));

        Assert.Equal(1, estate.Core1.Reads);
        Assert.Equal(1, estate.Core2.Reads);
        Assert.Equal(0, estate.Edge1.Reads);
    }

    /// <summary>And naming the device narrows it to the one, across scopes it never has to know about.</summary>
    [Fact]
    public async Task A_device_the_query_names_is_the_only_one_asked()
    {
        await using Estate estate = Build();

        await DrainAsync(estate.Environment.Query(s => s.Target == "edge-1" && s.Object.Name == "sysName"));

        Assert.Equal([0, 0, 1], estate.Devices.Select(d => d.Reads));
    }

    /// <summary>
    /// The object named in the predicate <i>is</i> the read. <c>Object.Name == "sysDescr"</c> and
    /// <c>.Get(sysDescr)</c> are the same request written two ways, so neither device is asked for the
    /// object the caller did not mention.
    /// </summary>
    [Fact]
    public async Task An_object_named_in_the_predicate_is_the_object_asked_for()
    {
        await using Estate estate = Build();

        await DrainAsync(estate.Environment.Query(s => s.Object.Name == "sysDescr"));

        Assert.All(estate.Devices, d => Assert.Equal(["sysDescr"], d.Asked));
        Assert.All(estate.Devices, d => Assert.Equal(0, d.Walks));
    }

    /// <summary>A set of devices prunes as an equality does — how a query names five of four hundred.</summary>
    [Fact]
    public async Task A_set_of_devices_prunes_the_rest_away()
    {
        await using Estate estate = Build();
        string[] wanted = ["core-2", "edge-1"];

        await DrainAsync(estate.Environment.Query(s => wanted.Contains(s.Target) && s.Object.Name == "sysDescr"));

        Assert.Equal([0, 1, 1], estate.Devices.Select(d => d.Reads));
    }

    /// <summary>
    /// A captured variable prunes, which is what a predicate built from a parameter actually looks like. It
    /// is read off the closure rather than compiled, so the planner asks nothing of the runtime that Native
    /// AOT could not give it.
    /// </summary>
    [Fact]
    public async Task A_captured_name_prunes_as_a_literal_does()
    {
        await using Estate estate = Build();
        string scope = "branch";

        await DrainAsync(estate.Environment.Query(s => s.Scope == scope && s.Object.Name == "sysDescr"));

        Assert.Equal([0, 0, 1], estate.Devices.Select(d => d.Reads));
    }

    // ── and where it must give up ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Giving up is the safe direction.</b> <c>Scope == "hq" || Target == "edge-1"</c> admits a device
    /// through either arm, so neither arm may prune on its own and everything is read. Widening costs
    /// packets; narrowing wrongly would cost the answer.
    /// </summary>
    [Fact]
    public async Task A_disjunction_across_two_facets_prunes_nothing()
    {
        await using Estate estate = Build();

        List<SnmpVariableSample> found = await DrainAsync(estate.Environment.Query(
            s => (s.Scope == "hq" || s.Target == "edge-1") && s.Object.Name == "sysDescr"));

        Assert.All(estate.Devices, d => Assert.Equal(1, d.Reads));
        Assert.Equal(3, found.Count);
    }

    /// <summary>
    /// A term SNMP has no way to express stays a filter and prunes nothing. The value is only knowable after
    /// the read, so every device is asked and the predicate settles it afterwards — correct, and honestly
    /// expensive.
    /// </summary>
    [Fact]
    public async Task A_term_that_cannot_be_asked_for_stays_a_filter()
    {
        await using Estate estate = Build();

        SnmpVariableSample found = Assert.Single(await DrainAsync(estate.Environment.Query(
            s => s.Object.Name == "sysDescr" && s.Value.ToString(null) == "core-1")));

        Assert.All(estate.Devices, d => Assert.Equal(1, d.Reads));
        Assert.Equal("core-1", found.Target);
    }

    /// <summary>Two names for one field cannot both hold, so nothing is read at all.</summary>
    [Fact]
    public async Task A_predicate_nothing_can_satisfy_reads_nothing()
    {
        await using Estate estate = Build();

        Assert.Empty(await DrainAsync(estate.Environment.Query(
            s => s.Scope == "hq" && s.Scope == "branch" && s.Object.Name == "sysDescr")));
        Assert.All(estate.Devices, d => Assert.Equal(0, d.Reads));
    }

    // ── the refusal ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>A query that narrows no object is refused, not quietly obeyed.</b> It would read every object every
    /// admitted device implements — thousands of round trips each. EF Core 2.x silently client-evaluated in
    /// exactly this situation and 3.0 made it a breaking change to throw; the lesson is inherited rather than
    /// relearned. The message has to say what to write instead, because a refusal a caller cannot act on is
    /// just an obstacle.
    /// </summary>
    [Fact]
    public async Task A_query_that_narrows_no_object_is_refused_and_says_what_to_write()
    {
        await using Estate estate = Build();

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await DrainAsync(estate.Environment.Query(s => s.Scope == "hq")));

        Assert.Contains("Object.Name", refused.Message, StringComparison.Ordinal);
        Assert.Contains(".Walk()", refused.Message, StringComparison.Ordinal);
        Assert.All(estate.Devices, d => Assert.Equal(0, d.Reads));
    }

    /// <summary>
    /// And it is a refusal, not a prohibition: saying <c>Walk()</c> reads everything the admitted devices
    /// have. The scope still prunes, so opting into a wide read does not opt out of the plan.
    /// </summary>
    [Fact]
    public async Task Reading_everything_is_available_to_anyone_who_says_so()
    {
        await using Estate estate = Build();

        List<SnmpVariableSample> found = await DrainAsync(estate.Environment.Query(s => s.Scope == "hq").Walk());

        Assert.Equal(4, found.Count);                                  // two devices, everything each has
        Assert.Equal([1, 1, 0], estate.Devices.Select(d => d.Walks));
    }

    /// <summary>Naming a branch is the ordinary way to be wide without being unbounded.</summary>
    [Fact]
    public async Task Walking_a_named_branch_needs_no_opting_in()
    {
        await using Estate estate = Build();

        Assert.Equal(2, (await DrainAsync(
            estate.Environment.Query(s => s.Target == "core-1").Walk(new SnmpObjectReference(Oid.Parse("1.3.6.1.2.1.1"))))).Count);
        Assert.Equal([1, 0, 0], estate.Devices.Select(d => d.Walks));
    }

    // ── one plan, two ways of writing it ───────────────────────────────────────────────────────────

    /// <summary>
    /// Text and a lambda prune identically, because the text parses to the same expression tree before
    /// anything reads it. A shell and a compiler must not get different plans from the same sentence.
    /// </summary>
    [Fact]
    public async Task Text_and_a_lambda_produce_the_same_plan()
    {
        await using Estate written = Build();
        await using Estate typed = Build();

        await DrainAsync(written.Environment.Query("Scope == \"hq\" && Object.Name == \"sysDescr\""));
        await DrainAsync(typed.Environment.Query(s => s.Scope == "hq" && s.Object.Name == "sysDescr"));

        Assert.Equal(
            typed.Devices.Select(d => (d.Reads, string.Join(",", d.Asked))),
            written.Devices.Select(d => (d.Reads, string.Join(",", d.Asked))));
    }

    /// <summary>
    /// The depth you call at is the scope, for a query as for everything else: the same sentence begun at a
    /// scope reads that scope, and the scope term it no longer needs costs nothing.
    /// </summary>
    [Fact]
    public async Task A_query_may_begin_at_any_depth()
    {
        await using Estate estate = Build();
        IFathomNode branch = estate.Environment.Children[1];

        Assert.Single(await DrainAsync(branch.Query(s => s.Object.Name == "sysDescr")));
        Assert.Equal([0, 0, 1], estate.Devices.Select(d => d.Reads));
    }

    // ── a name test, answered by the corpus ────────────────────────────────────────────────────────

    /// <summary>
    /// <b>"Every object whose name looks like this" is answered locally.</b> The corpus in memory already
    /// knows every object every module defines, so a name test becomes a list of objects at plan time and the
    /// read that follows is a GET of that list — not a walk, and not a read of everything filtered afterwards.
    /// This is the thing an SNMP query has that a database query does not: the schema is on this side.
    /// </summary>
    [Fact]
    public async Task A_name_test_becomes_a_list_of_objects_the_corpus_already_knows()
    {
        await using Estate estate = Build();

        List<SnmpVariableSample> found = await DrainAsync(
            estate.Environment.Query(s => s.Object.Name.StartsWith("sysNam", StringComparison.Ordinal)));

        Assert.Equal(3, found.Count);                                        // one per device
        Assert.All(estate.Devices, d => Assert.Equal(["sysName"], d.Asked)); // and nothing else was asked for
        Assert.All(estate.Devices, d => Assert.Equal(0, d.Walks));
    }

    /// <summary>
    /// The list is knowable before anything is sent, which is what makes the read bounded: every object it
    /// names is real, readable, and has an instance on the wire — no table, no row, no index column.
    /// </summary>
    [Fact]
    public void The_objects_a_name_test_matches_are_known_before_anything_is_sent()
    {
        FathomQuery query = SnmpMib.Default is var mib
            ? new FathomContainer("env", []).Query(s => s.Object.Name.StartsWith("ifIn", StringComparison.Ordinal))
            : throw new InvalidOperationException();

        IReadOnlyList<SnmpObjectReference> objects = query.Objects;

        Assert.NotEmpty(objects);
        Assert.All(objects, o => Assert.StartsWith("ifIn", o.Name, StringComparison.Ordinal));
        Assert.All(objects, o => Assert.True(o.IsResolved, $"{o.Name} came back without an OID"));
        Assert.All(objects, o => Assert.Equal(
            [],
            mib.Where(n => n.Name == o.Name && n.Kind is MibNodeKind.Table or MibNodeKind.Row).Select(n => n.Name)));
    }

    /// <summary>
    /// A name test narrows, so it satisfies the refusal on its own — the caller has said what to read even
    /// though they did not spell every object out.
    /// </summary>
    [Fact]
    public async Task A_name_test_is_narrow_enough_to_run()
    {
        await using Estate estate = Build();

        await DrainAsync(estate.Environment.Query("Object.Name.StartsWith(\"sysDes\")"));

        Assert.All(estate.Devices, d => Assert.Equal(1, d.Reads));
    }

    // ── the verbs that were always there ───────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The predicate goes to the verb, not to a second vocabulary.</b> <c>GetAsync</c> is what every tier
    /// already answers; given a sentence instead of a list it means the same thing it always meant — read
    /// this, from here — and a caller who has a list keeps passing a list.
    /// </summary>
    [Fact]
    public async Task The_read_verb_takes_a_predicate()
    {
        await using Estate estate = Build();

        List<SnmpVariableSample> found = await DrainAsync(
            estate.Environment.GetAsync(s => s.Scope == "hq" && s.Object.Name == "sysDescr"));

        Assert.Equal(["core-1", "core-2"], found.Select(s => s.Target).Order(StringComparer.Ordinal));
        Assert.Equal(0, estate.Edge1.Reads);
    }

    /// <summary>Where to read and what to read can be said separately, since they are separate facts.</summary>
    [Fact]
    public async Task Objects_and_the_places_to_read_them_can_be_said_apart()
    {
        await using Estate estate = Build();

        SnmpVariableSample found = Assert.Single(await DrainAsync(
            estate.Environment.GetAsync(["sysDescr"], s => s.Target == "core-1")));

        Assert.Equal("core-1", found.Target);
        Assert.Equal([1, 0, 0], estate.Devices.Select(d => d.Reads));
    }

    /// <summary>And a walk narrows by place the same way, without needing to name every object in the branch.</summary>
    [Fact]
    public async Task The_walk_verb_takes_a_predicate_too()
    {
        await using Estate estate = Build();

        Assert.Equal(2, (await DrainAsync(estate.Environment.WalkAsync(
            new SnmpObjectReference(Oid.Parse("1.3.6.1.2.1.1")), s => s.Scope == "branch"))).Count);
        Assert.Equal([0, 0, 1], estate.Devices.Select(d => d.Walks));
    }

    /// <summary>
    /// The token the verb has always taken still cancels, so writing a predicate does not make a caller learn
    /// a different way to stop. It reaches the read before a packet is sent.
    /// </summary>
    [Fact]
    public async Task The_token_the_verb_takes_still_cancels_the_read()
    {
        await using Estate estate = Build();
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await DrainAsync(
            estate.Environment.GetAsync(s => s.Object.Name == "sysDescr", cancelled.Token)));

        Assert.All(estate.Devices, d => Assert.Equal(0, d.Reads));
    }

    /// <summary>
    /// <b>The refusal is about the size of the read, not about whether a test was written.</b> A name test
    /// satisfied "narrow something" merely by existing, so <c>Object.Name.Contains("i")</c> passed the guard
    /// and then read most of the corpus from every admitted device — the exact fleet-wide read the guard is
    /// for, walking straight through it.
    /// </summary>
    [Fact]
    public async Task A_name_test_that_matches_most_of_the_corpus_is_refused_too()
    {
        await using Estate estate = Build();
        string everywhere = "i";                     // a variable, so the analyzer does not read it as a char

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await DrainAsync(estate.Environment.GetAsync(s => s.Object.Name.Contains(everywhere, StringComparison.Ordinal))));

        Assert.Contains(".Walk(", refused.Message, StringComparison.Ordinal);
        Assert.All(estate.Devices, d => Assert.Equal(0, d.Reads));
    }

    /// <summary>A test that names what a person actually meant still runs, which is the point of the bound.</summary>
    [Fact]
    public async Task A_name_test_that_names_a_handful_still_runs()
    {
        await using Estate estate = Build();

        await DrainAsync(estate.Environment.GetAsync(s => s.Object.Name.StartsWith("sysName", StringComparison.Ordinal)));

        Assert.All(estate.Devices, d => Assert.Equal(["sysName"], d.Asked));
    }

    // ── provenance through the flattened path ──────────────────────────────────────────────────────

    /// <summary>
    /// <b>The flattened read stamps exactly what the descending read stamped.</b> A query is merged once at
    /// the node that was asked, with the levels between it and each leaf folded into one stamp per sample —
    /// and the innermost value of each tier is the one that survives, which is what stamping nearest-first
    /// with <c>??</c> at every level produced before.
    /// </summary>
    [Fact]
    public async Task A_query_stamps_every_tier_between_the_asker_and_the_leaf()
    {
        await using var target = new FathomContainer("core-1", [new Device("core-1", "sysDescr")], FathomTier.Target);
        await using var inner = new FathomContainer("rack-3", [target], FathomTier.Scope);
        await using var outer = new FathomContainer("dc-a", [inner], FathomTier.Scope);
        await using var environment = new FathomContainer("production", [outer], FathomTier.Environment);

        SnmpVariableSample found = Assert.Single(await DrainAsync(environment.GetAsync(s => s.Object.Name == "sysDescr")));

        Assert.Equal("production", found.Environment);
        Assert.Equal("dc-a/rack-3", found.Scope);            // the path, so rack-3 in dc-a is not rack-3 anywhere else (beta CFG-004)
        Assert.True(found.InScope("dc-a"));
        Assert.False(found.InScope("dc"));
        Assert.Equal("core-1", found.Target);
    }

    /// <summary>
    /// Two racks of the same name under two sites stay apart: each sample's Scope is its path, a query for one path
    /// asks only that rack, and <c>InScope</c> takes a site and everything under it. With only the leaf stamped,
    /// <c>hq/rack-1</c> and <c>nyc/rack-1</c> both read <c>rack-1</c>, and a site-wide watch matched nothing (beta CFG-004).
    /// </summary>
    [Fact]
    public async Task Racks_of_one_name_under_two_sites_are_told_apart_by_their_path()
    {
        var a = new Device("a", "sysName");
        var b = new Device("b", "sysName");
        await using var hq = new FathomContainer("hq", [new FathomContainer("rack-1", [new FathomContainer("a", [a], FathomTier.Target)], FathomTier.Scope)], FathomTier.Scope);
        await using var nyc = new FathomContainer("nyc", [new FathomContainer("rack-1", [new FathomContainer("b", [b], FathomTier.Target)], FathomTier.Scope)], FathomTier.Scope);
        await using var lab = new FathomContainer("lab", [hq, nyc], FathomTier.Environment);

        SnmpVariableSample only = Assert.Single(await DrainAsync(lab.Query(s => s.Scope == "hq/rack-1" && s.Object.Name == "sysName")));
        Assert.Equal(("hq/rack-1", "a"), (only.Scope, only.Target));
        Assert.Equal(0, b.Reads);                                             // the other rack-1 was never asked

        List<SnmpVariableSample> site = await DrainAsync(lab.GetAsync(["sysName"]));
        Assert.Equal(["a"], site.Where(s => s.InScope("hq")).Select(s => s.Target));
        Assert.Equal(["nyc/rack-1"], site.Where(s => s.Target == "b").Select(s => s.Scope));
    }

    /// <summary>And a query begun below the root stamps only the levels below where it began -- the root is not on its path.</summary>
    [Fact]
    public async Task A_query_begun_at_a_scope_does_not_stamp_the_levels_above_it()
    {
        await using var target = new FathomContainer("core-1", [new Device("core-1", "sysDescr")], FathomTier.Target);
        await using var scope = new FathomContainer("dc-a", [target], FathomTier.Scope);
        await using var environment = new FathomContainer("production", [scope], FathomTier.Environment);

        SnmpVariableSample found = Assert.Single(await DrainAsync(scope.GetAsync(s => s.Object.Name == "sysDescr")));

        Assert.Null(found.Environment);
        Assert.Equal("dc-a", found.Scope);
        Assert.Equal("core-1", found.Target);
    }

    // ── the terms themselves ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A node asks the query whether it is admitted; nothing above it decides for it. Asserted directly so
    /// the rule survives a rewrite of the tree that happens to keep the counts right.
    /// </summary>
    [Fact]
    public void A_node_is_admitted_by_the_terms_and_not_by_its_parent()
    {
        Expression<Func<SnmpVariableSample, bool>> predicate = s => s.Scope == "hq" && s.Target == "core-1";
        FathomQueryTerms terms = FathomQueryTerms.Read(predicate);

        Assert.True(terms.Admits("hq", FathomTier.Scope));
        Assert.False(terms.Admits("branch", FathomTier.Scope));
        Assert.True(terms.Admits("core-1", FathomTier.Target));
        Assert.False(terms.Admits("core-2", FathomTier.Target));

        // a tier the predicate says nothing about, and a tier that stamps nothing, both admit everything
        Assert.True(terms.Admits("anything", FathomTier.Environment));
        Assert.True(terms.Admits("anything", FathomTier.None));
    }

    /// <summary>
    /// The shell's <c>-eq</c> is written <c>string.Equals(Target, "CORE-1", StringComparison.OrdinalIgnoreCase)</c> (beta PS-001),
    /// and it prunes as <c>==</c> does, ignoring case, so a watch written in capitals still asks only the device it names.
    /// </summary>
    [Fact]
    public void A_name_compared_ignoring_case_prunes_ignoring_case()
    {
        FathomQueryTerms terms = FathomQueryTerms.Read(s => string.Equals(s.Target, "CORE-1", StringComparison.OrdinalIgnoreCase));

        Assert.True(terms.Admits("core-1", FathomTier.Target));
        Assert.False(terms.Admits("edge-1", FathomTier.Target));
        Assert.True(terms.Admits("hq", FathomTier.Scope));
    }

    /// <summary>A value read off a static member is a value like any other, not a reason to give up.</summary>
    [Fact]
    public void A_static_member_is_read_as_a_value()
    {
        FathomQueryTerms terms = FathomQueryTerms.Read(s => s.Target == Wellknown.Core);

        Assert.True(terms.Admits("core-1", FathomTier.Target));
        Assert.False(terms.Admits("edge-1", FathomTier.Target));
    }

    private static class Wellknown
    {
        public const string Core = "core-1";
    }

    /// <summary>A predicate that says nothing about the tree admits all of it, rather than none of it.</summary>
    [Fact]
    public void A_predicate_that_names_no_place_admits_every_place()
    {
        FathomQueryTerms terms = FathomQueryTerms.Read(s => s.Value.ToInt64() > 1000);

        Assert.True(terms.Admits("hq", FathomTier.Scope));
        Assert.True(terms.Admits("core-1", FathomTier.Target));
        Assert.Null(terms.Objects);
    }

    /// <summary>
    /// <c>Target.Contains("core")</c> is a substring test, not a set of names. Reading it as one would prune
    /// away every device — the single most dangerous misreading available, so it is pinned.
    /// </summary>
    [Fact]
    public void A_substring_test_is_not_read_as_a_set_of_names()
    {
        FathomQueryTerms terms = FathomQueryTerms.Read(s => s.Target!.Contains("core"));

        Assert.True(terms.Admits("core-1", FathomTier.Target));
        Assert.True(terms.Admits("edge-1", FathomTier.Target));
    }
}
