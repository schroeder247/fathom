// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A device's variables are an ordinary object.</b> One target at one instant: a dictionary you index by
/// OID or by name, narrow by subtree, compare with another, and hand to anything that takes a collection.
/// </summary>
/// <remarks>
/// A snapshot is what a stream is not. PHILOSOPHY.md's axes table has it spanning <i>oid, at one (target,
/// instant)</i> — time is already spent, so it is a collection and not an <c>IAsyncEnumerable</c>, and the
/// verb that narrows it is <c>Subtree</c>. The archived one carried a lock around mutable state; a
/// materialised stream needs neither.
/// </remarks>
public class VariableSetTests
{
    /// <summary>
    /// <b>A variable set is a region of the tree, so it reads in tree order.</b> Its keys, values and pairs came out in
    /// whatever order its frozen dictionary hashed them -- 1.10 before 1.2 one run, after it the next -- while its own
    /// Entries were sorted. A preorder region enumerates as one, and a subtree of it is a range, still in order.
    /// </summary>
    [Fact]
    public void A_set_enumerates_in_tree_order_and_its_subtree_keeps_it()
    {
        string[] scrambled = ["1.3.6.1.2.1.2.2.1.2.10", "1.3.6.1.2.1.1.5.0", "1.3.6.1.2.1.2.2.1.2.2", "1.3.6.1.2.1.2.2.1.2.1", "1.3.6.1.2.1.1.3.0", "1.3.6.1.2.1.2.2.1.2.12", "1.3.6.1.2.1.2.2.1.10.1"];
        SnmpVariableSet set = SnmpVariableSet.From(scrambled.Select((oid, i) => new Varbind(Oid.Parse(oid, null), SnmpValue.Integer(i))));
        Oid[] treeOrder = [.. scrambled.Select(oid => Oid.Parse(oid, null)).Order()];

        Assert.Equal(treeOrder, set.Keys);
        Assert.Equal(treeOrder, set.Select(pair => pair.Key));
        Assert.Equal(treeOrder.Select(oid => set[oid]), set.Values);
        Assert.Equal(treeOrder.Where(oid => oid.StartsWith(Oid.Parse("1.3.6.1.2.1.2.2.1.2", null))), set.Subtree("1.3.6.1.2.1.2.2.1.2").Keys);
        Assert.Empty(set.Subtree("1.3.6.1.2.1.4").Keys);
    }

    private static readonly SnmpMib Mib = SnmpMib.Default;

    private static readonly SnmpTarget Core1 = new()
    {
        Name = "core-1",
        EndPoint = SnmpAddress.Parse("10.0.0.1"),
    };

    private sealed class Agent(params (string Oid, object Value)[] values) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach ((string oid, object value) in values)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(Oid.Parse(oid), SnmpValue.From(value, Mib.Find(Oid.Parse(oid))?.Syntax), DateTimeOffset.UnixEpoch)
                {
                    Target = "core-1",
                };
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }

    private static SnmpVariableSet Set(params (string Oid, object Value)[] values)
        => SnmpVariableSet.From(
            values.Select(v => new SnmpVariableSample(Oid.Parse(v.Oid), SnmpValue.From(v.Value, Mib.Find(Oid.Parse(v.Oid))?.Syntax), DateTimeOffset.UnixEpoch)),
            Mib,
            Core1);

    // ── it is the dictionary it conceptually is ────────────────────────────────────────────────────

    [Fact]
    public void A_variable_set_is_a_dictionary_of_oid_to_value()
    {
        SnmpVariableSet system = Set(("1.3.6.1.2.1.1.1.0", "a switch"), ("1.3.6.1.2.1.1.5.0", "core-1"));

        Assert.Equal(2, system.Count);
        Assert.Equal("a switch", system[Oid.Parse("1.3.6.1.2.1.1.1.0")].As<string>());
        Assert.True(system.ContainsKey(Oid.Parse("1.3.6.1.2.1.1.5.0")));
    }

    /// <summary>And by the name the operator knows, because the MIB is right there.</summary>
    [Fact]
    public void It_is_addressable_by_name_as_well_as_by_oid()
    {
        SnmpVariableSet system = Set(("1.3.6.1.2.1.1.1.0", "a switch"), ("1.3.6.1.2.1.1.5.0", "core-1"));

        Assert.Equal("core-1", system["sysName.0"].As<string>());
        Assert.Equal("core-1", system.Get<string>("sysName.0"));
        Assert.True(system.TryGetValue("sysDescr.0", out SnmpValue descr));
        Assert.Equal("a switch", descr.As<string>());
        Assert.False(system.TryGetValue("ifInOctets.1", out _));
    }

    [Fact]
    public void Entries_carry_the_name_the_oid_resolves_to()
    {
        SnmpVariableSet system = Set(("1.3.6.1.2.1.1.5.0", "core-1"));

        SnmpVariableEntry entry = Assert.Single(system.Entries);

        Assert.Equal("sysName.0", entry.Name);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), entry.Oid);
        Assert.Equal("core-1", entry.As<string>());
    }

    [Fact]
    public void It_knows_which_target_it_came_from()
        => Assert.Equal("core-1", Set(("1.3.6.1.2.1.1.5.0", "core-1")).Target?.Name);

    // ── narrowing preserves the type ───────────────────────────────────────────────────────────────

    /// <summary>The OID axis's verb, so a subset of a variable set is a variable set.</summary>
    [Fact]
    public void Subtree_narrows_into_another_variable_set()
    {
        SnmpVariableSet all = Set(
            ("1.3.6.1.2.1.1.5.0", "core-1"),
            ("1.3.6.1.2.1.2.2.1.10.1", 500u),
            ("1.3.6.1.2.1.2.2.1.10.2", 900u));

        SnmpVariableSet counters = all.Subtree("ifInOctets");

        Assert.Equal(2, counters.Count);
        Assert.Equal("core-1", counters.Target?.Name);                      // still the same device
        Assert.Single(counters.Subtree("1.3.6.1.2.1.2.2.1.10.1"));          // and it narrows again
    }

    /// <summary>Arc-wise again, at this level too: the system branch must not swallow the snmp branch.</summary>
    [Fact]
    public void Subtree_is_measured_in_arcs()
    {
        SnmpVariableSet all = Set(("1.3.6.1.2.1.1.5.0", "core-1"), ("1.3.6.1.2.1.11.1.0", 42u));

        Assert.Single(all.Subtree("1.3.6.1.2.1.1"));
    }

    // ── comparing two instants ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// What a snapshot is <i>for</i>: two instants of one device, and the difference between them. This is
    /// the operation that would otherwise be a loop every caller writes for themselves.
    /// </summary>
    [Fact]
    public void Diff_reports_what_was_added_removed_and_changed()
    {
        SnmpVariableSet before = Set(
            ("1.3.6.1.2.1.1.5.0", "core-1"),
            ("1.3.6.1.2.1.2.2.1.10.1", 500u),
            ("1.3.6.1.2.1.2.2.1.10.9", 1u));

        SnmpVariableSet after = Set(
            ("1.3.6.1.2.1.1.5.0", "core-1"),                    // unchanged
            ("1.3.6.1.2.1.2.2.1.10.1", 900u),                   // changed
            ("1.3.6.1.2.1.2.2.1.10.2", 7u));                    // added; ….9 removed

        SnmpVariableDiff diff = before.Diff(after);

        Assert.Equal(["ifInOctets.2"], diff.Added.Select(e => e.Name));
        Assert.Equal(["ifInOctets.9"], diff.Removed.Select(e => e.Name));
        Assert.Equal(["ifInOctets.1"], diff.Changed.Select(d => d.Name));
        Assert.Equal(500u, diff.Changed[0].From.As<uint>());
        Assert.Equal(900u, diff.Changed[0].To.As<uint>());
        Assert.False(diff.IsEmpty);
    }

    [Fact]
    public void Two_identical_instants_differ_in_nothing()
    {
        SnmpVariableSet one = Set(("1.3.6.1.2.1.1.5.0", "core-1"));

        Assert.True(one.Diff(Set(("1.3.6.1.2.1.1.5.0", "core-1"))).IsEmpty);
    }

    // ── taking one off the wire ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A snapshot is a read that has been materialised, so it is one verb over anything queryable — a
    /// channel, a branch, a target, a whole scope.
    /// </summary>
    [Fact]
    public async Task A_snapshot_materialises_a_read_of_anything_queryable()
    {
        var agent = new Agent(("1.3.6.1.2.1.1.1.0", "a switch"), ("1.3.6.1.2.1.1.5.0", "core-1"));

        SnmpVariableSet snapshot = await agent.SnapshotAsync("system", Mib);

        Assert.Equal(2, snapshot.Count);
        Assert.Equal("core-1", snapshot.Get<string>("sysName.0"));
    }

    /// <summary>Across a scope it is one set per target, addressed by the name the operator knows.</summary>
    [Fact]
    public async Task A_scope_snapshots_one_set_per_target()
    {
        await using var core1 = new FathomTargetNode(
            Core1, new Device(("1.3.6.1.2.1.1.5.0", "core-1")));
        await using var core2 = new FathomTargetNode(
            Core1 with { Name = "core-2" }, new Device(("1.3.6.1.2.1.1.5.0", "core-2")));
        await using var env = new FathomEnvironment([core1, core2], mib: Mib);

        SnmpVariableSetCollection sets = await env.SnapshotAsync("system");

        Assert.Equal(2, sets.Count);
        Assert.Equal("core-1", sets["core-1"].Get<string>("sysName.0"));
        Assert.Equal("core-2", sets["core-2"].Get<string>("sysName.0"));
        Assert.Equal(["core-1", "core-2"], sets.Select(s => s.Target!.Name));
    }

    /// <summary>A scope's sets narrow together: each target's set to the branch, each still addressed by its name.</summary>
    [Fact]
    public async Task A_scope_snapshot_narrows_every_target_s_set_to_a_branch()
    {
        await using var core1 = new FathomTargetNode(
            Core1, new Device(("1.3.6.1.2.1.1.5.0", "core-1"), ("1.3.6.1.2.1.1.4.0", "noc@one")));
        await using var core2 = new FathomTargetNode(
            Core1 with { Name = "core-2" }, new Device(("1.3.6.1.2.1.1.5.0", "core-2"), ("1.3.6.1.2.1.1.4.0", "noc@two")));
        await using var env = new FathomEnvironment([core1, core2], mib: Mib);

        SnmpVariableSetCollection names = (await env.SnapshotAsync("system", Mib)).Subtree("sysName");

        Assert.Equal(["core-1", "core-2"], names.Select(set => set.Target!.Name));
        Assert.All(names, set => Assert.Single(set));
        Assert.Equal("core-2", names["core-2"].Get<string>("sysName.0"));
    }

    /// <summary>
    /// <b>A scope's read is one set per target, never one set.</b> It used to fold them: the last target to
    /// answer an OID won, so a scope's snapshot looked like one device and was neither. Now each target keeps
    /// its own answer, by name, from the devices themselves rather than from a stamp they put on.
    /// </summary>
    [Fact]
    public async Task A_scope_read_is_one_set_per_target_and_never_one_merged_set()
    {
        await using var core1 = new FathomTargetNode(
            Core1, new Device(("1.3.6.1.2.1.1.5.0", "core-1")));
        await using var core2 = new FathomTargetNode(
            Core1 with { Name = "core-2" }, new Device(("1.3.6.1.2.1.1.5.0", "core-2")));
        await using var env = new FathomEnvironment([core1, core2], mib: Mib);

        SnmpVariableSetCollection snapshot = await env.SnapshotAsync("system", Mib);
        SnmpVariableSetCollection read = await env.ReadAsync(["sysName.0"], Mib);

        Assert.Equal(["core-1", "core-2"], snapshot.Select(set => set.Target!.Name));
        Assert.Equal("core-1", snapshot["core-1"].Get<string>("sysName.0"));
        Assert.Equal("core-2", snapshot["core-2"].Get<string>("sysName.0"));
        Assert.Equal("core-2", read["core-2"].Get<string>("sysName.0"));
        Assert.False(read.TryGetValue("core-9", out _));
    }

    /// <summary>
    /// The single-set verb, reached through the plain queryable face of a scope, still refuses rather than
    /// merge — and says which verb answers per target.
    /// </summary>
    [Fact]
    public async Task The_single_set_verb_refuses_several_targets_and_names_the_per_target_one()
    {
        await using var core1 = new FathomTargetNode(
            Core1, new Device(("1.3.6.1.2.1.1.5.0", "core-1")));
        await using var core2 = new FathomTargetNode(
            Core1 with { Name = "core-2" }, new Device(("1.3.6.1.2.1.1.5.0", "core-2")));
        await using var env = new FathomEnvironment([core1, core2], mib: Mib);
        ISnmpQueryable plain = env;

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await plain.SnapshotAsync("system", Mib));

        Assert.Contains("one set per target", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A target is a scope of one, and its read is its set — not a collection of one.</summary>
    [Fact]
    public async Task A_targets_read_is_its_set()
    {
        await using var core1 = new FathomTargetNode(
            Core1, new Device(("1.3.6.1.2.1.1.5.0", "core-1")));

        SnmpVariableSet snapshot = await core1.SnapshotAsync("system", Mib);

        Assert.Equal("core-1", snapshot.Get<string>("sysName.0"));
    }

    /// <summary>A device as a channel answers: unstamped, so the tree says which target each sample came from.</summary>
    private sealed class Device(params (string Oid, object Value)[] values) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach ((string oid, object value) in values)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(Oid.Parse(oid), SnmpValue.From(value, Mib.Find(Oid.Parse(oid))?.Syntax), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }
}
