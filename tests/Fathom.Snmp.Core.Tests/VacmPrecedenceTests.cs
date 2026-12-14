// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Which rule wins is the whole of an access-control model.</b> RFC 3415 §5.2.1 resolves a view by the
/// longest matching subtree; what it leaves to the implementation is the tie — two rules over the *same*
/// subtree, one including and one excluding. Fathom resolves that to deny, and `Vacm.cs:100-103` says why in
/// three lines: otherwise <c>Include("x").Exclude("x")</c> and <c>Exclude("x").Include("x")</c> mean
/// different things, and one of the two orders quietly grants what the operator wrote to forbid.
/// <para>
/// Found by mutation: flipping that line from <c>included = false</c> to <c>included = true</c> — turning
/// deny-on-tie into grant-on-tie, which is a privilege escalation reachable from an ordinary configuration —
/// broke <b>no test in the suite</b>. The five existing VACM tests cover an in-view read, an out-of-view
/// read, a walk edge, an unmapped community and a denied write; none states a precedence rule at all.
/// </para>
/// <para>Defect id H12 (September 2026 review).</para>
/// </summary>
public class VacmPrecedenceTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;
    private const string System = "1.3.6.1.2.1.1";
    private const string SysDescr = "1.3.6.1.2.1.1.1.0";
    private const string IfInOctets = "1.3.6.1.2.1.2.2.1.10.1";

    private static SnmpVariableSet Everything() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse(SysDescr), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse(IfInOctets), SnmpValue.Counter32(500)),
    ], Mib);

    private static ISnmpAgent Confined(Action<VacmView> view) => new VacmAgent(
        new SnmpAgent(Everything()),
        new Vacm().AddCommunity("public", "readers").AddView("v", view).Grant("readers", readView: "v"));

    private static async Task<bool> ReadableAsync(ISnmpAgent agent, string oid)
    {
        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 7, Varbinds = [new Varbind(Oid.Parse(oid), SnmpValue.Null)] },
            },
            new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" });

        // A refusal of the whole request (a principal with no read view at all) carries the request's bindings
        // back with an error-status, and is no more a read than an exception value is.
        return reply is { Pdu.Status: SnmpErrorStatus.NoError }
            && reply.Pdu.Varbinds.Count > 0
            && !reply.Pdu.Varbinds[0].Value.IsException;
    }

    /// <summary>
    /// <b>H12.</b> An include and an exclude over the same subtree is a contradiction, and an access-control
    /// contradiction resolves to deny.
    /// </summary>
    [Fact]
    public async Task An_exclusion_beats_an_inclusion_over_the_same_subtree()
    {
        Assert.False(await ReadableAsync(Confined(v => v.Include(System).Exclude(System)), SysDescr));
    }

    /// <summary>
    /// <b>H12.</b> And the other order means the same thing. This is the assertion the rule exists for: if
    /// the two orders differ, an operator who wrote the exclusion second is protected and one who wrote it
    /// first is not, which is a configuration that reads as safe and is not.
    /// </summary>
    [Fact]
    public async Task The_order_the_operator_wrote_the_rules_in_does_not_change_who_can_read()
    {
        bool includeFirst = await ReadableAsync(Confined(v => v.Include(System).Exclude(System)), SysDescr);
        bool excludeFirst = await ReadableAsync(Confined(v => v.Exclude(System).Include(System)), SysDescr);

        Assert.Equal(includeFirst, excludeFirst);
        Assert.False(includeFirst);
    }

    /// <summary>
    /// <b>H12.</b> The tie rule must not swallow the longest-prefix rule it sits inside. A narrower exclusion
    /// under a broader inclusion still denies only the narrower part — otherwise "everything except this one
    /// table" becomes unwritable.
    /// </summary>
    [Fact]
    public async Task A_narrower_exclusion_denies_only_what_it_names()
    {
        ISnmpAgent agent = Confined(v => v.Include("1.3.6.1.2.1").Exclude("1.3.6.1.2.1.2"));

        Assert.True(await ReadableAsync(agent, SysDescr));       // outside the exclusion, inside the inclusion
        Assert.False(await ReadableAsync(agent, IfInOctets));    // inside the narrower exclusion
    }

    /// <summary>
    /// <b>H12.</b> And the mirror: a narrower inclusion inside a broader exclusion is granted, because the
    /// longest match wins whenever there is one. Without this the tie rule could be "deny always", which
    /// would pass the three tests above and be wrong.
    /// </summary>
    [Fact]
    public async Task A_narrower_inclusion_is_granted_inside_a_broader_exclusion()
    {
        ISnmpAgent agent = Confined(v => v.Exclude("1.3.6.1.2.1").Include(System));

        Assert.True(await ReadableAsync(agent, SysDescr));
        Assert.False(await ReadableAsync(agent, IfInOctets));
    }

    // ── a denial narrows a walk, it does not end one ───────────────────────────────────────────────

    /// <summary>The OIDs a GETNEXT walk visits, starting just below <paramref name="from"/>.</summary>
    private static async Task<List<Oid>> WalkAsync(ISnmpAgent agent, string from)
    {
        var seen = new List<Oid>();
        Oid cursor = Oid.Parse(from);
        for (int step = 0; step < 16; step++)
        {
            SnmpMessage? reply = await agent.HandleAsync(
                new SnmpMessage
                {
                    Version = SnmpVersion.V2c,
                    Community = "public",
                    Pdu = new Pdu { Type = PduType.GetNextRequest, RequestId = 9, Varbinds = [new Varbind(cursor, SnmpValue.Null)] },
                },
                new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" });

            if (reply?.Pdu.Varbinds is not [{ } binding] || binding.Value.IsException) break;
            seen.Add(binding.Oid);
            cursor = binding.Oid;
        }

        return seen;
    }

    /// <summary>
    /// <b>H20.</b> RFC 3415 §3.2: an object outside the read view is invisible, not terminal. A walk steps
    /// over it and carries on, because the alternative — ending there — makes an exclusion in the middle of
    /// a subtree look to the operator like a device with no further data.
    /// <para>
    /// The existing VACM tests cover a walk that reaches the <i>edge</i> of its view, which is the case where
    /// stepping over and stopping are indistinguishable. This one denies an object with more beyond it.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_walk_steps_over_a_denied_object_and_keeps_going()
    {
        ISnmpAgent agent = Confined(v => v.Include("1.3.6.1.2.1").Exclude("1.3.6.1.2.1.1.1"));

        List<Oid> seen = await WalkAsync(agent, "1.3.6.1.2.1");

        Assert.DoesNotContain(Oid.Parse(SysDescr), seen);        // denied
        Assert.Contains(Oid.Parse(IfInOctets), seen);            // and the walk reached what lies beyond it
    }

    /// <summary>
    /// <b>H20.</b> The same with the denial in the middle of three, so the walk has to resume rather than
    /// merely start late.
    /// </summary>
    [Fact]
    public async Task A_denial_in_the_middle_of_a_walk_does_not_truncate_it()
    {
        SnmpVariableSet three = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse(SysDescr), SnmpValue.OctetString("a switch"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse(IfInOctets), SnmpValue.Counter32(500)),
        ], Mib);

        ISnmpAgent agent = new VacmAgent(
            new SnmpAgent(three),
            new Vacm().AddCommunity("public", "readers")
                      .AddView("v", v => v.Include("1.3.6.1.2.1").Exclude("1.3.6.1.2.1.1.5"))
                      .Grant("readers", readView: "v"));

        List<Oid> seen = await WalkAsync(agent, "1.3.6.1.2.1");

        Assert.Equal([Oid.Parse(SysDescr), Oid.Parse(IfInOctets)], seen);
    }

    // ── the view tree family algorithm, RFC 3415 §2.4.2 and §4 ─────────────────────────────────────

    private static SnmpVariableSet Estate() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.10.1.0"), SnmpValue.Counter32(1)),   // transmission
        new Varbind(Oid.Parse("1.3.6.1.2.1.11.1.0"), SnmpValue.Counter32(2)),   // snmp group
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
    ], Mib);

    private static ISnmpAgent Over(SnmpVariableSet served, Action<VacmView> view) => new VacmAgent(
        new SnmpAgent(served),
        new Vacm().AddCommunity("public", "readers").AddView("v", view).Grant("readers", readView: "v"));

    /// <summary>
    /// <b>A view subtree matches per sub-identifier, never per character.</b> RFC 3415 §2.4.2: X is in the
    /// family when X has at least as many sub-identifiers as the subtree and <i>each sub-identifier</i>
    /// matches its counterpart. The distinction is invisible until the tree has a two-digit arc.
    /// <para>
    /// A view of <c>1.3.6.1.2.1.1</c> (the system group) must not admit <c>1.3.6.1.2.1.10</c> or
    /// <c>1.3.6.1.2.1.11</c>. Comparing the dotted text instead would admit both, and with them most of
    /// mib-2 — a silent disclosure with no error and no log. <c>Oid.StartsWith</c> compares arcs and is
    /// correct; nothing in the suite held it there.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_sibling_subtree_whose_digits_merely_start_the_same_is_not_in_view()
    {
        ISnmpAgent agent = Over(Estate(), v => v.Include("1.3.6.1.2.1.1"));

        Assert.True(await ReadableAsync(agent, "1.3.6.1.2.1.1.5.0"));     // the system group itself
        Assert.False(await ReadableAsync(agent, "1.3.6.1.2.1.10.1.0"));   // transmission: "1.3.6.1.2.1.1" is not a prefix
        Assert.False(await ReadableAsync(agent, "1.3.6.1.2.1.11.1.0"));   // snmp group: likewise
    }

    /// <summary>
    /// <b>An object whose OID is exactly the subtree is inside it.</b> RFC 3415 §2.4.2's first condition is
    /// "at least as many" sub-identifiers, so equality qualifies. The boundary either side of a prefix test
    /// is where an off-by-one lives.
    /// </summary>
    [Fact]
    public async Task An_object_whose_oid_is_exactly_the_subtree_is_in_view()
    {
        ISnmpAgent agent = Over(Estate(), v => v.Include("1.3.6.1.2.1.1.5.0"));

        Assert.True(await ReadableAsync(agent, "1.3.6.1.2.1.1.5.0"));     // exactly the subtree
        Assert.False(await ReadableAsync(agent, "1.3.6.1.2.1.1.1.0"));    // a sibling under a shorter prefix
    }

    /// <summary>
    /// <b>Longest match wins through three levels, in either declaration order.</b> The existing pair covers
    /// two. An implementation that collapsed to "any matching exclusion denies" — a tempting simplification —
    /// passes at two levels and fails here, because the innermost rule is an inclusion.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_longest_matching_subtree_decides_through_three_levels(bool reversed)
    {
        void Nested(VacmView v)
        {
            if (reversed)
            {
                v.Include("1.3.6.1.2.1.1.5").Exclude("1.3.6.1.2.1.1").Include("1.3.6.1.2.1");
            }
            else
            {
                v.Include("1.3.6.1.2.1").Exclude("1.3.6.1.2.1.1").Include("1.3.6.1.2.1.1.5");
            }
        }

        ISnmpAgent agent = Over(Estate(), Nested);

        Assert.True(await ReadableAsync(agent, "1.3.6.1.2.1.1.5.0"));       // 8 arcs: innermost inclusion
        Assert.False(await ReadableAsync(agent, "1.3.6.1.2.1.1.1.0"));      // 7 arcs: the exclusion
        Assert.True(await ReadableAsync(agent, "1.3.6.1.2.1.2.2.1.10.1"));  // 6 arcs: outermost inclusion
    }

    /// <summary>
    /// <b>A grant naming a view that was never declared grants nothing.</b> RFC 3415 §4,
    /// <c>vacmAccessReadViewName</c>: "if there is no active MIB view having this value … then no access is
    /// granted." A transposed character in a view name is an ordinary operational mistake, and it must fail
    /// closed rather than open.
    /// </summary>
    [Fact]
    public async Task A_grant_naming_a_view_that_was_never_declared_grants_nothing()
    {
        ISnmpAgent agent = new VacmAgent(
            new SnmpAgent(Estate()),
            new Vacm().AddCommunity("public", "readers")
                      .AddView("systemOnly", v => v.Include("1.3.6.1.2.1.1"))
                      .Grant("readers", readView: "sytemOnly"));   // transposed

        Assert.False(await ReadableAsync(agent, "1.3.6.1.2.1.1.5.0"));
    }

    /// <summary>
    /// <b>A view with no rules is the empty set of subtrees.</b> RFC 3415 §4: "If no conceptual rows exist in
    /// this table for a given MIB view, that view may be thought of as consisting of the empty set of view
    /// subtrees" — which, with §3.2's default deny, admits nothing.
    /// </summary>
    [Fact]
    public async Task A_view_with_no_rules_admits_nothing()
    {
        ISnmpAgent agent = Over(Estate(), _ => { });

        Assert.False(await ReadableAsync(agent, "1.3.6.1.2.1.1.5.0"));
        Assert.False(await ReadableAsync(agent, "1.3.6.1.2.1.2.2.1.10.1"));
    }

    // ── the legs of VacmAgent nothing drives ───────────────────────────────────────────────────────

    /// <summary>
    /// <b>The v3 leg.</b> <c>Vacm.AddUser</c> maps a USM user name at security model 3, and it has no call
    /// site in the whole test suite — the securityModel-3 branch of the decorator is never entered. This
    /// drives it directly, no socket needed.
    /// </summary>
    [Fact]
    public async Task A_v3_user_reaches_only_the_view_its_group_was_granted()
    {
        ISnmpAgent agent = new VacmAgent(
            new SnmpAgent(Estate()),
            new Vacm().AddUser("ops", "readers")
                      .AddView("v", v => v.Include("1.3.6.1.2.1.1"))
                      .Grant("readers", readView: "v"));

        async Task<SnmpMessage?> AskAsync(string oid, string user) => await agent.HandleAsync(
            new SnmpMessage
            {
                Version = SnmpVersion.V3,
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 3, Varbinds = [new Varbind(Oid.Parse(oid), SnmpValue.Null)] },
            },
            new SnmpRequestContext { SecurityModel = 3, SecurityName = user, SecurityLevel = SnmpSecurityLevel.AuthPriv, PrincipalVetted = true });

        SnmpMessage? inside = await AskAsync("1.3.6.1.2.1.1.5.0", "ops");
        Assert.NotNull(inside);
        Assert.False(inside!.Pdu.Varbinds[0].Value.IsException);

        SnmpMessage? outside = await AskAsync("1.3.6.1.2.1.2.2.1.10.1", "ops");
        Assert.NotNull(outside);
        Assert.True(outside!.Pdu.Varbinds[0].Value.IsException);

        Assert.Null(await AskAsync("1.3.6.1.2.1.1.5.0", "mallory"));    // no group at model 3
    }

    /// <summary>
    /// <b>The GETBULK leg.</b> The decorator returns a bulk response unmasked, trusting the traversal to have
    /// confined it. That trust is tested for GETNEXT and not for GETBULK — which is the verb that would leak
    /// many objects in one datagram rather than one.
    /// </summary>
    [Fact]
    public async Task A_bulk_walk_steps_over_denied_objects_within_one_response()
    {
        ISnmpAgent agent = Over(Estate(), v => v.Include("1.3.6.1.2.1").Exclude("1.3.6.1.2.1.1.5"));

        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu
                {
                    Type = PduType.GetBulkRequest,
                    RequestId = 4,
                    ErrorStatus = 0,    // non-repeaters
                    ErrorIndex = 6,     // max-repetitions
                    Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1"), SnmpValue.Null)],
                },
            },
            new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" });

        Assert.NotNull(reply);
        List<Oid> seen = [.. reply!.Pdu.Varbinds.Where(v => !v.Value.IsException).Select(v => v.Oid)];
        Assert.DoesNotContain(Oid.Parse("1.3.6.1.2.1.1.5.0"), seen);
        Assert.Contains(Oid.Parse("1.3.6.1.2.1.1.1.0"), seen);
        Assert.Contains(Oid.Parse("1.3.6.1.2.1.10.1.0"), seen);
    }

    /// <summary>
    /// <b>The v1 leg.</b> The decorator has a dedicated, comment-heavy branch for version 1, because
    /// <c>noSuchObject</c> is a v2 exception value a v1 manager cannot decode — a denial must be an
    /// error-status instead. Deleting that whole branch leaves the suite green.
    /// </summary>
    [Fact]
    public async Task A_denied_v1_get_answers_an_error_status_rather_than_an_exception_value()
    {
        ISnmpAgent agent = Over(Estate(), v => v.Include("1.3.6.1.2.1.1"));

        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage
            {
                Version = SnmpVersion.V1,
                Community = "public",
                Pdu = new Pdu
                {
                    Type = PduType.GetRequest,
                    RequestId = 5,
                    Varbinds =
                    [
                        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null),     // in view
                        new Varbind(Oid.Parse("1.3.6.1.2.1.10.1.0"), SnmpValue.Null),    // out of view
                    ],
                },
            },
            new SnmpRequestContext { SecurityModel = 1, SecurityName = "public" });

        Assert.NotNull(reply);
        Assert.DoesNotContain(reply!.Pdu.Varbinds, v =>
            v.Value.Type is SmiType.NoSuchObject or SmiType.NoSuchInstance or SmiType.EndOfMibView);
        Assert.NotEqual(SnmpErrorStatus.NoError, reply.Pdu.Status);
        Assert.Equal(2, reply.Pdu.ErrorIndex);      // the offending binding, 1-based
    }

    // ── A11: two different denials must not look alike ─────────────────────────────────────────────

    /// <summary>
    /// <b>A11.</b> RFC 3415 §3.2(4): a view that is the empty view — a zero-length view name, which is what
    /// "no write view was granted" means — returns <c>noSuchView</c>. RFC 3413 §3.2(5) then fixes what goes
    /// on the wire for that: the PDU is rebuilt with error-status <b>authorizationError(16)</b> and
    /// <b>error-index 0</b>.
    /// <para>
    /// Fathom answers <c>noAccess(6)</c> with the binding's index instead, which RFC 3416 §4.2.5.1 reserves
    /// for a binding that is outside a view that <i>exists</i>. The two are different facts: "you have no
    /// write rights here" against "you may write, but not that object". A manager cannot tell them apart, so
    /// an operator who forgot to grant a write view debugs the wrong problem.
    /// </para>
    /// <para>
    /// The comment at <c>Vacm.cs:405</c> states the rule correctly and the code never applies it, and
    /// <c>SnmpErrorStatus</c> does not define <c>AuthorizationError</c> at all — the model has no way to say
    /// the thing, which is why the literal appears here.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_group_with_no_write_view_is_refused_with_authorizationError_and_index_zero()
    {
        ISnmpAgent agent = new VacmAgent(
            new SnmpAgent(Estate()),
            new Vacm().AddCommunity("public", "readers")
                      .AddView("v", v => v.Include("1.3.6.1.2.1.1"))
                      .Grant("readers", readView: "v"));      // no write view at all

        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu
                {
                    Type = PduType.SetRequest,
                    RequestId = 6,
                    Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("x"u8.ToArray()))],
                },
            },
            new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" });

        Assert.NotNull(reply);
        Assert.Equal(16, reply!.Pdu.ErrorStatus);       // authorizationError, which SnmpErrorStatus cannot name
        Assert.Equal(0, reply.Pdu.ErrorIndex);
    }

    /// <summary>
    /// <b>A11, the other half.</b> A write to an object outside a write view that <i>was</i> granted really
    /// is <c>noAccess(6)</c> with the binding's index (RFC 3416 §4.2.5.1). Stating both is the point: the fix
    /// must separate the two denials, not relabel one of them.
    /// </summary>
    [Fact]
    public async Task A_write_outside_a_granted_write_view_is_noAccess_with_the_binding_index()
    {
        ISnmpAgent agent = new VacmAgent(
            new SnmpAgent(Estate()),
            new Vacm().AddCommunity("public", "readers")
                      .AddView("v", v => v.Include("1.3.6.1.2.1.1"))
                      .Grant("readers", readView: "v", writeView: "v"));

        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu
                {
                    Type = PduType.SetRequest,
                    RequestId = 7,
                    Varbinds =
                    [
                        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("ok"u8.ToArray())),    // inside
                        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(1)),                // outside
                    ],
                },
            },
            new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" });

        Assert.NotNull(reply);
        Assert.Equal(SnmpErrorStatus.NoAccess, reply!.Pdu.Status);
        Assert.Equal(2, reply.Pdu.ErrorIndex);
    }
}
