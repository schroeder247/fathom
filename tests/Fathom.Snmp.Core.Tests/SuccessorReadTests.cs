// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>GETNEXT and GETBULK are verbs of the channel, not only steps of a walk.</b> RFC 3416 §4.2.2 and §4.2.3
/// are one round trip each, and an administrator reaches for them by name (<c>snmpgetnext</c>,
/// <c>snmpbulkget</c>): the channel answers exactly what one PDU of each answers, at every version that has it.
/// And a walk whose root is an instance answers that instance, as <c>snmpwalk</c> does.
/// </summary>
public sealed class SuccessorReadTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0a, 0x0b, 0x0c, 0x0e];

    private static SnmpVariableSet Served() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4200)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.2"), SnmpValue.OctetString("eth2"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.3.1"), SnmpValue.Integer(6)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.3.2"), SnmpValue.Integer(6)),
    ], Mib);

    private static UsmUser Operator() => UsmUsers.Define("operator", u => u
        .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
        .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

    private sealed class Agent : IAsyncDisposable
    {
        private readonly ISnmpListener _listener;
        private readonly UdpSnmpExchange _exchange = new();

        public Agent(SnmpVersion version)
        {
            UsmUser user = Operator();
            _listener = new UdpSnmpListener(
                new SnmpAgent(Served()), new IPEndPoint(IPAddress.Loopback, 0), new BerSnmpCodec(),
                usm: new UsmEngine(EngineId, [user]));
            var target = new SnmpTarget
            {
                Name = "core-1",
                EndPoint = _listener.EndPoint,
                Version = version,
                User = version == SnmpVersion.V3 ? user : null,
                Retries = 0,
                Timeout = TimeSpan.FromSeconds(5),
            };
            Channel = version == SnmpVersion.V3
                ? new V3SnmpChannel(_exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(), target)
                : new SnmpChannel(target, _exchange, new BerSnmpCodec());
        }

        public ISnmpChannel Channel { get; }

        public async ValueTask DisposeAsync()
        {
            await _exchange.DisposeAsync();
            await _listener.DisposeAsync();
        }
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in samples) got.Add(sample);
        return got;
    }

    [Theory]
    [InlineData(SnmpVersion.V1)]
    [InlineData(SnmpVersion.V2c)]
    [InlineData(SnmpVersion.V3)]
    public async Task GetNextAsync_answers_each_object_s_successor_in_one_round_trip(SnmpVersion version)
    {
        await using var agent = new Agent(version);

        List<SnmpVariableSample> next = await DrainAsync(agent.Channel.GetNextAsync(["1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.5"]));

        Assert.Equal(["1.3.6.1.2.1.1.3.0", "1.3.6.1.2.1.1.5.0"], next.Select(s => s.Object.Oid.ToString()));
        Assert.Equal("core-1", next[1].Value.As<string>());
        Assert.All(next, s => Assert.Equal("core-1", s.Target));
    }

    /// <summary>
    /// RFC 3416 §4.2.3: the first N objects get one successor each, the rest up to M successors, interleaved
    /// row by row — exactly what <c>snmpbulkget -Cn1 -Cr2</c> prints.
    /// </summary>
    [Theory]
    [InlineData(SnmpVersion.V2c)]
    [InlineData(SnmpVersion.V3)]
    public async Task GetBulkAsync_answers_non_repeaters_once_and_the_rest_max_repetitions_times(SnmpVersion version)
    {
        await using var agent = new Agent(version);

        List<SnmpVariableSample> bulk = await DrainAsync(agent.Channel.GetBulkAsync(
            ["1.3.6.1.2.1.1.1", "1.3.6.1.2.1.2.2.1.2", "1.3.6.1.2.1.2.2.1.3"], nonRepeaters: 1, maxRepetitions: 2));

        Assert.Equal(
            ["1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.2.2.1.2.1", "1.3.6.1.2.1.2.2.1.3.1", "1.3.6.1.2.1.2.2.1.2.2", "1.3.6.1.2.1.2.2.1.3.2"],
            bulk.Select(s => s.Object.Oid.ToString()));
    }

    [Fact]
    public async Task GetBulkAsync_is_refused_on_v1_where_the_PDU_does_not_exist()
    {
        await using var agent = new Agent(SnmpVersion.V1);

        await Assert.ThrowsAsync<NotSupportedException>(() => DrainAsync(agent.Channel.GetBulkAsync(["1.3.6.1.2.1.1"], 0, 2)));
    }

    [Fact]
    public async Task GetBulkAsync_refuses_counts_the_PDU_cannot_carry()
    {
        await using var agent = new Agent(SnmpVersion.V2c);

        Assert.Throws<ArgumentOutOfRangeException>(() => agent.Channel.GetBulkAsync(["1.3.6.1.2.1.1"], -1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => agent.Channel.GetBulkAsync(["1.3.6.1.2.1.1"], 0, -1));
    }

    /// <summary>
    /// <c>snmpwalk host sysName.0</c> prints sysName.0: a walk whose subtree holds nothing beneath its root
    /// asks for the root itself. Returning nothing for an object the device plainly has is a wrong answer.
    /// </summary>
    [Theory]
    [InlineData(SnmpVersion.V1)]
    [InlineData(SnmpVersion.V2c)]
    [InlineData(SnmpVersion.V3)]
    public async Task A_walk_rooted_at_an_instance_answers_that_instance(SnmpVersion version)
    {
        await using var agent = new Agent(version);

        List<SnmpVariableSample> walked = await DrainAsync(agent.Channel.WalkAsync("1.3.6.1.2.1.1.5.0"));

        SnmpVariableSample only = Assert.Single(walked);
        Assert.Equal("1.3.6.1.2.1.1.5.0", only.Object.Oid.ToString());
        Assert.Equal("core-1", only.Value.As<string>());
    }

    [Theory]
    [InlineData(SnmpVersion.V1)]
    [InlineData(SnmpVersion.V2c)]
    [InlineData(SnmpVersion.V3)]
    public async Task A_walk_of_a_subtree_the_device_does_not_hold_still_answers_nothing(SnmpVersion version)
    {
        await using var agent = new Agent(version);

        Assert.Empty(await DrainAsync(agent.Channel.WalkAsync("1.3.6.1.2.1.1.9")));
    }

    [Fact]
    public async Task The_MIB_channel_resolves_and_names_what_a_successor_read_answers()
    {
        await using var agent = new Agent(SnmpVersion.V2c);
        ISnmpChannel named = agent.Channel.WithMib(Mib);

        SnmpVariableSample next = Assert.Single(await DrainAsync(named.GetNextAsync(["sysDescr"])));
        List<SnmpVariableSample> bulk = await DrainAsync(named.GetBulkAsync(["ifDescr"], 0, 2));

        Assert.Equal("sysDescr.0", next.Object.Name);
        Assert.Equal(["ifDescr.1", "ifDescr.2"], bulk.Select(s => s.Object.Name));
    }

    [Fact]
    public async Task A_channel_confined_to_a_subtree_refuses_a_successor_read_outside_it()
    {
        await using var agent = new Agent(SnmpVersion.V2c);
        ISnmpChannel confined = agent.Channel.WithinSubtree("1.3.6.1.2.1.2");

        Assert.Throws<SnmpRefusedException>(() => confined.GetNextAsync(["1.3.6.1.2.1.1.5.0"]));
        Assert.Throws<SnmpRefusedException>(() => confined.GetBulkAsync(["1.3.6.1.2.1.1"], 0, 2));
    }

    [Fact]
    public async Task A_twin_answers_successor_reads_from_what_it_holds()
    {
        SnmpTwin twin = SnmpTwin.From(Served());

        SnmpVariableSample next = Assert.Single(await DrainAsync(twin.GetNextAsync(["1.3.6.1.2.1.1.5.0"])));
        List<SnmpVariableSample> bulk = await DrainAsync(twin.GetBulkAsync(["1.3.6.1.2.1.2.2.1.3.1"], 0, 3));

        Assert.Equal("1.3.6.1.2.1.2.2.1.2.1", next.Object.Oid.ToString());
        Assert.Equal(["1.3.6.1.2.1.2.2.1.3.2", "1.3.6.1.2.1.2.2.1.3.2"], bulk.Select(s => s.Object.Oid.ToString()));
        Assert.True(bulk[1].Value.IsException);       // endOfMibView, as an agent says it
    }
}
