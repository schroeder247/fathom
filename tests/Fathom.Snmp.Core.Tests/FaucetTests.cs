// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>One stream out per consumer.</b> A second consumer asks for its own by observing again — there is no
/// subscriber registry, no broadcast, and nothing in the SDK that multiplies data on anyone's behalf.
/// </summary>
/// <remarks>
/// <para>
/// The question this answers is the one that tempts every SDK into a fan-out: what happens when two
/// dashboards want the same samples? Here they each call <c>Observe</c>, and the containment model does the
/// rest — two independent streams, each with its own buffer, neither pacing the other.
/// </para>
/// <para>
/// Each observation is the node's own poll with its own buffer; two observers of one branch are two polls.
/// Two dashboards wanting one stream share it above the SDK, with the consumer's own <c>Publish()</c>.
/// </para>
/// </remarks>
public class FaucetTests
{
    /// <summary>
    /// <b>The target is the micro-scheduler, and the collection is the batch.</b> A target's branches share one
    /// channel, so the branches due at one cadence go out as one poll — one datagram per tick — by
    /// composition at the target node. A branch with its own cadence is its own poll.
    /// </summary>
    [Fact]
    public async Task A_targets_branches_sharing_a_cadence_share_one_read()
    {
        var clock = new FakeTimeProvider();
        var wire = new Wire();
        await using var target = new FathomTargetNode(
            new SnmpTarget { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) },
            wire,
            [
                new SnmpVariableScope("1.3.6.1.2.1.1", wire, null, clock),
                new SnmpVariableScope("1.3.6.1.2.1.2", wire, null, clock),
                new SnmpVariableScope("1.3.6.1.2.1.4", wire, new FathomPollOverrides(Interval: TimeSpan.FromSeconds(5)), clock),
            ],
            clock: clock);

        await using FathomMonitor monitor = target.Observe(new FathomPollPlan(
            ["1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.2.1.0", "1.3.6.1.2.1.4.1.0"], TimeSpan.FromSeconds(10)));

        Assert.Equal(2, monitor.Leaves);                      // system + interfaces as one, ip on its own cadence
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<List<int>> reader = TakeAsync(monitor, 4, deadline.Token);
        for (int i = 0; i < 200 && monitor.Readers < monitor.Leaves; i++) await Task.Delay(10);   // attached before the clock moves
        clock.Advance(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 200 && wire.Reads < 1; i++) await Task.Delay(10);
        clock.Advance(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 200 && wire.Reads < 3; i++) await Task.Delay(10);

        // Ten seconds: one read for the two branches at 10 s, and two reads of the 5 s branch — never one per branch.
        Assert.Equal(3, wire.Reads);
        Assert.Equal(4, (await reader).Count);                // two objects once, one object twice
    }

    private sealed class Wire : ISnmpQueryable
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            int read = Interlocked.Increment(ref _reads);
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.Integer(read), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }

    private static async Task<List<int>> TakeAsync(FathomMonitor monitor, int count, CancellationToken ct)
    {
        var got = new List<int>();
        await foreach (SnmpVariableSample s in monitor.WithCancellation(ct))
        {
            got.Add(s.Value.As<int>());
            if (got.Count == count) break;
        }

        return got;
    }

    [Fact]
    public async Task Two_consumers_each_observe_and_each_gets_a_complete_stream()
    {
        var clock = new FakeTimeProvider();
        var wire = new Wire();
        await using var target = new FathomTargetNode(
            new SnmpTarget { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") },
            wire,
            [new SnmpVariableScope("1.3.6.1.2.1", wire, null, clock)],
            clock: clock);

        var plan = new FathomPollPlan(["1.3.6.1.2.1.1.1.0"], TimeSpan.FromSeconds(10));

        await using FathomMonitor first = target.Observe(plan);
        await using FathomMonitor second = target.Observe(plan);

        using var give_up = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<List<int>> a = TakeAsync(first, 2, give_up.Token);
        Task<List<int>> b = TakeAsync(second, 2, give_up.Token);
        for (int i = 0; i < 200 && (first.Readers < 1 || second.Readers < 1); i++) await Task.Delay(10);

        for (int i = 0; i < 6 && (!a.IsCompleted || !b.IsCompleted); i++)
        {
            for (int settle = 0; settle < 60; settle++) await Task.Yield();
            clock.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(20);
        }

        // Each consumer saw every tick it waited for -- one sample per tick from its own poll, not alternate
        // ticks split between them. Two polls make two reads a tick, so the counters interleave: 1,2 then 3,4.
        Assert.Equal(2, (await a).Count);
        Assert.Equal(2, (await b).Count);
        Assert.Equal([1, 2, 3, 4], (await a).Concat(await b).Order());
    }

    /// <summary>A second observer of one branch is a second poll: its own buffer, its own read, nothing shared.</summary>
    [Fact]
    public async Task A_second_observer_is_its_own_poll()
    {
        var clock = new FakeTimeProvider();
        var wire = new Wire();
        await using var branch = new SnmpVariableScope("1.3.6.1.2.1", wire, null, clock);

        var plan = new FathomPollPlan(["1.3.6.1.2.1.1.1.0"], TimeSpan.FromSeconds(10));

        await using FathomMonitor first = branch.Observe(plan);
        await using FathomMonitor second = branch.Observe(plan);

        clock.Advance(TimeSpan.FromSeconds(10));
        for (int i = 0; i < 200 && wire.Reads == 0; i++) await Task.Delay(10);

        for (int i = 0; i < 200 && wire.Reads < 2; i++) await Task.Delay(10);
        Assert.Equal(2, wire.Reads);                          // two observers, two polls, two reads
    }
}
