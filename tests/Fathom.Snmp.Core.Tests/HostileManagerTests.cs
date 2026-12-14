// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The mirror of <see cref="HostilePeerTests"/>.</b> That fixture asked what the manager does with a
/// reply that is well-formed and wrong; nothing ever asked what the <i>agent</i> does with a request that is
/// well-formed and hostile. Every request here parses, every field is in range for its ASN.1 type, and every
/// one of them is a thing a real manager would never send.
/// <para>
/// These are the four verbs answered from the agent's own door — <see cref="ISnmpAgent.HandleAsync"/> — not
/// through <see cref="SnmpChannel"/>. A channel only ever sends numbers Fathom itself chose, so a test that
/// goes through one cannot state a bound the agent is supposed to enforce.
/// </para>
/// <para>
/// Tests here name a defect id from the September 2026 review. A red test in this file is a recorded
/// defect being true, not the suite being broken.
/// </para>
/// </summary>
public class HostileManagerTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    /// <summary>Four objects, so a walk runs off the end quickly and a cursor stall is visible.</summary>
    private static SnmpVariableSet System() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(2)),
    ], Mib);

    private static readonly SnmpRequestContext Anyone = new()
    {
        SecurityModel = 2,
        SecurityName = "public",
        PrincipalVetted = true,
    };

    private static SnmpMessage Ask(PduType type, SnmpVersion version, params string[] oids) => new()
    {
        Version = version,
        Community = "public",
        Pdu = new Pdu
        {
            Type = type,
            RequestId = 7,
            Varbinds = [.. oids.Select(o => new Varbind(Oid.Parse(o), SnmpValue.Null))],
        },
    };

    /// <summary>GETBULK carries its two counts in the error-status and error-index slots (RFC 3416 §4.2.3).</summary>
    private static SnmpMessage Bulk(SnmpVersion version, int nonRepeaters, int maxRepetitions, params string[] oids)
    {
        SnmpMessage ask = Ask(PduType.GetBulkRequest, version, oids);
        return ask with { Pdu = ask.Pdu with { ErrorStatus = nonRepeaters, ErrorIndex = maxRepetitions } };
    }

    private static async Task<Pdu> AnswerAsync(ISnmpAgent agent, SnmpMessage request, SnmpRequestContext? context = null)
    {
        SnmpMessage? reply = await agent.HandleAsync(request, context ?? Anyone);
        Assert.NotNull(reply);
        return reply!.Pdu;
    }

    /// <summary>
    /// The encoded size of a response, measured the way the wire measures it — so a budget assertion is
    /// about bytes on the wire and not about a binding count that happens to correlate.
    /// </summary>
    private static int EncodedSize(Pdu pdu) => pdu.Varbinds.Sum(v => v.EncodedLength);

    // ── A1: the asker does not choose how much memory the agent spends ─────────────────────────────

    /// <summary>
    /// <b>A1.</b> <c>max-repetitions</c> is the asker's wish, never the agent's bound. RFC 3416 §4.2.3 says
    /// the agent returns "a lesser number of variable bindings, possibly zero" when the response would not
    /// fit — so a repetition count far past what a datagram can hold must come back truncated, not honoured.
    /// <para>
    /// Ten thousand repetitions over four objects is forty thousand bindings if nothing bounds it. A 1472-byte
    /// budget holds on the order of forty. The assertion is deliberately loose: anything under a thousand
    /// means <i>something</i> bounds the answer, which is all this test claims.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_getbulk_is_bounded_by_the_agent_not_the_asker()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(SnmpVersion.V2c, nonRepeaters: 0, maxRepetitions: 10_000, "1.3"));

        Assert.True(
            reply.Varbinds.Count < 1_000,
            $"the agent answered {reply.Varbinds.Count} bindings to one datagram: max-repetitions is unclamped and nothing budgets the response");
    }

    /// <summary>
    /// <b>A1.</b> The same bound stated in the units that matter. A response is a datagram, and the budget
    /// the requester advertised is the one the RFC says to fit inside.
    /// </summary>
    [Fact]
    public async Task A_getbulk_answer_fits_the_requesters_budget()
    {
        var small = new SnmpRequestContext
        {
            SecurityModel = 2,
            SecurityName = "public",
            PrincipalVetted = true,
            MaxResponseSize = 484,      // RFC 3412 §6.2's floor: every implementation must handle at least this
        };

        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(SnmpVersion.V2c, 0, 10_000, "1.3"), small);

        Assert.True(
            EncodedSize(reply) <= 484,
            $"the varbinds alone encode to {EncodedSize(reply)} bytes against a stated budget of 484");
    }

    /// <summary>
    /// <b>A1.</b> A negative repetition count is a legal Int32 and an illegal request. It must not loop and
    /// must not throw out of the agent — a hostile datagram is answered or dropped, never propagated.
    /// </summary>
    [Fact]
    public async Task A_negative_max_repetitions_answers_without_looping()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(SnmpVersion.V2c, 0, int.MinValue, "1.3"));

        Assert.Empty(reply.Varbinds);
    }

    /// <summary>
    /// <b>A1.</b> Non-repeaters past the varbind count must clamp to the count, not index past it.
    /// </summary>
    [Fact]
    public async Task Non_repeaters_beyond_the_varbind_count_is_clamped()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(SnmpVersion.V2c, nonRepeaters: 99, maxRepetitions: 2, "1.3", "1.3.6.1.2.1.1.1.0"));

        Assert.Equal(2, reply.Varbinds.Count);      // both varbinds treated as non-repeaters, nothing repeated
    }

    // ── A2: the end of the MIB is an end, not a value to repeat ────────────────────────────────────

    /// <summary>
    /// <b>A2.</b> Once a repeater runs off the end of the MIB it has nothing left to say. A real agent
    /// truncates there; repeating <c>endOfMibView</c> for every remaining repetition is bindings that carry
    /// no information and a walk that cannot tell it has finished.
    /// </summary>
    [Fact]
    public async Task A_getbulk_stops_at_the_first_end_of_mib_view()
    {
        // The last object in the set, so the very first repetition is already past the end.
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(SnmpVersion.V2c, 0, 20, "1.3.6.1.2.1.2.1.0"));

        // Exactly one, not "at most one": a walk that ends with no endOfMibView at all cannot tell it has
        // finished, which is the same defect from the other side. `<= 1` passed at zero and said nothing.
        Varbind end = Assert.Single(reply.Varbinds, v => v.Value.Type == SmiType.EndOfMibView);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.1.0"), end.Oid);          // and it names where the walk ran out
    }

    // ── A3: the size budget the requester advertised ───────────────────────────────────────────────

    /// <summary>
    /// <b>A3.</b> RFC 3416 §4.2.1: when a GET response will not fit, the agent answers <c>tooBig</c> with
    /// error-index 0 and an <b>empty</b> varbind list. Twenty 200-byte strings cannot fit 484 bytes.
    /// </summary>
    [Fact]
    public async Task A_response_that_would_exceed_the_askers_budget_is_answered_tooBig()
    {
        Varbind[] wide = [.. Enumerable.Range(1, 20).Select(i =>
            new Varbind(Oid.Parse($"1.3.6.1.4.1.99.{i}.0"), SnmpValue.OctetString(new byte[200])))];

        var small = new SnmpRequestContext
        {
            SecurityModel = 2,
            SecurityName = "public",
            PrincipalVetted = true,
            MaxResponseSize = 484,
        };

        Pdu reply = await AnswerAsync(
            new SnmpAgent(SnmpVariableSet.From(wide, Mib)),
            Ask(PduType.GetRequest, SnmpVersion.V2c, [.. wide.Select(v => v.Oid.ToString())]),
            small);

        Assert.Equal(SnmpErrorStatus.TooBig, reply.Status);
        Assert.Equal(0, reply.ErrorIndex);
        Assert.Empty(reply.Varbinds);
    }

    // ── A4: a v1 peer is answered in the language RFC 1157 defines ─────────────────────────────────

    /// <summary>
    /// <b>A4.</b> <c>endOfMibView</c> is a context-specific tag SNMPv2 introduced. RFC 1157 has no such
    /// value, so a v1 manager cannot decode one — the v1 answer for "nothing after this" is the
    /// <c>noSuchName</c> error status, not a value.
    /// </summary>
    [Fact]
    public async Task A_v1_getnext_past_the_end_never_emits_a_v2_exception_value()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Ask(PduType.GetNextRequest, SnmpVersion.V1, "1.3.6.1.2.1.2.1.0"));

        Assert.DoesNotContain(reply.Varbinds, v =>
            v.Value.Type is SmiType.EndOfMibView or SmiType.NoSuchObject or SmiType.NoSuchInstance);
        Assert.Equal(SnmpErrorStatus.NoSuchName, reply.Status);
    }

    /// <summary>
    /// <b>A4.</b> RFC 3584 §4.2.2.1: Counter64 does not exist in SNMPv1. A v1 GET of one is
    /// <c>noSuchName</c> — the object is invisible at that version, not merely awkward to encode.
    /// </summary>
    [Fact]
    public async Task A_v1_get_of_a_counter64_is_noSuchName()
    {
        SnmpVariableSet served = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.6.1"), SnmpValue.Counter64(12345))], Mib);

        Pdu reply = await AnswerAsync(new SnmpAgent(served), Ask(PduType.GetRequest, SnmpVersion.V1, "1.3.6.1.2.1.31.1.1.1.6.1"));

        Assert.Equal(SnmpErrorStatus.NoSuchName, reply.Status);
        Assert.DoesNotContain(reply.Varbinds, v => v.Value.Type == SmiType.Counter64);
    }

    /// <summary>
    /// <b>A4.</b> The same rule on the traversal: a v1 walk steps over a Counter64 instance as if it were
    /// not there, rather than handing back a tag the asker cannot read.
    /// </summary>
    [Fact]
    public async Task A_v1_getnext_skips_a_counter64_instance()
    {
        SnmpVariableSet served = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.6.1"), SnmpValue.Counter64(12345)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.7.1"), SnmpValue.Counter32(9)),
        ], Mib);

        Pdu reply = await AnswerAsync(new SnmpAgent(served), Ask(PduType.GetNextRequest, SnmpVersion.V1, "1.3.6.1.2.1.31.1.1.1.5.1"));

        // SKIPPED, not merely absent: the property is that the walk steps OVER the Counter64 and answers the
        // next visible instance. `DoesNotContain` also passed for a walk that terminated, answered noSuchName
        // or returned nothing at all — three live defects the rule was meant to catch. Stated the way its A5
        // sibling states it: by naming the successor.
        Varbind answered = Assert.Single(reply.Varbinds);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.31.1.1.1.7.1"), answered.Oid);
        Assert.Equal(SmiType.Counter32, answered.Value.Type);
    }

    /// <summary>
    /// <b>A4.</b> GETBULK is a v2 PDU. RFC 3584 §4.1.1 has no translation for it at v1, so an agent that
    /// receives one at version 1 answers <c>genErr</c> rather than serving it.
    /// </summary>
    [Fact]
    public async Task A_v1_getbulk_is_refused()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Bulk(SnmpVersion.V1, 0, 3, "1.3"));

        Assert.Equal(SnmpErrorStatus.GenErr, reply.Status);
    }

    /// <summary>
    /// <b>A4.</b> Every error status a v1 response can carry is one RFC 1157 names — 0 through 5. The agent
    /// reaches for <c>notWritable(17)</c> and <c>wrongType(7)</c>, both of which RFC 3584 §4.3 translates on
    /// the way out; this states the rule at the agent's door so the translation is not the only thing
    /// standing between a v1 manager and a status it cannot name.
    /// </summary>
    /// <remarks>
    /// Every case here must <b>provoke an error</b>. A verb that succeeds answers 0, which is in range for
    /// any version and would let this test pass while saying nothing — the failure mode catalogued as H3 in
    /// the September 2026 review.
    /// </remarks>
    [Theory]
    // a read-only object written: notWritable(17) today
    [InlineData("1.3.6.1.2.1.1.1.0", SmiType.OctetString)]
    // a type the held value is not: wrongType(7) today
    [InlineData("1.3.6.1.2.1.2.1.0", SmiType.OctetString)]
    // an object the set does not hold: notWritable(17) today
    [InlineData("1.3.6.1.4.1.99.1.0", SmiType.Integer)]
    public async Task A_v1_set_answers_only_an_error_status_RFC_1157_names(string oid, SmiType write)
    {
        SnmpValue value = write == SmiType.OctetString ? SnmpValue.OctetString("x"u8.ToArray()) : SnmpValue.Integer(1);
        SnmpMessage ask = Ask(PduType.SetRequest, SnmpVersion.V1, oid);
        ask = ask with { Pdu = ask.Pdu with { Varbinds = [new Varbind(Oid.Parse(oid), value)] } };

        Pdu reply = await AnswerAsync(new SnmpAgent(System(), writeCommunity: "public"), ask);   // a writer, so the object rules are what refuse

        Assert.NotEqual(SnmpErrorStatus.NoError, reply.Status);    // the case must actually provoke one
        Assert.InRange(reply.Status, SnmpErrorStatus.NoError, SnmpErrorStatus.GenErr);
    }

    // ── A5: not-accessible means not readable, on every verb ───────────────────────────────────────

    /// <summary>
    /// <b>A5.</b> RFC 2578 §7.3: an object whose MAX-ACCESS is <c>not-accessible</c> is never retrievable,
    /// even when the served set holds a value at that position. <c>ipAddressAddr</c> is an index column of
    /// <c>ipAddressTable</c>, declared not-accessible by IP-MIB.
    /// </summary>
    [Fact]
    public async Task A_get_of_a_not_accessible_object_is_refused()
    {
        const string Hidden = "1.3.6.1.2.1.4.34.1.2.1.4.10.0.0.1";   // ipAddressAddr instance
        SnmpVariableSet served = SnmpVariableSet.From(
            [new Varbind(Oid.Parse(Hidden), SnmpValue.OctetString([10, 0, 0, 1]))], Mib);

        Pdu reply = await AnswerAsync(new SnmpAgent(served), Ask(PduType.GetRequest, SnmpVersion.V2c, Hidden));

        Assert.Equal(SmiType.NoSuchObject, Assert.Single(reply.Varbinds).Value.Type);
    }

    /// <summary>
    /// <b>A5.</b> And the traversal steps over it rather than ending there — the same rule the read view
    /// already applies to a VACM-denied subtree.
    /// </summary>
    [Fact]
    public async Task A_walk_steps_over_a_not_accessible_object()
    {
        const string Hidden = "1.3.6.1.2.1.4.34.1.2.1.4.10.0.0.1";   // ipAddressAddr: not-accessible
        const string Shown = "1.3.6.1.2.1.4.34.1.4.1.4.10.0.0.1";    // ipAddressIfIndex: read-create
        SnmpVariableSet served = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse(Hidden), SnmpValue.OctetString([10, 0, 0, 1])),
            new Varbind(Oid.Parse(Shown), SnmpValue.Integer(3)),
        ], Mib);

        Pdu reply = await AnswerAsync(new SnmpAgent(served), Ask(PduType.GetNextRequest, SnmpVersion.V2c, "1.3.6.1.2.1.4.34.1.1"));

        Assert.Equal(Oid.Parse(Shown), Assert.Single(reply.Varbinds).Oid);
    }

    // ── RFC 3416 §4.2.1: the two "not there" answers are different answers ─────────────────────────

    /// <summary>
    /// <b>A7.</b> §4.2.1 distinguishes them. (2) an OID under no object the MIB knows is
    /// <c>noSuchObject</c>; (3) <b>otherwise</b> — a known object with no instance — is
    /// <c>noSuchInstance</c>. A management station acts on the difference: the first says stop polling this
    /// column, the second says this row went away and the column is still good. Answering the first for both
    /// makes every vanished table row look like an unimplemented MIB.
    /// </summary>
    [Fact]
    public async Task A_known_object_with_no_instance_is_noSuchInstance()
    {
        // sysContact is in SnmpMib.Default; the served set holds no instance of it.
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Ask(PduType.GetRequest, SnmpVersion.V2c, "1.3.6.1.2.1.1.4.0"));

        Assert.Equal(SmiType.NoSuchInstance, Assert.Single(reply.Varbinds).Value.Type);
    }

    /// <summary>
    /// <b>A7, the control.</b> An OID under no object the MIB knows really is <c>noSuchObject</c>. Without
    /// this, a fix could answer <c>noSuchInstance</c> for everything and satisfy the test above.
    /// </summary>
    [Fact]
    public async Task An_oid_under_no_known_object_is_noSuchObject()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Ask(PduType.GetRequest, SnmpVersion.V2c, "1.3.6.1.4.1.99999.1.0"));

        Assert.Equal(SmiType.NoSuchObject, Assert.Single(reply.Varbinds).Value.Type);
    }

    // ── A12: a value the MIB forbids is refused, not stored ────────────────────────────────────────

    /// <summary>
    /// <b>A12.</b> RFC 3416 §4.2.5(6): a value that "could under no circumstances be assigned to the
    /// variable" is <c>wrongValue(10)</c>, refused in phase 1 — so nothing is written.
    /// <para>
    /// <c>ifAdminStatus</c> is <c>INTEGER { up(1), down(2), testing(3) }</c>. The agent compares only the SMI
    /// type, so 99 is the right type, passes validation, and is committed. The manager is told
    /// <c>noError</c>, and the agent then serves 99 back as the administrative status of the interface.
    /// </para>
    /// <para>
    /// This is the worst kind of protocol gap: not a misleading status code but wrong data accepted and kept.
    /// The MIB already carries the named numbers — <c>MibNode.Enumeration</c> — and the write path never
    /// looks at them.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_set_of_a_value_outside_the_objects_enumeration_is_refused_and_not_stored()
    {
        const string AdminStatus = "1.3.6.1.2.1.2.2.1.7.1";     // ifAdminStatus.1, read-write
        var agent = new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse(AdminStatus), SnmpValue.Integer(1))], Mib), writeCommunity: "public");

        SnmpMessage ask = Ask(PduType.SetRequest, SnmpVersion.V2c, AdminStatus);
        ask = ask with { Pdu = ask.Pdu with { Varbinds = [new Varbind(Oid.Parse(AdminStatus), SnmpValue.Integer(99))] } };
        Pdu wrote = await AnswerAsync(agent, ask);

        Assert.Equal(10, wrote.ErrorStatus);        // wrongValue, which SnmpErrorStatus does not name either
        Assert.Equal(1, wrote.ErrorIndex);

        Pdu read = await AnswerAsync(agent, Ask(PduType.GetRequest, SnmpVersion.V2c, AdminStatus));
        Assert.Equal(1L, read.Varbinds[0].Value.AsInt64());     // and the interface is still administratively up
    }

    /// <summary>
    /// <b>A12, the control.</b> A value the enumeration names is accepted and stored, so the fix rejects only
    /// what the MIB actually forbids.
    /// </summary>
    [Fact]
    public async Task A_set_of_a_value_the_enumeration_names_is_accepted()
    {
        const string AdminStatus = "1.3.6.1.2.1.2.2.1.7.1";
        var agent = new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse(AdminStatus), SnmpValue.Integer(1))], Mib), writeCommunity: "public");

        SnmpMessage ask = Ask(PduType.SetRequest, SnmpVersion.V2c, AdminStatus);
        ask = ask with { Pdu = ask.Pdu with { Varbinds = [new Varbind(Oid.Parse(AdminStatus), SnmpValue.Integer(2))] } };

        Assert.Equal(SnmpErrorStatus.NoError, (await AnswerAsync(agent, ask)).Status);
        Pdu read = await AnswerAsync(agent, Ask(PduType.GetRequest, SnmpVersion.V2c, AdminStatus));
        Assert.Equal(2L, read.Varbinds[0].Value.AsInt64());
    }

    // ── guards over rules that are correct and undefended ──────────────────────────────────────────

    /// <summary>
    /// RFC 3416 §4.2.4: a Response is generated <b>only</b> on receipt of a request. The agent drops a
    /// Response, Report or Trap, and its own comment says why — answering would make two agents pointed at
    /// each other into a packet loop. Nothing asserted it.
    /// </summary>
    [Theory]
    [InlineData(PduType.Response)]
    [InlineData(PduType.Report)]
    [InlineData(PduType.TrapV2)]
    public async Task A_pdu_that_is_not_a_request_is_dropped_rather_than_answered(PduType type)
    {
        Assert.Null(await new SnmpAgent(System()).HandleAsync(Ask(type, SnmpVersion.V2c, "1.3.6.1.2.1.1.5.0"), Anyone));
    }

    /// <summary>
    /// RFC 3416 §4.2.2(2): past the end, the binding's <b>name</b> is the name from the request. A manager
    /// advances its cursor from the returned OID, so the name matters as much as the value — and only the
    /// value was ever asserted.
    /// </summary>
    [Fact]
    public async Task A_getnext_past_the_end_names_the_oid_that_was_asked_for()
    {
        Pdu reply = await AnswerAsync(new SnmpAgent(System()), Ask(PduType.GetNextRequest, SnmpVersion.V2c, "1.3.6.1.2.1.99"));

        Varbind end = Assert.Single(reply.Varbinds);
        Assert.Equal(SmiType.EndOfMibView, end.Value.Type);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.99"), end.Oid);
    }

    /// <summary>
    /// RFC 3416 §4.2: "any field of a PDU which is not referenced by the relevant procedure is ignored" —
    /// the value carried in a retrieval binding among them. Some managers and proxies send one.
    /// </summary>
    [Theory]
    [InlineData(PduType.GetRequest)]
    [InlineData(PduType.GetNextRequest)]
    public async Task A_retrieval_whose_bindings_carry_values_answers_as_if_they_were_null(PduType type)
    {
        SnmpMessage ask = Ask(type, SnmpVersion.V2c, "1.3.6.1.2.1.1.1.0");
        ask = ask with
        {
            Pdu = ask.Pdu with { Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("ignore me"u8.ToArray()))] },
        };

        Pdu reply = await AnswerAsync(new SnmpAgent(System(), writeCommunity: "public"), ask);   // a writer, so the object rules are what refuse

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.NotEqual("ignore me", reply.Varbinds[0].Value.As<string>());
    }
}
