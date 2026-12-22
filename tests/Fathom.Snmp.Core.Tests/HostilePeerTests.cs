// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What happens when the peer does not behave.</b> Every other fake agent in this suite answers
/// correctly, which is what a cooperating device does — and it is why a whole class of defect survived a
/// green suite: nothing ever asked what the manager does with a reply that is well-formed and <i>wrong</i>.
/// </summary>
/// <remarks>
/// <para>
/// A conformant answer is not the interesting case. RFC 3416 §4.2.1 requires a GET response to carry one
/// binding per requested object, in order, which means the manager is entitled to <b>check</b> — and if it
/// does not, a peer can hand back any value for any object and nothing downstream can tell. Under v1 and
/// v2c there is no authentication at all, so "the peer" includes anyone on the path.
/// </para>
/// <para>
/// These are deliberately adversarial. Each one is a lie a real device tells (a short reply past the end of
/// a table, a v1 agent ending a walk) or a lie an attacker tells (a substituted binding), and each asserts
/// the manager refuses it or terminates rather than believing it or spinning.
/// </para>
/// </remarks>
public sealed class HostilePeerTests
{
    private static readonly BerSnmpCodec Codec = new();

    private static SnmpTarget Target(SnmpVersion version = SnmpVersion.V2c) => new()
    {
        Name = "core-1",
        EndPoint = new IPEndPoint(IPAddress.Loopback, 161),
        Community = "public",
        Version = version,
        Timeout = TimeSpan.FromSeconds(2),
    };

    /// <summary>
    /// A peer that answers however the test tells it to, including badly. Unlike the cooperative fakes, it
    /// does not stamp the request id back on for you, so a test can forge that too.
    /// </summary>
    /// <remarks>
    /// It refuses to be asked more than <paramref name="patience"/> times. A manager that cannot decide a
    /// walk is over would otherwise hang the suite instead of failing it, and a hang reads as infrastructure
    /// trouble rather than as the defect it is.
    /// </remarks>
    private sealed class Liar(Func<Pdu, Pdu> answer, int patience = 8) : ISnmpExchange
    {
        public int Exchanges { get; private set; }

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            if (++Exchanges > patience)
                throw new InvalidOperationException(
                    $"the manager asked {Exchanges} times without deciding it was done; a peer that never " +
                    "advances the walk must end it, not re-ask (RFC 3416 §4.2.3)");

            SnmpMessage question = Codec.Parse(request);
            var buffer = new ArrayBufferWriter<byte>();
            Codec.Encode(new SnmpMessage
            {
                Version = question.Version,
                Community = question.Community,
                Pdu = answer(question.Pdu) with { Type = PduType.Response, RequestId = requestId },
            }, buffer);
            return ValueTask.FromResult(buffer.WrittenMemory);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        var read = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in samples) read.Add(sample);
        return read;
    }

    // ── a walk that cannot be talked into running for ever ─────────────────────────────────────────

    /// <summary>
    /// <b>An empty reply ends the walk, as cut short.</b> RFC 3416 §4.2.3 lets a responder return fewer bindings than
    /// max-repetitions asked for, down to none, so a reply with an empty variable-binding list is a legal answer: an
    /// agent trims that far when not even one binding fits. It is also the one answer that advances nothing.
    /// </summary>
    /// <remarks>
    /// The walk's three ends — an exception value, an OID outside the subtree, an OID that did not increase
    /// — are all read off a binding. With no bindings to read, none of them can fire, so a loop that tests
    /// them only per binding re-sends the identical request at full speed for ever: a flood aimed at the device by its
    /// own manager. So the walk asks once; and since an empty answer is not the end of the view, it says it was cut
    /// short (beta PROTO-001: a walk that stopped there quietly read a table with its tail missing as the whole table).
    /// </remarks>
    [Fact]
    public async Task A_reply_with_no_variable_bindings_cuts_the_walk_short_rather_than_asking_again()
    {
        var peer = new Liar(_ => new Pdu { Type = PduType.Response, Varbinds = [] });
        var channel = new SnmpChannel(Target(), peer, Codec);

        await Assert.ThrowsAsync<SnmpProtocolException>(() => DrainAsync(channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))));

        Assert.Equal(1, peer.Exchanges);
    }

    /// <summary>
    /// The rows read before an empty answer are the caller's, and the walk then fails rather than completes: the
    /// agent answered two rows, then nothing, and the walk is not the whole subtree.
    /// </summary>
    [Fact]
    public async Task An_empty_reply_after_rows_yields_the_rows_then_says_the_walk_was_cut_short()
    {
        var peer = new Liar(request => request.Varbinds[0].Oid.Equals(Oid.Parse("1.3.6.1.2.1.1"))
            ? new Pdu
            {
                Type = PduType.Response,
                Varbinds =
                [
                    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a"u8.ToArray())),
                    new Varbind(Oid.Parse("1.3.6.1.2.1.1.2.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.8072"))),
                ],
            }
            : new Pdu { Type = PduType.Response, Varbinds = [] });
        var channel = new SnmpChannel(Target(), peer, Codec);
        var read = new List<SnmpVariableSample>();

        await Assert.ThrowsAsync<SnmpProtocolException>(async () =>
        {
            await foreach (SnmpVariableSample sample in channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))) read.Add(sample);
        });

        Assert.Equal(2, read.Count);
        Assert.Equal(2, peer.Exchanges);
    }

    /// <summary>
    /// <b>A peer that never advances ends the walk, and the walk says it was cut short.</b> RFC 3416 §4.2.2:
    /// each binding answers with the lexicographic successor, so the OIDs a responder returns must increase,
    /// and a manager that does not check is at the mercy of one that does not. A device answering the same
    /// binding for ever — a firmware bug as often as a lie — turns the manager's own walk into an unbounded
    /// flood aimed at it, and the enumeration never completes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the rule the <see cref="Liar"/>'s patience message has always named and no test has ever
    /// stated. Found by mutation: neutering the non-increasing check left the whole suite green.
    /// </para>
    /// <para>
    /// The rows already read are the caller's, and are yielded; what follows them is a failure, not an end.
    /// Ended quietly, a walk the agent broke off was indistinguishable from one it finished, and a table with
    /// its tail missing was read as the whole table.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_peer_that_answers_the_same_oid_for_ever_ends_the_walk_as_a_protocol_failure()
    {
        Oid stuck = Oid.Parse("1.3.6.1.2.1.1.1.0");
        var peer = new Liar(_ => new Pdu
        {
            Type = PduType.Response,
            Varbinds = [new Varbind(stuck, SnmpValue.OctetString("same again"u8.ToArray()))],
        });
        var channel = new SnmpChannel(Target(), peer, Codec);
        var read = new List<SnmpVariableSample>();

        SnmpProtocolException cut = await Assert.ThrowsAsync<SnmpProtocolException>(async () =>
        {
            await foreach (SnmpVariableSample sample in channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))) read.Add(sample);
        });

        Assert.Single(read);                    // the first answer is legitimate; the repeat is not
        Assert.Contains("not increasing", cut.Message, StringComparison.Ordinal);
        Assert.Contains(stuck.ToString(), cut.Message, StringComparison.Ordinal);
        // Two, and two is right: the manager cannot know the peer is stuck until it has asked again and been
        // given the same OID back. What matters is that there is a second and not a third -- the guard fires
        // on the repeat rather than the walk running until something else stops it.
        Assert.Equal(2, peer.Exchanges);
    }

    /// <summary>
    /// <b>A peer that always has one more object does not choose how much the manager reads.</b> The increasing
    /// check ends a walk that loops; it does not end one that climbs for ever, and the object identifiers under
    /// a subtree are without end. The walk stops at <see cref="SnmpTarget.MaxWalkRows"/>, as cut short, with the
    /// rows read before it yielded.
    /// </summary>
    [Fact]
    public async Task A_peer_that_always_has_one_more_object_is_walked_only_as_far_as_the_target_allows()
    {
        uint next = 0;
        var peer = new Liar(
            _ => new Pdu { Type = PduType.Response, Varbinds = [new Varbind(Oid.Parse($"1.3.6.1.2.1.1.{++next}"), SnmpValue.Integer(1))] },
            patience: 100);
        var channel = new SnmpChannel(Target() with { MaxWalkRows = 5 }, peer, Codec);
        var read = new List<SnmpVariableSample>();

        SnmpProtocolException cut = await Assert.ThrowsAsync<SnmpProtocolException>(async () =>
        {
            await foreach (SnmpVariableSample sample in channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))) read.Add(sample);
        });

        Assert.Equal(5, read.Count);
        Assert.Contains("cut short at 5 objects", cut.Message, StringComparison.Ordinal);
        Assert.Contains("MaxWalkRows", cut.Message, StringComparison.Ordinal);
        Assert.Equal(6, peer.Exchanges);
        Assert.Throws<ArgumentOutOfRangeException>(() => Target() with { MaxWalkRows = 0 });
    }

    /// <summary>
    /// <b>And a peer that walks backwards ends it the same way.</b> Strictly decreasing OIDs would re-traverse
    /// ground the walk has already covered, so the rule is that the OID must <i>increase</i>, not merely differ.
    /// </summary>
    [Fact]
    public async Task A_peer_that_walks_backwards_ends_the_walk_as_a_protocol_failure()
    {
        Oid[] downhill = [Oid.Parse("1.3.6.1.2.1.1.5.0"), Oid.Parse("1.3.6.1.2.1.1.3.0"), Oid.Parse("1.3.6.1.2.1.1.1.0")];
        int step = 0;
        var peer = new Liar(_ => new Pdu
        {
            Type = PduType.Response,
            Varbinds = [new Varbind(downhill[Math.Min(step++, downhill.Length - 1)], SnmpValue.Integer(1))],
        });
        var channel = new SnmpChannel(Target(), peer, Codec);
        var read = new List<SnmpVariableSample>();

        await Assert.ThrowsAsync<SnmpProtocolException>(async () =>
        {
            await foreach (SnmpVariableSample sample in channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))) read.Add(sample);
        });

        Assert.Single(read);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), read[0].Object.Oid);
    }

    /// <summary>The same, on the v1 path, where the step is a GETNEXT rather than a GETBULK.</summary>
    [Fact]
    public async Task A_v1_reply_with_no_variable_bindings_cuts_the_walk_short()
    {
        var peer = new Liar(_ => new Pdu { Type = PduType.Response, Varbinds = [] });
        var channel = new SnmpChannel(Target(SnmpVersion.V1), peer, Codec);

        await Assert.ThrowsAsync<SnmpProtocolException>(() => DrainAsync(channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))));
        Assert.Equal(1, peer.Exchanges);
    }

    /// <summary>
    /// <b>A v1 agent ends its walk by refusing.</b> RFC 1157 §4.1.3: a GETNEXT for which there is no
    /// lexicographic successor is answered <c>noSuchName(2)</c>. That is the normal, conformant end of every
    /// v1 walk, so it must terminate the enumeration rather than escape as an error.
    /// </summary>
    [Fact]
    public async Task A_v1_walk_ends_on_the_noSuchName_that_marks_the_end_of_the_mib()
    {
        Oid one = Oid.Parse("1.3.6.1.2.1.1.1.0");
        var peer = new Liar(request => request.Varbinds[0].Oid < one
            ? new Pdu { Type = PduType.Response, Varbinds = [new Varbind(one, SnmpValue.OctetString("a device"u8.ToArray()))] }
            : new Pdu { Type = PduType.Response, Status = SnmpErrorStatus.NoSuchName, ErrorIndex = 1, Varbinds = request.Varbinds });

        var channel = new SnmpChannel(Target(SnmpVersion.V1), peer, Codec);

        List<SnmpVariableSample> read = await DrainAsync(channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1"))));

        Assert.Single(read);
        Assert.Equal(one, read[0].Object.Oid);
    }

    /// <summary>A real error is still an error: a v1 agent's genErr must not be mistaken for the end.</summary>
    [Fact]
    public async Task A_v1_walk_still_raises_an_error_that_is_not_the_end_of_the_mib()
    {
        var peer = new Liar(request => new Pdu { Type = PduType.Response, Status = SnmpErrorStatus.GenErr, ErrorIndex = 1, Varbinds = request.Varbinds });
        var channel = new SnmpChannel(Target(SnmpVersion.V1), peer, Codec);

        await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await DrainAsync(channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))));
    }

    /// <summary>And a v2c agent's noSuchName is not an ending — v2c ends a walk with endOfMibView.</summary>
    [Fact]
    public async Task A_v2c_walk_does_not_treat_noSuchName_as_the_end()
    {
        var peer = new Liar(request => new Pdu { Type = PduType.Response, Status = SnmpErrorStatus.NoSuchName, ErrorIndex = 1, Varbinds = request.Varbinds });
        var channel = new SnmpChannel(Target(), peer, Codec);

        await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await DrainAsync(channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))));
    }

    // ── a read that answers a different question ───────────────────────────────────────────────────

    /// <summary>
    /// <b>A substituted binding is refused.</b> RFC 3416 §4.2.1: the response carries a binding for each
    /// binding of the request, in order. A peer that answers <c>sysName.0</c> when asked for
    /// <c>sysDescr.0</c> is not answering the question, and a caller reading positionally would report one
    /// object's value as another's — the failure that cannot be noticed downstream.
    /// </summary>
    [Fact]
    public async Task A_reply_naming_an_object_nobody_asked_for_is_refused()
    {
        Oid asked = Oid.Parse("1.3.6.1.2.1.1.1.0");      // sysDescr.0
        Oid substituted = Oid.Parse("1.3.6.1.2.1.1.5.0"); // sysName.0
        var peer = new Liar(_ => new Pdu { Type = PduType.Response, Varbinds = [new Varbind(substituted, SnmpValue.OctetString("not what you asked"u8.ToArray()))] });
        var channel = new SnmpChannel(Target(), peer, Codec);

        SnmpProtocolException refused = await Assert.ThrowsAsync<SnmpProtocolException>(
            async () => await DrainAsync(channel.GetAsync([new SnmpObjectReference("sysDescr.0", asked)])));

        Assert.Contains(substituted.ToString(), refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A short answer is refused too: two objects asked, one binding returned.</summary>
    [Fact]
    public async Task A_reply_with_fewer_bindings_than_the_request_is_refused()
    {
        Oid first = Oid.Parse("1.3.6.1.2.1.1.1.0");
        Oid second = Oid.Parse("1.3.6.1.2.1.1.5.0");
        var peer = new Liar(request => new Pdu { Type = PduType.Response, Varbinds = [request.Varbinds[0]] });
        var channel = new SnmpChannel(Target(), peer, Codec);

        await Assert.ThrowsAsync<SnmpProtocolException>(async () => await DrainAsync(
            channel.GetAsync([new SnmpObjectReference("sysDescr.0", first), new SnmpObjectReference("sysName.0", second)])));
    }

    /// <summary>A SET is checked the same way; the object written back must be the object written.</summary>
    [Fact]
    public async Task A_set_answered_for_a_different_object_is_refused()
    {
        Oid asked = Oid.Parse("1.3.6.1.2.1.1.5.0");
        var peer = new Liar(_ => new Pdu { Type = PduType.Response, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("elsewhere"u8.ToArray()))] });
        var channel = new SnmpChannel(Target(), peer, Codec);

        await Assert.ThrowsAsync<SnmpProtocolException>(async () => await DrainAsync(
            channel.SetAsync([new Varbind(asked, SnmpValue.OctetString("here"u8.ToArray()))])));
    }

    // ── a reply that is not one ───────────────────────────────────────────────────────────────────

    /// <summary>A peer that answers every request with the same bytes, whatever they are.</summary>
    private sealed class Saying(Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>> answer) : ISnmpExchange
    {
        public int Exchanges { get; private set; }

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            Exchanges++;
            return ValueTask.FromResult(answer(request));
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// <b>Bytes that are not SNMP are a failed exchange, in the family.</b> A device speaking something else on
    /// port 161, or a datagram mangled on the way, is a thing the peer or the network did, and the caller's one
    /// filter must hold it. The decoder's own exception was outside that filter: it ended a command with a
    /// stack trace and a read across many targets at the first of them to answer badly.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0x30, 0x03, 0x02, 0x01 })]                                  // a SEQUENCE that promises more than it holds
    [InlineData(new byte[] { 0x48, 0x54, 0x54, 0x50, 0x2F, 0x31, 0x2E, 0x31 })]          // "HTTP/1.1"
    [InlineData(new byte[] { })]
    public async Task A_reply_that_cannot_be_decoded_is_a_protocol_failure_naming_the_target(byte[] garbled)
    {
        var channel = new SnmpChannel(Target(), new Saying(_ => garbled), Codec);

        SnmpProtocolException refused = await Assert.ThrowsAsync<SnmpProtocolException>(
            async () => await DrainAsync(channel.GetAsync([new SnmpObjectReference("sysDescr.0", Oid.Parse("1.3.6.1.2.1.1.1.0"))])));

        Assert.IsType<Fathom.Asn.BerException>(refused.InnerException);
        Assert.Contains("127.0.0.1:161", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>A request reflected back is not an answer.</b> RFC 3416 §4.2.1: a GetRequest is answered with a
    /// Response-PDU. A request that comes back as it went — the same id, the same source, the same bindings —
    /// corresponds perfectly, carries no error, and its values are the NULLs the request put there; read as a
    /// reply, every object asked reads as NULL.
    /// </summary>
    [Fact]
    public async Task A_request_reflected_back_is_refused_rather_than_read_as_null_values()
    {
        var channel = new SnmpChannel(Target(), new Saying(request => request), Codec);

        SnmpProtocolException refused = await Assert.ThrowsAsync<SnmpProtocolException>(
            async () => await DrainAsync(channel.GetAsync([new SnmpObjectReference("sysDescr.0", Oid.Parse("1.3.6.1.2.1.1.1.0"))])));

        Assert.Contains(nameof(PduType.GetRequest), refused.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(PduType.Response), refused.Message, StringComparison.Ordinal);
    }

    // ── a question that cannot be asked ───────────────────────────────────────────────────────────

    /// <summary>
    /// <b>An OID of one arc names no object, and is refused before anything is sent.</b> X.690 §8.19.4 packs an
    /// OID's first two arcs into one octet, so one arc alone has no encoding. Left to the encoder, <c>walk 1</c>
    /// ended in its "OID requires at least two arcs", a BER error about a question the caller wrote.
    /// </summary>
    [Fact]
    public void An_oid_of_one_arc_is_refused_where_it_is_asked_and_nothing_is_sent()
    {
        var peer = new Saying(request => request);
        var channel = new SnmpChannel(Target(), peer, Codec);
        var iso = new SnmpObjectReference("1");

        SnmpUnknownObjectException walked = Assert.Throws<SnmpUnknownObjectException>(() => channel.WalkAsync(iso));
        Assert.Throws<SnmpUnknownObjectException>(() => channel.GetAsync([iso]));
        Assert.Throws<SnmpUnknownObjectException>(() => channel.GetNextAsync([iso]));
        Assert.Throws<SnmpUnknownObjectException>(() => channel.GetBulkAsync([iso], 0, 10));
        Assert.Throws<SnmpUnknownObjectException>(() => channel.SetAsync([new Varbind(Oid.Parse("1"), SnmpValue.Integer(1))]));

        Assert.Equal("1", walked.ObjectName);
        Assert.Contains("at least two arcs", walked.Message, StringComparison.Ordinal);
        Assert.Equal(0, peer.Exchanges);
    }

    /// <summary>A name no MIB resolved has no OID at all, and is refused the same way rather than encoded as nothing.</summary>
    [Fact]
    public void A_name_that_was_never_resolved_is_refused_where_it_is_asked()
    {
        var channel = new SnmpChannel(Target(), new Saying(request => request), Codec);

        SnmpUnknownObjectException unknown = Assert.Throws<SnmpUnknownObjectException>(() => channel.GetAsync([new SnmpObjectReference("sysNmae")]));

        Assert.Equal("sysNmae", unknown.ObjectName);
    }

    // ── an id somebody else drew ──────────────────────────────────────────────────────────────────

    /// <summary>An honest peer behind an exchange that already has the first id it is offered in flight.</summary>
    private sealed class Occupied : ISnmpExchange
    {
        private readonly Liar _peer = new(request => new Pdu { Type = PduType.Response, Varbinds = [.. request.Varbinds.Select(v => new Varbind(v.Oid, SnmpValue.Integer(7)))] });

        public List<int> Offered { get; } = [];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            Offered.Add(requestId);
            if (Offered.Count == 1) throw new SnmpRequestIdInUseException(requestId, target);
            Assert.Equal(requestId, Codec.Parse(request).Pdu.RequestId);        // the bytes carry the id they are sent under
            return _peer.ExchangeAsync(request, requestId, target, timeout, ct);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// <b>An id already in flight to the target is drawn again.</b> Ids are random, so two requests to one
    /// target drawing the same one is a coincidence that will happen; the caller of a read never sees it.
    /// </summary>
    [Fact]
    public async Task A_request_id_already_in_flight_to_the_target_is_drawn_again()
    {
        var exchange = new Occupied();
        var channel = new SnmpChannel(Target(), exchange, Codec);

        List<SnmpVariableSample> read = await DrainAsync(channel.GetAsync([new SnmpObjectReference("sysDescr.0", Oid.Parse("1.3.6.1.2.1.1.1.0"))]));

        Assert.Single(read);
        Assert.Equal(2, exchange.Offered.Count);
        Assert.NotEqual(exchange.Offered[0], exchange.Offered[1]);
    }

    /// <summary>
    /// And the honest peer still works. A check that refuses everything would pass every test above and be
    /// useless, so the correspondence rule is pinned from both sides.
    /// </summary>
    [Fact]
    public async Task A_reply_that_answers_the_question_is_accepted()
    {
        Oid asked = Oid.Parse("1.3.6.1.2.1.1.1.0");
        var peer = new Liar(request => new Pdu { Type = PduType.Response, Varbinds = [new Varbind(request.Varbinds[0].Oid, SnmpValue.OctetString("a device"u8.ToArray()))] });
        var channel = new SnmpChannel(Target(), peer, Codec);

        List<SnmpVariableSample> read = await DrainAsync(channel.GetAsync([new SnmpObjectReference("sysDescr.0", asked)]));

        Assert.Single(read);
        Assert.Equal(asked, read[0].Object.Oid);
    }
}
