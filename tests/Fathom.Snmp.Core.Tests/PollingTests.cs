// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Time.Testing;
using Xunit;

using Fathom.Snmp;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The heartbeat is the node's.</b> A branch told to observe polls on its own clock, whether or not anyone
/// reads, and there is no scheduler outside the tree. Driven by a fake clock, so these assert the cadence
/// itself; every wait is for a condition the poll must make true, never for a duration.
/// </summary>
public class PollingTests
{
    private sealed class Wire : ISnmpQueryable
    {
        public int Reads;
        public List<int> BatchSizes { get; } = [];

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref Reads);
            lock (BatchSizes) BatchSizes.Add(objects.Count);
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From("v", null), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }

    /// <summary>
    /// Two plans over the same objects are the same poll, as a record promises: the objects compare element by element,
    /// in their order, which is the PDU's, and every setting counts.
    /// </summary>
    [Fact]
    public void Two_plans_over_the_same_objects_are_the_same_poll()
    {
        FathomPollPlan one = Plan(10, "sysName.0", "sysUpTime.0"), other = Plan(10, "sysName.0", "sysUpTime.0");

        Assert.Equal(one, other);
        Assert.Equal(one.GetHashCode(), other.GetHashCode());
        Assert.NotEqual(one, Plan(10, "sysUpTime.0", "sysName.0"));
        Assert.NotEqual(one, Plan(20, "sysName.0", "sysUpTime.0"));
        Assert.NotEqual(one, one with { Stagger = TimeSpan.FromSeconds(1) });
    }

    private static FathomPollPlan Plan(int seconds, params string[] objects) =>
        new([.. objects.Select(o => (SnmpObjectReference)o)], TimeSpan.FromSeconds(seconds));

    private static SnmpVariableScope Branch(ISnmpQueryable wire, FakeTimeProvider clock, FathomPollOverrides? overrides = null)
        => new("1.3.6.1.2.1", wire, overrides, clock);

    /// <summary>
    /// <b>The correction the whole design turns on.</b> The target is polled on schedule with nobody reading;
    /// a reader that arrives later finds the poll already running, not waiting to be asked.
    /// </summary>
    [Fact]
    public async Task It_polls_with_no_reader_attached()
    {
        var clock = new FakeTimeProvider();
        var wire = new Wire();
        await using var branch = Branch(wire, clock);

        await using FathomMonitor monitor = branch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0"));   // never enumerated

        for (int i = 0; i < 3; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.True(await Until(() => wire.Reads == i + 1), $"tick {i + 1} should have read");
        }
    }

    /// <summary>One poll per branch, at its own cadence: a routing table and sysDescr never share a timer.</summary>
    [Fact]
    public async Task Different_cadences_keep_their_own_timers()
    {
        var clock = new FakeTimeProvider();
        var fast = new Wire();
        var slow = new Wire();
        await using var fastBranch = Branch(fast, clock);
        await using var slowBranch = Branch(slow, clock);

        await using FathomMonitor a = fastBranch.Observe(Plan(5, "1.3.6.1.2.1.1.1.0"));
        await using FathomMonitor b = slowBranch.Observe(Plan(30, "1.3.6.1.2.1.4.21.1.1"));

        for (int second = 5; second <= 30; second += 5)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            int expectedFast = second / 5, expectedSlow = second / 30;
            Assert.True(await Until(() => fast.Reads == expectedFast && slow.Reads == expectedSlow),
                $"at {second}s: fast {fast.Reads} (expected {expectedFast}), slow {slow.Reads} (expected {expectedSlow})");
        }
    }

    /// <summary>An offset is a first-tick delay; after it the cadence keeps its own interval, anchored where the offset put it.</summary>
    [Fact]
    public async Task An_offset_delays_the_first_tick_and_the_cadence_keeps_it()
    {
        var clock = new FakeTimeProvider();
        var prompt = new Wire();
        var held = new Wire();
        await using var promptBranch = Branch(prompt, clock);
        await using var heldBranch = Branch(held, clock);

        await using FathomMonitor a = promptBranch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0"));
        await using FathomMonitor b = heldBranch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0") with { Offset = TimeSpan.FromSeconds(4) });

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => prompt.Reads == 1), "the unoffset branch polls at its interval");
        Assert.Equal(0, held.Reads);                                  // four seconds still to go

        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(await Until(() => held.Reads == 1), "the offset branch polls four seconds later");

        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.True(await Until(() => prompt.Reads == 2), "the unoffset branch keeps its cadence");
        Assert.Equal(1, held.Reads);

        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(await Until(() => held.Reads == 2), "the offset branch keeps its offset cadence");
    }

    /// <summary>A target that fails a tick is polled again on the next one — one bad tick is not a dead loop.</summary>
    [Fact]
    public async Task A_failed_tick_does_not_stop_the_poll()
    {
        var clock = new FakeTimeProvider();
        var wire = new Exploding();
        await using var branch = Branch(wire, clock);

        await using FathomMonitor monitor = branch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0"));

        for (int i = 0; i < 3; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.True(await Until(() => wire.Attempts == i + 1), $"tick {i + 1} should have been attempted");
        }
    }

    private sealed class Exploding : ISnmpQueryable
    {
        public int Attempts;
        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> o, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Attempts);
            throw new IOException("the target did not answer");
        }
        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }

    /// <summary>
    /// A read still running when its next tick comes is never overlapped: the loop stretches to the read, and
    /// the tick it missed is taken the moment the read finishes. A slow target never piles requests onto
    /// itself, and never loses its cadence for good.
    /// </summary>
    [Fact]
    public async Task A_read_still_running_at_the_next_tick_is_not_overlapped_and_the_tick_is_taken_after_it()
    {
        var clock = new FakeTimeProvider();
        var stuck = new Stuck();
        await using var branch = Branch(stuck, clock);

        await using FathomMonitor monitor = branch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0"));

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => stuck.Attempts == 1), "the first tick starts a read");

        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50);                                         // long enough for a second read to have started, if one were going to
        Assert.Equal(1, stuck.Attempts);                              // it was not: the read is still running

        stuck.Answer();
        Assert.True(await Until(() => stuck.Attempts == 2), "the missed tick is taken as soon as the read finishes");
    }

    private sealed class Stuck : ISnmpQueryable
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Attempts;
        public void Answer() => _gate.TrySetResult();

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref Attempts);
            await _gate.Task.WaitAsync(ct);
            foreach (SnmpObjectReference o in objects) yield return new SnmpVariableSample(o, SnmpValue.From("v", null), DateTimeOffset.UnixEpoch);
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }

    /// <summary>Disposing the monitor ends its poll; the wire is never touched again.</summary>
    [Fact]
    public async Task Disposing_the_monitor_ends_the_poll()
    {
        var clock = new FakeTimeProvider();
        var wire = new Wire();
        await using var branch = Branch(wire, clock);

        FathomMonitor monitor = branch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0"));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => wire.Reads == 1), "the first tick reads");

        await monitor.DisposeAsync();
        clock.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(50);

        Assert.Equal(1, wire.Reads);
    }

    [Fact]
    public async Task Disposing_the_monitor_completes_its_readers()
    {
        var clock = new FakeTimeProvider();
        await using var branch = Branch(new Wire(), clock);
        FathomMonitor monitor = branch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0"));
        Task<List<SnmpVariableSample>> reading = DrainAsync(monitor);

        await monitor.DisposeAsync();

        Assert.Empty(await reading);                                  // completes rather than hanging
    }

    // ─────────────────────────── the materialised state ───────────────────────────

    /// <summary>
    /// <b>Current is true with nobody reading.</b> The poll maintains it, so a dashboard reads the network as
    /// it is now rather than as the last consumer happened to drain it.
    /// </summary>
    [Fact]
    public async Task Current_is_maintained_by_the_poll_not_by_a_reader()
    {
        var clock = new FakeTimeProvider();
        await using var branch = Branch(new Wire(), clock);

        await using FathomMonitor monitor = branch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.5.0"));
        Assert.Empty(monitor.Current);                                // nothing polled yet

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => monitor.Current.Count() == 2), "both objects should be current");

        Assert.Contains(monitor.Current, s => s.Object.Name == "1.3.6.1.2.1.1.1.0");
        Assert.Contains(monitor.Current, s => s.Object.Name == "1.3.6.1.2.1.1.5.0");
    }

    /// <summary>It is the LATEST of each object, not an accumulating log.</summary>
    [Fact]
    public async Task Current_keeps_the_most_recent_sample_of_each_object()
    {
        var clock = new FakeTimeProvider();
        var wire = new Wire();
        await using var branch = Branch(wire, clock);

        await using FathomMonitor monitor = branch.Observe(Plan(10, "1.3.6.1.2.1.1.1.0"));
        for (int i = 0; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.True(await Until(() => wire.Reads == i + 1));
        }

        Assert.True(await Until(() => monitor.Current.Any()));
        Assert.Single(monitor.Current);
    }

    /// <summary>
    /// A merged monitor reads every leaf at once: enumerating it attaches a reader to each, and a tick on any
    /// leaf reaches the consumer. This is the property the wrong Merge overload silently lost.
    /// </summary>
    [Fact]
    public async Task A_merged_monitor_attaches_to_every_leaf()
    {
        var clock = new FakeTimeProvider();
        var first = new Wire();
        var second = new Wire();
        await using var one = Branch(first, clock);
        await using var two = Branch(second, clock);

        await using FathomMonitor merged = FathomMonitor.Merge(
            one.Observe(Plan(10, "1.3.6.1.2.1.1.1.0")),
            two.Observe(Plan(10, "1.3.6.1.2.1.1.5.0")));
        Task<List<SnmpVariableSample>> reader = TakeAsync(merged, 2);
        Assert.True(await Until(() => merged.Readers == 2), "both leaves should have a reader attached");

        clock.Advance(TimeSpan.FromSeconds(10));
        List<SnmpVariableSample> got = await reader;

        Assert.Equal(2, got.Count);
        Assert.Contains(got, s => s.Object.Name == "1.3.6.1.2.1.1.1.0");
        Assert.Contains(got, s => s.Object.Name == "1.3.6.1.2.1.1.5.0");
    }

    /// <summary>A merged monitor's state is its children's — the same fold as the stream.</summary>
    [Fact]
    public async Task A_merged_monitors_state_is_the_union_of_its_children()
    {
        var clock = new FakeTimeProvider();
        await using var one = Branch(new Wire(), clock);
        await using var two = Branch(new Wire(), clock);

        await using FathomMonitor merged = FathomMonitor.Merge(
            one.Observe(Plan(10, "1.3.6.1.2.1.1.1.0")),
            two.Observe(Plan(10, "1.3.6.1.2.1.1.5.0")));

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => merged.Current.Count() == 2));
    }

    /// <summary>
    /// <b>Two targets at one interval are two targets.</b> Each poll delivers only what its own source
    /// answered — the tour once showed one target's values filed under another's.
    /// </summary>
    [Fact]
    public async Task Samples_reach_only_the_monitor_whose_source_produced_them()
    {
        var clock = new FakeTimeProvider();
        var first = new Wire();
        var second = new Wire();
        await using var one = Branch(first, clock);
        await using var two = Branch(second, clock);

        await using FathomMonitor a = one.Observe(Plan(10, "1.3.6.1.2.1.1.5.0"));
        await using FathomMonitor b = two.Observe(Plan(10, "1.3.6.1.2.1.1.5.0"));
        Task<List<SnmpVariableSample>> aReader = TakeAsync(a, 1);
        Task<List<SnmpVariableSample>> bReader = TakeAsync(b, 1);
        Assert.True(await Until(() => a.Readers == 1 && b.Readers == 1), "readers attached");

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => a.Current.Any() && b.Current.Any()), "both polled");

        Assert.Equal(1, first.Reads);
        Assert.Equal(1, second.Reads);
        Assert.Single(a.Current);
        Assert.Single(b.Current);
        Assert.Single(await aReader);
        Assert.Single(await bReader);
    }

    /// <summary>Wait for a condition the poll must make true — never for a duration.</summary>
    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    private static async Task<List<SnmpVariableSample>> TakeAsync(FathomMonitor monitor, int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var taken = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample s in monitor.WithCancellation(deadline.Token))
        {
            taken.Add(s);
            if (taken.Count == count) break;
        }
        return taken;
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(FathomMonitor monitor)
    {
        var drained = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample s in monitor) drained.Add(s);
        return drained;
    }
}
