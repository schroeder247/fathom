// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

using Fathom.Snmp;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>OID filtering, falling out.</b> The claim the architecture makes is that no level writes a condition
/// about which branch a plan concerns — a branch keeps what it covers, a branch covering nothing returns
/// <see cref="FathomMonitor.Empty"/>, and the merge above makes it vanish. These assert exactly that, and that
/// a plan spanning branches is served by each of them on its own terms.
/// </summary>
public class VariableScopeTests
{
    /// <summary>A channel that records what it was asked for and answers with it.</summary>
    private sealed class Wire : ISnmpQueryable
    {
        public List<IReadOnlyList<SnmpObjectReference>> Reads { get; } = [];
        public List<SnmpObjectReference> Walks { get; } = [];

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Reads.Add(objects);
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From("value", null), DateTimeOffset.UnixEpoch);
            }
        }

        public async IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Walks.Add(root);
            await Task.Yield();
            yield return new SnmpVariableSample(root, SnmpValue.From("value", null), DateTimeOffset.UnixEpoch);
        }
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> stream)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample s in stream) got.Add(s);
        return got;
    }

    [Fact]
    public async Task A_branch_reads_only_what_it_covers()
    {
        var wire = new Wire();
        var system = new SnmpVariableScope("1.3.6.1.2.1.1", wire);

        List<SnmpVariableSample> got = await DrainAsync(
            system.GetAsync(["1.3.6.1.2.1.1.1", "1.3.6.1.2.1.2.2", "1.3.6.1.2.1.1.5"]));

        Assert.Equal(2, got.Count);                                  // the interface object was not ours
        Assert.Equal(2, Assert.Single(wire.Reads).Count);            // and was never sent to the wire
    }

    [Fact]
    public async Task A_branch_covering_nothing_reads_nothing_and_never_touches_the_wire()
    {
        var wire = new Wire();
        var interfaces = new SnmpVariableScope("1.3.6.1.2.1.2", wire);

        Assert.Empty(await DrainAsync(interfaces.GetAsync(["1.3.6.1.2.1.1.1"])));
        Assert.Empty(wire.Reads);
    }

    /// <summary>
    /// The heart of it: one plan, three branches, no condition written anywhere above them. Each keeps its
    /// own slice; the one that matches nothing declines. A plain container merges the branches' own polls.
    /// </summary>
    [Fact]
    public async Task A_plan_spanning_branches_is_split_between_them_with_no_dispatch()
    {
        var wire = new Wire();
        var plan = new FathomPollPlan(["1.3.6.1.2.1.1.1", "1.3.6.1.2.1.1.5", "1.3.6.1.2.1.2.2"], TimeSpan.FromSeconds(30));

        var system = new SnmpVariableScope("1.3.6.1.2.1.1", wire);
        var interfaces = new SnmpVariableScope("1.3.6.1.2.1.2", wire);
        var routing = new SnmpVariableScope("1.3.6.1.2.1.4", wire);

        Assert.Equal(2, system.Refine(plan).Objects.Count);          // system takes two
        Assert.Single(interfaces.Refine(plan).Objects);              // interfaces takes one
        Assert.Empty(routing.Refine(plan).Objects);                  // routing was asked and declined

        await using var target = new FathomContainer("core-1", [system, interfaces, routing], FathomTier.Target);
        await using FathomMonitor monitor = target.Observe(plan);
        Assert.Equal(2, monitor.Leaves);                             // and the empty branch vanished
    }

    /// <summary>A branch is the last node a plan passes, so its word on the plan is final among the tree's.</summary>
    [Fact]
    public void A_branch_has_the_last_word_on_the_plan()
    {
        var routing = new SnmpVariableScope("1.3.6.1.2.1.4", new Wire(),
            new FathomPollOverrides(Interval: TimeSpan.FromMinutes(5)));
        var target = new FathomPollPlan(["1.3.6.1.2.1.4.21"], TimeSpan.FromSeconds(60))
            .With(new FathomPollOverrides(Interval: TimeSpan.FromSeconds(30)));      // the target's word

        FathomPollPlan resolved = routing.Refine(target);

        Assert.Equal(TimeSpan.FromMinutes(5), resolved.Interval);    // the branch beat the target
    }

    /// <summary>A policy assigned to a branch enforces its cadence over the watch's own, which no tree word could.</summary>
    [Fact]
    public void A_policy_on_a_branch_enforces_over_a_fixed_cadence()
    {
        var routing = new SnmpVariableScope("1.3.6.1.2.1.4", new Wire(),
            new FathomPollOverrides(Interval: TimeSpan.FromMinutes(5)), enforced: new FathomPollOverrides(Interval: TimeSpan.FromSeconds(9)));
        var watch = new FathomPollPlan(["1.3.6.1.2.1.4.21"], TimeSpan.FromSeconds(60)) { IntervalFixed = true };

        Assert.Equal(TimeSpan.FromSeconds(9), routing.Refine(watch).Interval);
    }

    /// <summary>A branch asked for nothing it covers polls nothing — and never touches the wire.</summary>
    [Fact]
    public void A_branch_covering_none_of_a_plan_observes_nothing()
    {
        var system = new SnmpVariableScope("1.3.6.1.2.1.1", new Wire());

        Assert.True(system.Observe(new FathomPollPlan(["1.3.6.1.2.1.2.2"], TimeSpan.FromSeconds(30))).IsEmpty);
    }

    [Theory]
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1.1.5", "1.3.6.1.2.1.1.5")]   // narrower than the branch: walk it
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1", "1.3.6.1.2.1.1")]         // wider: clamp to the branch
    public async Task A_walk_is_served_where_the_request_and_the_branch_overlap(string branch, string asked, string expected)
    {
        var wire = new Wire();

        await DrainAsync(new SnmpVariableScope(branch, wire).WalkAsync(asked));

        Assert.Equal(expected, Assert.Single(wire.Walks).Name);
    }

    [Fact]
    public async Task A_walk_of_a_disjoint_subtree_is_not_ours()
    {
        var wire = new Wire();

        Assert.Empty(await DrainAsync(new SnmpVariableScope("1.3.6.1.2.1.1", wire).WalkAsync("1.3.6.1.2.1.2")));
        Assert.Empty(wire.Walks);
    }

    /// <summary>Branches share a target's channel, so none of them may close it.</summary>
    [Fact]
    public async Task Disposing_a_branch_leaves_the_shared_channel_alone()
    {
        var wire = new Wire();
        var system = new SnmpVariableScope("1.3.6.1.2.1.1", wire);
        var interfaces = new SnmpVariableScope("1.3.6.1.2.1.2", wire);

        await system.DisposeAsync();

        Assert.Single(await DrainAsync(interfaces.GetAsync(["1.3.6.1.2.1.2.2"])));
    }
}

/// <summary>
/// <b>An OID is arcs, not characters.</b> A string prefix test says <c>1.3.6.1.2.1.1</c> covers
/// <c>1.3.6.1.2.1.11</c>, because "11" starts with "1" — so the system branch would silently swallow the
/// interfaces branch, poll it on the wrong cadence and file its samples under the wrong policy. Nothing
/// above would report an error; it would simply be wrong.
/// </summary>
public class ObjectReferenceCoverageTests
{
    [Theory]
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1.1.5.0", true)]    // a child of the branch
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1.1", true)]        // the branch itself
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1.11", false)]      // ← the arc that is not a prefix
    [InlineData("1.3.6.1.2.1.1", "1.3.6.1.2.1.11.1.0", false)]
    [InlineData("1.3.6.1.2.1.2", "1.3.6.1.2.1.1.5.0", false)]   // a sibling
    [InlineData("1.3.6.1.2.1", "1.3.6.1.2.1.1.5.0", true)]      // a grandparent
    public void Coverage_is_measured_in_arcs(string branch, string candidate, bool covered)
        => Assert.Equal(covered, new SnmpObjectReference(branch).Covers(new SnmpObjectReference(candidate)));
}
