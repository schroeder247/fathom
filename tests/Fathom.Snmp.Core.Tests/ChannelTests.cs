// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The channel is a node like any other, and it streams.</b> The archived SDK returned
/// <c>Task&lt;IReadOnlyList&lt;Varbind&gt;&gt;</c> here, so a walk materialised before the caller saw a row.
/// These assert the replacement: samples arrive as they decode, the target is stamped on each, and the
/// protocol's request/reply shape stays below the interface where it belongs.
/// </summary>
public class ChannelTests
{
    private static readonly BerSnmpCodec Codec = new();

    private static readonly SnmpTarget Target = new()
    {
        Name = "core-1",
        EndPoint = new IPEndPoint(IPAddress.Loopback, 161),
        Community = "public",
        Timeout = TimeSpan.FromSeconds(2),
    };

    /// <summary>An agent in a delegate: it answers whatever it is asked, and counts the asking.</summary>
    private sealed class Agent(Func<Pdu, Pdu> answer) : ISnmpExchange
    {
        public int Exchanges { get; private set; }
        public List<Pdu> Asked { get; } = [];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            Exchanges++;
            SnmpMessage question = Codec.Parse(request);
            Asked.Add(question.Pdu);

            var buffer = new ArrayBufferWriter<byte>();
            Codec.Encode(new SnmpMessage
            {
                Version = question.Version,
                Community = question.Community,
                Pdu = answer(question.Pdu) with { Type = PduType.Response, RequestId = requestId },
            }, buffer);
            return ValueTask.FromResult(buffer.WrittenMemory);
        }

        public List<ReadOnlyMemory<byte>> Sent { get; } = [];

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
        {
            Sent.Add(datagram);
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static Pdu Echo(Pdu asked) => asked with
    {
        Varbinds = [.. asked.Varbinds.Select(v => new Varbind(v.Oid, SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"v:{v.Oid}"))))],
    };

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> stream)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample s in stream) got.Add(s);
        return got;
    }

    [Fact]
    public async Task A_read_yields_one_sample_per_object_stamped_with_its_target()
    {
        var agent = new Agent(Echo);
        await using var channel = new SnmpChannel(Target, agent, Codec);

        List<SnmpVariableSample> got = await DrainAsync(
            channel.GetAsync(["1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.5.0"]));

        Assert.Equal(2, got.Count);
        Assert.All(got, s => Assert.Equal("core-1", s.Target));
        Assert.Equal(1, agent.Exchanges);                       // both objects in ONE pdu
        Assert.Equal(2, Assert.Single(agent.Asked).Count);
    }

    /// <summary>
    /// The property the old shape could not have: the first sample is available before the request has
    /// finished being consumed. Asserted by taking one and stopping — a materialising channel would have had
    /// to decode everything first.
    /// </summary>
    /// <remarks>
    /// The agent answers all five hundred objects that were asked for, one binding each. It used to be asked
    /// for <b>one</b> object and answer five hundred, which no conformant agent may do (RFC 3416 §4.2.1) —
    /// harmless while nothing checked, and refused the moment the channel started checking
    /// (<c>HostilePeerTests</c>). A test is not allowed to depend on a peer that cannot exist.
    /// </remarks>
    [Fact]
    public async Task A_read_streams_rather_than_materialising()
    {
        SnmpObjectReference[] objects = [.. Enumerable.Range(0, 500)
            .Select(i => new SnmpObjectReference($"ifIndex.{i}", Oid.Parse($"1.3.6.1.2.1.2.2.1.1.{i}")))];
        var agent = new Agent(asked => asked with
        {
            Varbinds = [.. asked.Varbinds.Select((binding, i) => new Varbind(binding.Oid, SnmpValue.Integer(i)))],
        });
        await using var channel = new SnmpChannel(Target, agent, Codec);

        await foreach (SnmpVariableSample first in channel.GetAsync(objects))
        {
            Assert.Equal("1.3.6.1.2.1.2.2.1.1.0", first.Object.Name);   // the wire OID: the channel names nothing, WithNames does
            return;                                             // stopped after one of five hundred
        }

        Assert.Fail("the channel yielded nothing");
    }

    [Fact]
    public async Task A_channel_carries_its_target()
    {
        await using var channel = new SnmpChannel(Target, new Agent(Echo), Codec);

        Assert.Equal("core-1", channel.Target.Name);
    }

    /// <summary>An error status from the agent is the agent's answer, not a transport failure.</summary>
    [Fact]
    public async Task An_error_status_surfaces_as_an_snmp_exception()
    {
        var agent = new Agent(asked => asked with { ErrorStatus = 5, ErrorIndex = 1 });   // genErr
        await using var channel = new SnmpChannel(Target, agent, Codec);

        SnmpErrorException failed = await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await DrainAsync(channel.GetAsync(["1.3.6.1.2.1.1.1.0"])));

        Assert.Equal(SnmpErrorStatus.GenErr, failed.ErrorStatus);
    }

    /// <summary>A write is a read of the result, so it yields like everything else.</summary>
    [Fact]
    public async Task A_write_yields_what_the_agent_now_holds()
    {
        var agent = new Agent(Echo);
        await using var channel = new SnmpChannel(Target, agent, Codec);

        List<SnmpVariableSample> got = await DrainAsync(channel.SetAsync(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("renamed"u8.ToArray()))]));

        Assert.Equal(PduType.SetRequest, Assert.Single(agent.Asked).Type);
        Assert.Single(got);
    }

    /// <summary>A walk asks again from where the last answer left off, and stops when the subtree does.</summary>
    [Fact]
    public async Task A_walk_follows_the_subtree_and_stops_at_its_edge()
    {
        int next = 1;
        var agent = new Agent(asked =>
        {
            Oid oid = next <= 3
                ? Oid.Parse($"1.3.6.1.2.1.1.{next}.0")
                : Oid.Parse("1.3.6.1.2.1.2.1.0");             // outside the subtree: the walk ends here
            next++;
            return asked with { Varbinds = [new Varbind(oid, SnmpValue.Integer(next))] };
        });
        await using var channel = new SnmpChannel(Target, agent, Codec);

        List<SnmpVariableSample> got = await DrainAsync(channel.WalkAsync("1.3.6.1.2.1.1"));

        Assert.Equal(3, got.Count);                             // three inside, and the fourth ended it
        Assert.All(got, s => Assert.StartsWith("1.3.6.1.2.1.1.", s.Object.Name, StringComparison.Ordinal));
    }
}
