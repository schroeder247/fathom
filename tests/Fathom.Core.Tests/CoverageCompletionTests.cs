// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Time.Testing;
using Xunit;

using Fathom.Snmp;

namespace Fathom.Core.Tests;

/// <summary>
/// The last six lines of the core that nothing else reached. Written deliberately rather than to move a
/// number: each one is a real claim, and three of them are the kind that would have been believed rather
/// than checked — a walk folding through a container, the offset actually delaying a first tick, and a
/// branch reporting itself a leaf.
/// </summary>
public class CoverageCompletionTests
{
    private sealed class Wire : ISnmpQueryable
    {
        private int _reads;

        public List<SnmpObjectReference> Walks { get; } = [];

        public int Reads => Volatile.Read(ref _reads);

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref _reads);
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From("v", null), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
        {
            lock (Walks) Walks.Add(root);
            return GetAsync([root], ct);
        }
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> stream)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample s in stream) got.Add(s);
        return got;
    }

    /// <summary>
    /// A walk folds through containers exactly as a read does — the same Gather, so a walk of a rack is its
    /// targets' walks merged and stamped. Nothing had exercised the container's walk path.
    /// </summary>
    [Fact]
    public async Task A_walk_folds_through_the_tree_and_is_stamped()
    {
        var wire = new Wire();
        var rack = new SnmpContainer("rack-a",
            [new SnmpContainer("core-1", [new SnmpVariableScope("1.3.6.1.2.1.1", wire)], SnmpTier.Target),
             new SnmpContainer("core-2", [new SnmpVariableScope("1.3.6.1.2.1.1", wire)], SnmpTier.Target)],
            SnmpTier.Scope);

        List<SnmpVariableSample> got = await DrainAsync(rack.WalkAsync("1.3.6.1.2.1.1"));

        Assert.Equal(2, got.Count);                                   // one per target
        Assert.All(got, s => Assert.Equal("rack-a", s.Scope));        // stamped on the way up
        Assert.Contains(got, s => s.Target == "core-1");
        Assert.Contains(got, s => s.Target == "core-2");
    }

    /// <summary>
    /// <b>An offset holds a target back, and then it polls.</b> Asserted against an identical schedule with
    /// no offset, because that is the claim: the offset is what separates two targets that would otherwise
    /// tick together. Comparing the two is also the only form of this assertion that does not depend on when
    /// a lazily-created timer is anchored under a fake clock.
    /// </summary>
    [Fact]
    public async Task An_offset_holds_a_target_back_and_then_it_polls()
    {
        var clock = new FakeTimeProvider();
        var promptWire = new Wire();
        var heldWire = new Wire();
        await using var prompt = new SnmpVariableScope("1.3.6.1.2.1.1", promptWire, null, clock);
        await using var held = new SnmpVariableScope("1.3.6.1.2.1.1", heldWire, null, clock);

        SnmpPollPlan plan = new(["1.3.6.1.2.1.1.1"], TimeSpan.FromSeconds(10));
        await using SnmpMonitor promptly = prompt.Observe(plan);
        await using SnmpMonitor later = held.Observe(plan with { Offset = TimeSpan.FromSeconds(30) });

        // An unoffset poll creates its timer synchronously in Observe, so the clock may move at once.
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(await Until(() => promptWire.Reads >= 1), "an unoffset target polls at its interval");
        Assert.Equal(0, heldWire.Reads);                              // the offset is still holding it

        // Advanced in interval-sized steps rather than one jump. The offset is a Task.Delay and the timer
        // is created by its continuation, so the timer is anchored wherever that continuation ran — a single
        // large jump moves the clock past a timer that does not exist yet.
        for (int i = 0; i < 12 && heldWire.Reads == 0; i++) { clock.Advance(TimeSpan.FromSeconds(10)); await Settle(); }

        Assert.True(heldWire.Reads >= 1, "the offset should hold a target back, not silence it");

        static async Task Settle() { for (int i = 0; i < 40; i++) await Task.Yield(); await Task.Delay(30); }

        // Wait for the CONDITION, not for a duration. A fixed sleep asserts how fast a continuation chain
        // runs, which is a property of the machine and the rest of the suite running beside it -- this test
        // failed roughly half the time under full-suite load and never in isolation, which is the signature.
        // The deadline is generous because it is only ever paid by a genuine failure; a passing run returns
        // on the first poll that sees the read.
        static async Task<bool> Until(Func<bool> condition)
        {
            for (int i = 0; i < 200; i++)
            {
                if (condition()) return true;
                await Task.Yield();
                await Task.Delay(10);
            }

            return condition();
        }
    }

    /// <summary>A branch is a leaf: the wire is beneath it, not another node.</summary>
    [Fact]
    public void A_branch_reports_itself_a_leaf()
        => Assert.Empty(new SnmpVariableScope("1.3.6.1.2.1.1", new Wire()).Children);

    /// <summary>A reference prints as what it names, so a log line reads as the operator wrote it.</summary>
    [Fact]
    public void An_object_reference_prints_as_its_name()
    {
        SnmpObjectReference reference = "sysUpTimeInstance";

        Assert.Equal("sysUpTimeInstance", reference.ToString());
        Assert.Equal("sysUpTimeInstance", $"{reference}");
    }
}
