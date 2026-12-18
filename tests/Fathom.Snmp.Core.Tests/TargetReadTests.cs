// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>One PDU per target per read.</b> A target's branches share one channel and each keeps the objects it
/// covers, so a poll has always unioned the due slices into one datagram per cadence. A read did not: three
/// objects across three branches were three datagrams to one device, three round trips, three chances to
/// time out -- watched under a debugger, not inferred. Now the read does what the poll does.
/// </summary>
public sealed class TargetReadTests
{
    /// <summary>A channel that remembers each PDU it was asked for, and answers every object with its last arc.</summary>
    private sealed class Counting : ISnmpQueryable
    {
        public List<IReadOnlyList<SnmpObjectReference>> Asked { get; } = [];

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Asked.Add(objects);
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.Integer(o.Oid[^1]), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => GetAsync([root], cancellationToken);
    }

    private static readonly SnmpTarget Device = new() { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") };

    private static SnmpObjectReference O(string oid) => new(Oid.Parse(oid));

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        List<SnmpVariableSample> drained = [];
        await foreach (SnmpVariableSample sample in samples) drained.Add(sample);
        return drained;
    }

    /// <summary>Three objects across three branches: one PDU, every object, and nothing a branch does not cover.</summary>
    [Fact]
    public async Task Objects_across_a_targets_branches_are_one_pdu()
    {
        var channel = new Counting();
        await using var target = new FathomTargetNode(Device, channel,
        [
            new SnmpVariableScope(O("1.3.6.1.2.1.1"), channel),
            new SnmpVariableScope(O("1.3.6.1.2.1.2"), channel),
            new SnmpVariableScope(O("1.3.6.1.2.1.4"), channel),
        ]);

        List<SnmpVariableSample> answered = await DrainAsync(target.GetAsync(
            [O("1.3.6.1.2.1.1.5.0"), O("1.3.6.1.2.1.2.2.1.10.3"), O("1.3.6.1.2.1.4.1.0"), O("1.3.6.1.4.1.9.1.0")]));   // the last is nobody's branch

        IReadOnlyList<SnmpObjectReference> pdu = Assert.Single(channel.Asked);
        Assert.Equal(4, pdu.Count);                                                         // a branch carries words, not a fence
        Assert.Equal(4, answered.Count);
        Assert.All(answered, s => Assert.Equal("core-1", s.Target));
    }

    /// <summary>The same through the environment: a query reaches a target as one leaf and one PDU.</summary>
    [Fact]
    public async Task A_query_from_the_top_reaches_a_target_as_one_pdu()
    {
        var channel = new Counting();
        await using var environment = new FathomEnvironment(
        [
            FathomScope.Of("dc-a",
            [
                new FathomTargetNode(Device, channel,
                [
                    new SnmpVariableScope(O("1.3.6.1.2.1.1"), channel),
                    new SnmpVariableScope(O("1.3.6.1.2.1.2"), channel),
                ]),
            ]),
        ], name: "lab");

        List<SnmpVariableSample> answered = await DrainAsync(environment.GetAsync(
            [O("1.3.6.1.2.1.1.5.0"), O("1.3.6.1.2.1.2.2.1.10.3")], s => s.Scope == "dc-a"));

        Assert.Single(channel.Asked);
        Assert.Equal(2, answered.Count);
        Assert.All(answered, s => { Assert.Equal("lab", s.Environment); Assert.Equal("dc-a", s.Scope); Assert.Equal("core-1", s.Target); });
    }

    /// <summary>A read no branch covers is still the device's to answer: branches pace what they cover, they do not fence the rest.</summary>
    [Fact]
    public async Task A_read_no_branch_covers_is_still_asked()
    {
        var channel = new Counting();
        await using var target = new FathomTargetNode(Device, channel, [new SnmpVariableScope(O("1.3.6.1.2.1.1"), channel)]);

        Assert.Single(await DrainAsync(target.GetAsync([O("1.3.6.1.4.1.9.1.0")])));
        Assert.Equal([O("1.3.6.1.4.1.9.1.0")], Assert.Single(channel.Asked));             // asked of the device, at the device's own words
    }
}
