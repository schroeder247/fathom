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
/// <b>The agent's answer that it was too much.</b> RFC 3416 §4.2.1: when the response to a GET would exceed
/// the agent's message size, it answers <c>tooBig</c> with no bindings. A manager that asks the same
/// question again gets the same refusal — which is what this SDK did, every tick, forever, visibly only in
/// the log. Batching every due object into one PDU is the efficient thing right up to the device's
/// <c>msgMaxSize</c>, and a target with forty interfaces on one cadence is one <c>tooBig</c> away from
/// reporting nothing.
/// </summary>
/// <remarks>
/// <para>
/// The rule is the one every SNMP manager worth the name follows: ask again for less. A refused GET is asked
/// as two halves, each again if it must, down to one binding; a refused GETBULK is asked with half the
/// repetitions. A SET is never split — RFC 3416 §4.2.5 makes it all or nothing — and one binding that is
/// still too big is a refusal the caller must see.
/// </para>
/// <para>
/// The last test is against a real agent on a real socket: Fathom's own served agent budgets its responses
/// at RFC 3417's 1472 bytes for v1/v2c, so twenty long strings in one GET produce a genuine <c>tooBig</c>
/// on the wire, and the split has to reassemble them in order.
/// </para>
/// </remarks>
public sealed class TooBigTests
{
    private static readonly BerSnmpCodec Codec = new();
    private static readonly SnmpTarget Target = new() { Name = "agent", EndPoint = new IPEndPoint(IPAddress.Loopback, 161), Retries = 0 };

    /// <summary>
    /// An agent with a budget in bindings rather than bytes: more than <paramref name="atMost"/> in one PDU is
    /// answered tooBig, exactly as RFC 3416 §4.2.1 describes; the rest are answered with their index as the value.
    /// </summary>
    private sealed class Budgeted(int atMost, Func<Pdu, bool>? refuses = null, int rows = 1) : ISnmpExchange
    {
        public List<Pdu> Asked { get; } = [];

        /// <summary>The size of every request datagram, in the order they were sent.</summary>
        public List<int> Sizes { get; } = [];

        /// <summary>The largest datagram the host will send; past it the send is refused before the wire, as a socket's <c>MessageSize</c> is.</summary>
        public int HostLimit { get; init; } = int.MaxValue;

        /// <summary>The table a bulk step walks: <c>1.3.6.1.4.1.99.1</c> … <c>.99.{rows}</c>, each answering its arc.</summary>
        private IReadOnlyList<Varbind> Successors(Oid after, int count) =>
        [
            .. Enumerable.Range(1, rows)
                .Select(i => Oid.Parse($"1.3.6.1.4.1.99.{i}"))
                .Where(oid => oid.CompareTo(after) > 0)
                .Take(count)
                .Select(oid => new Varbind(oid, SnmpValue.Integer(oid[^1]))),
        ];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            if (request.Length > HostLimit) throw new SnmpMessageSizeException(request.Length, target, null);
            SnmpMessage question = Codec.Parse(request);
            Asked.Add(question.Pdu);
            Sizes.Add(request.Length);

            bool tooBig = question.Pdu.Type == PduType.GetBulkRequest
                ? question.Pdu.MaxRepetitions > atMost
                : question.Pdu.Varbinds.Count > atMost || (refuses?.Invoke(question.Pdu) ?? false);

            Pdu answer = tooBig
                ? new Pdu { Type = PduType.Response, RequestId = requestId, Status = SnmpErrorStatus.TooBig, ErrorIndex = 0, Varbinds = [] }
                : new Pdu
                {
                    Type = PduType.Response,
                    RequestId = requestId,
                    Varbinds = question.Pdu.Type == PduType.GetBulkRequest
                        ? Successors(question.Pdu.Varbinds[0].Oid, question.Pdu.MaxRepetitions) is { Count: > 0 } next
                            ? next
                            : [new Varbind(question.Pdu.Varbinds[0].Oid, SnmpValue.Exception(SmiType.EndOfMibView))]
                        : [.. question.Pdu.Varbinds.Select(v => new Varbind(v.Oid, SnmpValue.Integer(v.Oid[^1])))],
                };

            var buffer = new ArrayBufferWriter<byte>();
            Codec.Encode(new SnmpMessage { Version = question.Version, Community = question.Community, Pdu = answer }, buffer);
            return ValueTask.FromResult(buffer.WrittenMemory);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static IReadOnlyList<SnmpObjectReference> Objects(int count)
        => [.. Enumerable.Range(1, count).Select(i => new SnmpObjectReference(Oid.Parse($"1.3.6.1.4.1.99.{i}")))];

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        List<SnmpVariableSample> drained = [];
        await foreach (SnmpVariableSample sample in samples) drained.Add(sample);
        return drained;
    }

    // ── a refused GET is asked again for less ──────────────────────────────────────────────────────

    /// <summary>Eight objects to an agent that takes three: answered in full, in the order they were asked.</summary>
    [Fact]
    public async Task A_get_the_agent_calls_too_big_is_asked_again_in_halves_until_it_fits()
    {
        var agent = new Budgeted(atMost: 3);
        await using var channel = new SnmpChannel(Target, agent, Codec);

        List<SnmpVariableSample> answered = await DrainAsync(channel.GetAsync(Objects(8)));

        Assert.Equal(Enumerable.Range(1, 8), answered.Select(s => (int)s.Value.ToInt64()));   // every one, in order
        // 8 refused → 4 refused → 2, 2, 2, 2 answered: the half that was refused is remembered, so the
        // second four are never offered whole (they were, once, and paid a refusal of their own)
        Assert.Equal([8, 4, 2, 2, 2, 2], agent.Asked.Select(p => p.Varbinds.Count));
    }

    /// <summary>A poll that once failed every tick now completes: the split is the channel's, so every caller has it.</summary>
    [Fact]
    public async Task A_poll_over_a_too_big_plan_completes_instead_of_failing_every_tick()
    {
        var agent = new Budgeted(atMost: 2);
        await using var channel = new SnmpChannel(Target, agent, Codec);
        await using var node = new FathomTargetNode(Target, channel, clock: TimeProvider.System);

        await using FathomMonitor monitor = node.Observe(new FathomPollPlan(Objects(5), TimeSpan.FromMilliseconds(50)));
        Assert.True(await Eventually.TrueAsync(() => monitor.Status.Ticks >= 1 && monitor.Current.Count() == 5), monitor.Status.ToString());

        Assert.Equal(0, monitor.Status.Failures);
        Assert.True(monitor.Status.Ticks >= 1);
        Assert.Equal(5, monitor.Current.Count());
    }

    /// <summary>
    /// <b>The GET remembers, as the walk does.</b> What the agent refused once it will refuse again, so after
    /// a refusal the rest of the same GET is asked in the size that fitted — never offered whole again.
    /// </summary>
    [Fact]
    public async Task After_one_too_big_the_rest_of_the_get_is_asked_in_the_size_that_fitted()
    {
        var agent = new Budgeted(atMost: 4);
        await using var channel = new SnmpChannel(Target, agent, Codec);

        List<SnmpVariableSample> answered = await DrainAsync(channel.GetAsync(Objects(16)));

        Assert.Equal(Enumerable.Range(1, 16), answered.Select(s => (int)s.Value.ToInt64()));
        Assert.Equal([16, 8, 4, 4, 4, 4], agent.Asked.Select(p => p.Varbinds.Count));      // two refusals, then never again
    }

    // ── a GET larger than one datagram ─────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>M4.</b> Three hundred objects were one PDU: Net-SNMP's snmpd built a response its host would not
    /// send and stayed silent, and the manager reported a device that "did not answer". A GET is now packed
    /// into PDUs that each fit RFC 3417 §3.1's 1472 bytes — the size a UDP datagram crosses an Ethernet path
    /// in without fragmenting, and the size Fathom's own agent budgets — and the answers arrive as one GET's.
    /// </summary>
    [Fact]
    public async Task A_get_larger_than_one_datagram_is_sent_as_pdus_that_each_fit()
    {
        var agent = new Budgeted(atMost: int.MaxValue);
        await using var channel = new SnmpChannel(Target, agent, Codec);

        List<SnmpVariableSample> answered = await DrainAsync(channel.GetAsync(Objects(300)));

        Assert.Equal(Enumerable.Range(1, 300), answered.Select(s => (int)s.Value.ToInt64()));  // every one, in order
        Assert.True(agent.Asked.Count > 1, "three hundred objects are more than one datagram");
        Assert.All(agent.Sizes, size => Assert.True(size <= 1472, $"a {size}-byte request"));
        Assert.True(agent.Sizes.Take(agent.Sizes.Count - 1).All(size => size > 1300), "each PDU but the last is filled, not merely split");
    }

    /// <summary>Batching stays: a handful of objects is still one PDU (CONVENTIONS §0).</summary>
    [Fact]
    public async Task A_get_that_fits_is_still_one_pdu()
    {
        var agent = new Budgeted(atMost: int.MaxValue);
        await using var channel = new SnmpChannel(Target, agent, Codec);

        await DrainAsync(channel.GetAsync(Objects(40)));

        Assert.Single(agent.Asked);
    }

    /// <summary>
    /// A host that will not send what the agent would have taken is answered the way <c>tooBig</c> is: the
    /// GET asks again for less, and remembers.
    /// </summary>
    [Fact]
    public async Task A_get_the_host_will_not_send_is_asked_again_for_less()
    {
        var agent = new Budgeted(atMost: int.MaxValue) { HostLimit = 400 };
        await using var channel = new SnmpChannel(Target, agent, Codec);

        List<SnmpVariableSample> answered = await DrainAsync(channel.GetAsync(Objects(100)));

        Assert.Equal(Enumerable.Range(1, 100), answered.Select(s => (int)s.Value.ToInt64()));
        Assert.All(agent.Sizes, size => Assert.True(size <= 400));
    }

    /// <summary>
    /// What cannot be made smaller reaches the caller as a designed <see cref="SnmpException"/> — the one
    /// type every reader filters on — never as the socket's own exception.
    /// </summary>
    [Fact]
    public async Task One_binding_the_host_will_not_send_is_refused_as_too_large()
    {
        var agent = new Budgeted(atMost: int.MaxValue) { HostLimit = 10 };
        await using var channel = new SnmpChannel(Target, agent, Codec);

        await Assert.ThrowsAsync<SnmpMessageSizeException>(async () => await DrainAsync(channel.GetAsync(Objects(4))));
    }

    /// <summary>
    /// A SET larger than any datagram cannot be split (RFC 3416 §4.2.5) and cannot be sent: it is refused as
    /// too large before it is encoded — not as the encoder's buffer overflow in ASN.1's words.
    /// </summary>
    [Fact]
    public async Task A_set_larger_than_any_datagram_is_refused_as_too_large_before_it_is_sent()
    {
        var agent = new Budgeted(atMost: int.MaxValue);
        await using var channel = new SnmpChannel(Target, agent, Codec);
        Varbind[] values = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(new byte[70_000]))];

        await Assert.ThrowsAsync<SnmpMessageSizeException>(async () => await DrainAsync(channel.SetAsync(values)));

        Assert.Empty(agent.Asked);
    }

    // ── and where it must not ──────────────────────────────────────────────────────────────────────

    /// <summary>One binding the agent still calls too big is a refusal, not a loop.</summary>
    [Fact]
    public async Task One_binding_that_is_still_too_big_is_refused_to_the_caller()
    {
        var agent = new Budgeted(atMost: 0);
        await using var channel = new SnmpChannel(Target, agent, Codec);

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(async () => await DrainAsync(channel.GetAsync(Objects(4))));

        Assert.Equal(SnmpErrorStatus.TooBig, refused.ErrorStatus);
        // 4 → 2 → 1, and the 1 is refused: the split stopped where splitting stopped meaning anything
        Assert.Contains(agent.Asked, p => p.Varbinds.Count == 1);
    }

    /// <summary>
    /// <b>A SET is never split.</b> RFC 3416 §4.2.5 makes a SET all or nothing; two halves would be two
    /// transactions, and a device half-configured is worse than one not configured at all.
    /// </summary>
    [Fact]
    public async Task A_set_the_agent_calls_too_big_is_refused_whole()
    {
        var agent = new Budgeted(atMost: 1);
        await using var channel = new SnmpChannel(Target, agent, Codec);
        Varbind[] values = [.. Objects(4).Select(o => new Varbind(o.Oid, SnmpValue.Integer(1)))];

        await Assert.ThrowsAsync<SnmpErrorException>(async () => await DrainAsync(channel.SetAsync(values)));

        Assert.Single(agent.Asked);                                                           // asked once, whole
        Assert.Equal(4, agent.Asked[0].Varbinds.Count);
    }

    /// <summary>
    /// <b>A refused GETBULK asks again with half the repetitions — and the walk remembers.</b> Halving only
    /// the one step meant the next asked for 25 again and paid a tooBig round trip before asking for less:
    /// two datagrams per step for the length of the table. What the agent refused once it will refuse again.
    /// </summary>
    [Fact]
    public async Task A_walk_the_agent_calls_too_big_asks_for_fewer_rows_and_keeps_asking_for_fewer()
    {
        var agent = new Budgeted(atMost: 7, rows: 40);   // 25 → 12 → 6 fits; forty rows is seven steps of six
        var target = Target with { Version = SnmpVersion.V2c };
        await using var channel = new SnmpChannel(target, agent, Codec);

        List<SnmpVariableSample> walked = await DrainAsync(channel.WalkAsync(new SnmpObjectReference(Oid.Parse("1.3.6.1.4.1.99"))));

        Assert.Equal(Enumerable.Range(1, 40), walked.Select(s => (int)s.Value.ToInt64()));   // the whole table, in order
        Assert.Equal([25, 12, 6], agent.Asked.Take(3).Select(p => p.MaxRepetitions));            // halved to fit ...
        Assert.All(agent.Asked.Skip(2), p => Assert.Equal(6, p.MaxRepetitions));               // ... and never asked for more again
        Assert.Equal(2, agent.Asked.Count(p => p.MaxRepetitions > 7));                          // exactly two refusals for the whole walk
    }

    /// <summary>
    /// <b>A walk asks for the target's page size.</b> <see cref="SnmpTarget.MaxRepetitions"/> is GETBULK's
    /// max-repetitions for every step of a walk (RFC 3416 §4.2.3) — <c>fathom walk --page-size</c> — and the
    /// default stays <see cref="SnmpChannel.BulkRepetitions"/>.
    /// </summary>
    [Fact]
    public async Task A_walk_asks_each_step_for_the_target_s_max_repetitions()
    {
        var agent = new Budgeted(atMost: 100, rows: 10);
        await using var channel = new SnmpChannel(Target with { MaxRepetitions = 3 }, agent, Codec);

        List<SnmpVariableSample> walked = await DrainAsync(channel.WalkAsync(new SnmpObjectReference(Oid.Parse("1.3.6.1.4.1.99"))));

        Assert.Equal(Enumerable.Range(1, 10), walked.Select(s => (int)s.Value.ToInt64()));
        Assert.All(agent.Asked, p => Assert.Equal(3, p.MaxRepetitions));
        Assert.Equal(SnmpChannel.BulkRepetitions, Target.MaxRepetitions);
    }

    /// <summary>A page of no objects is no walk: refused where the target is written.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_max_repetitions_below_one_is_refused(int repetitions)
        => Assert.Throws<ArgumentOutOfRangeException>(() => Target with { MaxRepetitions = repetitions });

    // ── against a real agent on a real socket ──────────────────────────────────────────────────────

    /// <summary>
    /// <b>M4, on a real socket.</b> Four thousand objects are some 72,000 bytes as one PDU — more than any UDP
    /// datagram can carry, which threw the socket's "Message too long" straight through the caller. Packed,
    /// they are a few dozen datagrams, and every answer arrives in the order it was asked.
    /// </summary>
    [Fact]
    public async Task Four_thousand_objects_from_a_real_agent_arrive_whole_and_in_order()
    {
        Varbind[] served = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))];
        await using ISnmpListener agent = SnmpVariableSet.From(served, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public");
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "served", EndPoint = new IPEndPoint(IPAddress.Loopback, agent.EndPoint.Port), Retries = 0, Timeout = TimeSpan.FromSeconds(10) };
        await using var channel = new SnmpChannel(target, exchange, Codec);
        IReadOnlyList<SnmpObjectReference> asked = [.. Enumerable.Range(1, 4000).Select(i => new SnmpObjectReference(Oid.Parse($"1.3.6.1.4.1.99.{i}.0")))];

        List<SnmpVariableSample> answered = await DrainAsync(channel.GetAsync(asked));

        Assert.Equal(asked.Select(o => o.Oid), answered.Select(s => s.Object.Oid));
        Assert.All(answered, s => Assert.True(s.Value.IsException));      // nothing served there: noSuchObject, each in its place
    }

    /// <summary>
    /// Fathom's own served agent budgets a v2c response at RFC 3417's 1472 bytes, so twenty 200-byte strings
    /// in one GET are a genuine <c>tooBig</c> on the wire. Every value arrives, in order, through the split.
    /// </summary>
    [Fact]
    public async Task Twenty_long_strings_from_a_real_agent_arrive_through_the_split()
    {
        Varbind[] served = [.. Enumerable.Range(1, 20).Select(i =>
            new Varbind(Oid.Parse($"1.3.6.1.4.1.99.{i}.0"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(new string((char)('a' + i % 26), 200)))))];
        await using ISnmpListener agent = SnmpVariableSet.From(served, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public");
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "served", EndPoint = new IPEndPoint(IPAddress.Loopback, agent.EndPoint.Port), Retries = 0, Timeout = TimeSpan.FromSeconds(10) };
        await using var channel = new SnmpChannel(target, exchange, Codec);

        List<SnmpVariableSample> answered = await DrainAsync(channel.GetAsync([.. served.Select(v => new SnmpObjectReference(v.Oid))]));

        Assert.Equal(served.Select(v => v.Oid), answered.Select(s => s.Object.Oid));
        Assert.All(answered, s => Assert.Equal(200, s.Value.AsBytes().Length));
    }
}
