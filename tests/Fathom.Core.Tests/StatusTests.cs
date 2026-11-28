// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The state of the layers beneath, readable at any time.</b> A poll knows its own ticks; a monitor over
/// several folds them; a plane and a context answer with the fold. Nothing subscribes, nothing exports.
/// </summary>
public sealed class StatusTests
{
    private sealed class Wire(bool failing = false, SnmpCircuit circuit = SnmpCircuit.None) : ISnmpQueryable, ISnmpCircuit
    {
        public SnmpCircuit Circuit => circuit;

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            if (failing) throw new SnmpUnreachableException("silent");
            foreach (SnmpObjectReference o in objects) yield return new SnmpVariableSample(o, SnmpValue.Integer(1), DateTimeOffset.UnixEpoch);
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    private static async Task<bool> Until(Func<bool> condition)
    {
        for (int i = 0; i < 300; i++)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }

        return condition();
    }

    [Fact]
    public async Task A_status_folds_up_from_every_poll_beneath()
    {
        var clock = new FakeTimeProvider();
        var plan = new SnmpPollPlan(["1.3.6.1.2.1.1.5.0"], TimeSpan.FromSeconds(5));
        await using var answering = new SnmpTargetNode(new SnmpTarget { Name = "up-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) }, new Wire(), clock: clock);
        await using var silent = new SnmpTargetNode(new SnmpTarget { Name = "down-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 162) }, new Wire(failing: true), clock: clock);
        var scope = new SnmpScope("rack", [answering, silent]);
        await using SnmpMonitor monitor = scope.Observe(plan);

        SnmpPollStatus before = monitor.Status;
        Assert.Equal(2, before.Polls);
        Assert.Equal(0, before.Ticks);

        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await Until(() => monitor.Status.Ticks == 2), "both polls should have ticked once");

        SnmpPollStatus after = monitor.Status;
        Assert.Equal(2, after.Polls);
        Assert.Equal(1, after.Answering);
        Assert.Equal(1, after.Failures);
        Assert.NotNull(after.LastTickAt);
        Assert.NotNull(after.LastDuration);
        Assert.Contains("SnmpUnreachableException", after.LastFailure, StringComparison.Ordinal);
        Assert.Equal(after, new SnmpDataPlane(monitor).Status);                          // the plane answers with the same fold
    }

    /// <summary>A target whose breaker is open is counted as left alone, through every layer between the wire and the fold.</summary>
    [Fact]
    public async Task A_target_left_alone_by_its_breaker_is_counted_as_broken()
    {
        var clock = new FakeTimeProvider();
        var target = new SnmpTarget { Name = "broken-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) };
        await using var node = new SnmpTargetNode(target, new Wire(circuit: SnmpCircuit.Open), clock: clock);
        await using SnmpMonitor monitor = node.Observe(new SnmpPollPlan(["1.3.6.1.2.1.1.5.0"], TimeSpan.FromSeconds(5)));

        Assert.Equal(SnmpCircuit.Open, node.Circuit);
        Assert.Equal(1, monitor.Status.Broken);
    }

    [Fact]
    public void A_context_over_a_configuration_that_watches_nothing_has_no_polls()
    {
        using var context = FathomContext.From(new FathomConfiguration());
        Assert.Equal(SnmpPollStatus.None, context.Status);
    }
}
