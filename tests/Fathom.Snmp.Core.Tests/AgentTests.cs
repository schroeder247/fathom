// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Serving is reading, backwards.</b> An agent answers the same four verbs a channel asks, over a
/// variable set — so a device captured with <c>GetAsync</c> can be served straight back, which is what
/// makes simulation and proxying possible without a second model of anything.
/// </summary>
public class AgentTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    private static SnmpVariableSet System() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(2)),
    ], Mib);

    private static SnmpMessage Request(PduType type, params string[] oids) => new()
    {
        Version = SnmpVersion.V2c,
        Community = "public",
        Pdu = new Pdu
        {
            Type = type,
            RequestId = 42,
            Varbinds = [.. oids.Select(o => new Varbind(Oid.Parse(o), SnmpValue.Null))],
        },
    };

    private static readonly SnmpRequestContext Anyone = new()
    {
        SecurityModel = 2,
        SecurityName = "public",
        PrincipalVetted = true,
    };

    private static async Task<Pdu> AskAsync(ISnmpAgent agent, SnmpMessage request, SnmpRequestContext? context = null)
    {
        SnmpMessage? reply = await agent.HandleAsync(request, context ?? Anyone);
        Assert.NotNull(reply);
        return reply!.Pdu;
    }

    // ── the four verbs ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_get_answers_what_it_holds()
    {
        Pdu reply = await AskAsync(new SnmpAgent(System()), Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0"));

        Assert.Equal(PduType.Response, reply.Type);
        Assert.Equal(42, reply.RequestId);
        Assert.Equal(0, reply.ErrorStatus);
        Assert.Equal("core-1", Assert.Single(reply.Varbinds).Value.As<string>());
    }

    /// <summary>
    /// RFC 3416 §4.2.1: v2c reports a missing object per varbind, not as a request-wide error. A v1 agent
    /// has no such value and must fail the whole request instead — the dialect difference is the agent's to
    /// know, not the caller's.
    /// </summary>
    [Fact]
    public async Task A_missing_object_is_noSuchObject_at_v2c_and_noSuchName_at_v1()
    {
        var agent = new SnmpAgent(System());

        Pdu v2c = await AskAsync(agent, Request(PduType.GetRequest, "1.3.6.1.2.1.1.9.0"));
        Assert.Equal(0, v2c.ErrorStatus);
        Assert.Equal(SmiType.NoSuchObject, Assert.Single(v2c.Varbinds).Value.Type);

        Pdu v1 = await AskAsync(agent, Request(PduType.GetRequest, "1.3.6.1.2.1.1.9.0") with { Version = SnmpVersion.V1 });
        Assert.Equal(2, v1.ErrorStatus);                    // noSuchName
        Assert.Equal(1, v1.ErrorIndex);
    }

    /// <summary>GETNEXT is the successor in OID order, which is what makes a walk terminate.</summary>
    [Fact]
    public async Task A_getnext_returns_the_successor()
    {
        var agent = new SnmpAgent(System());

        Pdu reply = await AskAsync(agent, Request(PduType.GetNextRequest, "1.3.6.1.2.1.1.1.0"));

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.3.0"), Assert.Single(reply.Varbinds).Oid);
    }

    [Fact]
    public async Task A_getnext_past_the_end_is_endOfMibView()
    {
        Pdu reply = await AskAsync(new SnmpAgent(System()), Request(PduType.GetNextRequest, "1.3.6.1.2.1.99"));

        Assert.Equal(SmiType.EndOfMibView, Assert.Single(reply.Varbinds).Value.Type);
    }

    /// <summary>A walk from the root reaches everything, in order, and then stops.</summary>
    [Fact]
    public async Task A_walk_of_the_whole_set_terminates()
    {
        var agent = new SnmpAgent(System());
        var seen = new List<Oid>();
        Oid cursor = Oid.Parse("1.3");

        for (int i = 0; i < 20; i++)
        {
            Varbind next = Assert.Single((await AskAsync(agent, Request(PduType.GetNextRequest, cursor.ToString()))).Varbinds);
            if (next.Value.IsException) break;

            seen.Add(next.Oid);
            cursor = next.Oid;
        }

        Assert.Equal(4, seen.Count);
        Assert.Equal([.. seen.Order()], seen);              // and in OID order
    }

    /// <summary>GETBULK's non-repeaters get one successor each; the rest repeat (RFC 3416 §4.2.3).</summary>
    [Fact]
    public async Task A_getbulk_repeats_the_repeaters()
    {
        SnmpMessage bulk = Request(PduType.GetNextRequest, "1.3.6.1.2.1.1.1.0", "1.3");
        bulk = bulk with
        {
            Pdu = bulk.Pdu with { Type = PduType.GetBulkRequest, ErrorStatus = 1, ErrorIndex = 3 },
        };

        Pdu reply = await AskAsync(new SnmpAgent(System()), bulk);

        // one for the non-repeater, then three repetitions of the repeater
        Assert.Equal(4, reply.Varbinds.Count);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.3.0"), reply.Varbinds[0].Oid);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.1.0"), reply.Varbinds[1].Oid);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.3.0"), reply.Varbinds[2].Oid);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), reply.Varbinds[3].Oid);
    }

    // ── writing ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_set_changes_what_the_agent_then_serves()
    {
        var agent = new SnmpAgent(System(), writeCommunity: "public");

        SnmpMessage write = Request(PduType.SetRequest, "1.3.6.1.2.1.1.5.0");
        write = write with
        {
            Pdu = write.Pdu with
            {
                Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("renamed"u8.ToArray()))],
            },
        };

        Assert.Equal(0, (await AskAsync(agent, write)).ErrorStatus);

        Pdu read = await AskAsync(agent, Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0"));
        Assert.Equal("renamed", Assert.Single(read.Varbinds).Value.As<string>());
    }

    /// <summary>Writing an object the agent does not hold is refused, not silently created.</summary>
    [Fact]
    public async Task A_set_of_an_unknown_object_is_refused()
    {
        SnmpMessage write = Request(PduType.SetRequest, "1.3.6.1.2.1.1.9.0");
        write = write with
        {
            Pdu = write.Pdu with
            {
                Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.9.0"), SnmpValue.Integer(1))],
            },
        };

        Pdu reply = await AskAsync(new SnmpAgent(System(), writeCommunity: "public"), write);

        Assert.Equal(17, reply.ErrorStatus);                // notWritable
        Assert.Equal(1, reply.ErrorIndex);
    }

    /// <summary>The MIB says sysDescr is read-only, and the agent holds it: notWritable, and nothing changes.</summary>
    [Fact]
    public async Task A_set_of_a_read_only_object_is_refused_as_notWritable()
    {
        var agent = new SnmpAgent(System(), writeCommunity: "public");
        SnmpMessage write = Request(PduType.SetRequest, "1.3.6.1.2.1.1.1.0");
        write = write with { Pdu = write.Pdu with { Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("hacked"u8.ToArray()))] } };

        Pdu reply = await AskAsync(agent, write);

        Assert.Equal(17, reply.ErrorStatus);                // notWritable
        Assert.Equal(1, reply.ErrorIndex);
        Assert.Equal("a switch", agent.Values.Get<string>("sysDescr.0"));
    }

    /// <summary>sysName is a DisplayString; an INTEGER written to it is wrongType (RFC 3416 §4.2.5).</summary>
    [Fact]
    public async Task A_set_of_the_wrong_type_is_refused_as_wrongType()
    {
        var agent = new SnmpAgent(System(), writeCommunity: "public");
        SnmpMessage write = Request(PduType.SetRequest, "1.3.6.1.2.1.1.5.0");
        write = write with { Pdu = write.Pdu with { Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Integer(7))] } };

        Pdu reply = await AskAsync(agent, write);

        Assert.Equal(7, reply.ErrorStatus);                 // wrongType
        Assert.Equal(1, reply.ErrorIndex);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>A SET is judged whole: one bad varbind refuses the PDU and the good one beside it is not applied.</summary>
    [Fact]
    public async Task A_set_is_all_or_nothing()
    {
        var agent = new SnmpAgent(System(), writeCommunity: "public");
        SnmpMessage write = Request(PduType.SetRequest, "1.3.6.1.2.1.1.5.0", "1.3.6.1.2.1.1.1.0");
        write = write with
        {
            Pdu = write.Pdu with
            {
                Varbinds =
                [
                    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("renamed"u8.ToArray())),   // fine on its own
                    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("hacked"u8.ToArray())),    // read-only
                ],
            },
        };

        Pdu reply = await AskAsync(agent, write);

        Assert.Equal(17, reply.ErrorStatus);
        Assert.Equal(2, reply.ErrorIndex);                  // the second varbind is the one that could not be written
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));                     // and the first was not
    }

    // ── who is asking ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A bad community gets no answer at all, which is what a real agent does: replying would confirm the
    /// port is an agent and turn a guess into a probe.
    /// </summary>
    [Fact]
    public async Task A_wrong_community_is_answered_with_silence()
    {
        var agent = new SnmpAgent(System(), community: "s3cret");

        SnmpMessage? reply = await agent.HandleAsync(
            Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0"),
            new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" });

        Assert.Null(reply);
    }

    [Fact]
    public async Task The_right_community_is_answered()
    {
        var agent = new SnmpAgent(System(), community: "s3cret");

        SnmpMessage? reply = await agent.HandleAsync(
            Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0"),
            new SnmpRequestContext { SecurityModel = 2, SecurityName = "s3cret" });

        Assert.NotNull(reply);
    }

    // ── who may write ──────────────────────────────────────────────────────────────────────────────

    private static SnmpMessage Rename(string community, SnmpVersion version = SnmpVersion.V2c)
    {
        SnmpMessage write = Request(PduType.SetRequest, "1.3.6.1.2.1.1.5.0") with { Community = community, Version = version };
        return write with
        {
            Pdu = write.Pdu with { Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("renamed"u8.ToArray()))] },
        };
    }

    private static SnmpRequestContext Community(string community, int model = 2) => new() { SecurityModel = model, SecurityName = community };

    /// <summary>
    /// <b>H1.</b> A community given for reading does not grant SET. The agent was served with
    /// <c>community: "public"</c>, so <c>snmpset -c public</c> rewrote whatever it liked. With no write view at
    /// all the refusal is configuration-level: RFC 3415 §3.2's <c>noSuchView</c>, which RFC 3413 §3.2(5) answers
    /// as <c>authorizationError(16)</c>, index 0 — the same answer <see cref="VacmAgent"/> gives a group with no
    /// write view.
    /// </summary>
    [Fact]
    public async Task A_read_community_cannot_write()
    {
        var agent = new SnmpAgent(System(), community: "public");

        SnmpMessage? reply = await agent.HandleAsync(Rename("public"), Community("public"));

        Assert.NotNull(reply);
        Assert.Equal(SnmpErrorStatus.AuthorizationError, reply!.Pdu.Status);
        Assert.Equal(0, reply.Pdu.ErrorIndex);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>
    /// <b>H1, at v1.</b> RFC 1157 has no <c>authorizationError</c>; RFC 3584 §4.4 folds it into
    /// <c>noSuchName(2)</c>, and RFC 1157 §4.1.5 names the binding that could not be set, so the index is the
    /// first one rather than the v2 "no binding at fault" 0.
    /// </summary>
    [Fact]
    public async Task A_v1_read_community_write_is_refused_as_noSuchName_naming_the_binding()
    {
        var agent = new SnmpAgent(System(), community: "public");

        SnmpMessage? reply = await agent.HandleAsync(Rename("public", SnmpVersion.V1), Community("public", model: 1));

        Assert.NotNull(reply);
        Assert.Equal(SnmpErrorStatus.NoSuchName, reply!.Pdu.Status);
        Assert.Equal(1, reply.Pdu.ErrorIndex);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>
    /// An agent that answers anyone (<c>community: null</c>) still lets no one write unless it was told who
    /// may: "answer anyone" is a statement about reading, and a simulator that wants writes says so.
    /// </summary>
    [Fact]
    public async Task An_agent_that_answers_anyone_lets_no_one_write_by_default()
    {
        var agent = new SnmpAgent(System());

        SnmpMessage? reply = await agent.HandleAsync(Rename("whatever"), Community("whatever"));

        Assert.Equal(SnmpErrorStatus.AuthorizationError, reply!.Pdu.Status);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>
    /// Vetting a principal for reading is not authorising it to write: the configuration's <c>Community</c> word
    /// and the per-network map both mark the principal vetted, and neither of them is a write grant.
    /// </summary>
    [Fact]
    public async Task A_principal_vetted_for_reading_is_not_thereby_allowed_to_write()
    {
        var agent = new SnmpAgent(System());

        SnmpMessage? reply = await agent.HandleAsync(Rename("public"), Anyone);

        Assert.Equal(SnmpErrorStatus.AuthorizationError, reply!.Pdu.Status);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>The write community writes, and reads too — net-snmp's <c>rwcommunity</c>, which implies read.</summary>
    [Fact]
    public async Task The_write_community_writes_and_reads()
    {
        var agent = new SnmpAgent(System(), community: "public", writeCommunity: "private");

        SnmpMessage? wrote = await agent.HandleAsync(Rename("private"), Community("private"));
        SnmpMessage? read = await agent.HandleAsync(Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0") with { Community = "private" }, Community("private"));

        Assert.Equal(SnmpErrorStatus.NoError, wrote!.Pdu.Status);
        Assert.Equal("renamed", Assert.Single(read!.Pdu.Varbinds).Value.As<string>());
    }

    /// <summary>
    /// A lab that wants the read community to write says it in two words — the same community for both —
    /// rather than getting it by accident from the first.
    /// </summary>
    [Fact]
    public async Task A_lab_that_names_one_community_for_both_reads_and_writes_with_it()
    {
        var agent = new SnmpAgent(System(), community: "public", writeCommunity: "public");

        SnmpMessage? wrote = await agent.HandleAsync(Rename("public"), Community("public"));

        Assert.Equal(SnmpErrorStatus.NoError, wrote!.Pdu.Status);
        Assert.Equal("renamed", agent.Values.Get<string>("sysName.0"));
    }

    private static SnmpRequestContext User(string user) => new()
    {
        SecurityModel = 3,
        SecurityName = user,
        SecurityLevel = SnmpSecurityLevel.AuthPriv,
    };

    /// <summary>
    /// <b>H1, at v3.</b> A USM user the engine vetted may read; it may not write unless the agent was told it
    /// may — net-snmp's <c>rouser</c> is the default and <c>rwuser</c> the grant. Every v3 user used to be a
    /// writer, at any level it was served at, whenever no VACM stood above the agent.
    /// </summary>
    [Fact]
    public async Task A_v3_user_reads_but_cannot_write_unless_granted()
    {
        var agent = new SnmpAgent(System());

        SnmpMessage? read = await agent.HandleAsync(Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0") with { Version = SnmpVersion.V3, Community = string.Empty }, User("operator"));
        SnmpMessage? wrote = await agent.HandleAsync(Rename(string.Empty, SnmpVersion.V3), User("operator"));

        Assert.Equal("core-1", Assert.Single(read!.Pdu.Varbinds).Value.As<string>());
        Assert.Equal(SnmpErrorStatus.AuthorizationError, wrote!.Pdu.Status);
        Assert.Equal(0, wrote.Pdu.ErrorIndex);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>A user named among the write users writes — the v3 counterpart of the write community.</summary>
    [Fact]
    public async Task A_write_user_writes_and_another_user_still_cannot()
    {
        var agent = new SnmpAgent(System(), writeUsers: ["admin"]);

        SnmpMessage? refused = await agent.HandleAsync(Rename(string.Empty, SnmpVersion.V3), User("operator"));
        SnmpMessage? wrote = await agent.HandleAsync(Rename(string.Empty, SnmpVersion.V3), User("admin"));

        Assert.Equal(SnmpErrorStatus.AuthorizationError, refused!.Pdu.Status);
        Assert.Equal(SnmpErrorStatus.NoError, wrote!.Pdu.Status);
        Assert.Equal("renamed", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>
    /// A write user is a USM principal, not a word: a v2c community spelled like it is a different security
    /// model's name and gets nothing from the grant (RFC 3411 §3.2.2 — a securityName is meaningful only with
    /// its model).
    /// </summary>
    [Fact]
    public async Task A_community_spelled_like_a_write_user_cannot_write()
    {
        var agent = new SnmpAgent(System(), writeUsers: ["admin"]);

        SnmpMessage? reply = await agent.HandleAsync(Rename("admin"), Community("admin"));

        Assert.Equal(SnmpErrorStatus.AuthorizationError, reply!.Pdu.Status);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>
    /// With a VACM above the agent, VACM decides: a user mapped to a group with a write view writes whether or
    /// not the agent names it, as a community does.
    /// </summary>
    [Fact]
    public async Task A_vacm_write_view_decides_for_a_v3_user()
    {
        ISnmpAgent agent = new SnmpAgent(System()).WithVacm(new Vacm()
            .AddUser("operator", "admins")
            .AddView("system", v => v.Include("1.3.6.1.2.1.1"))
            .Grant("admins", readView: "system", writeView: "system"));

        SnmpMessage? wrote = await agent.HandleAsync(Rename(string.Empty, SnmpVersion.V3), User("operator"));

        Assert.Equal(SnmpErrorStatus.NoError, wrote!.Pdu.Status);
    }

    /// <summary>
    /// An access-control layer above (VACM) that granted a write view decides writes itself; the agent
    /// beneath honours the grant it was handed rather than second-guessing it with its own community words.
    /// </summary>
    [Fact]
    public async Task A_write_view_granted_above_the_agent_is_honoured()
    {
        ISnmpAgent agent = new SnmpAgent(System()).WithVacm(new Vacm()
            .AddCommunity("ops", "admins")
            .AddView("system", v => v.Include("1.3.6.1.2.1.1"))
            .Grant("admins", readView: "system", writeView: "system"));

        SnmpMessage? wrote = await agent.HandleAsync(Rename("ops"), Community("ops"));

        Assert.Equal(SnmpErrorStatus.NoError, wrote!.Pdu.Status);
    }

    /// <summary>
    /// RFC 3415 puts access control INSIDE the operation: a GETNEXT must SKIP an object outside the view and
    /// continue, because masking afterwards would end every walk at the first excluded subtree.
    /// </summary>
    [Fact]
    public async Task A_read_view_skips_rather_than_terminates_a_walk()
    {
        var agent = new SnmpAgent(System());
        Oid hidden = Oid.Parse("1.3.6.1.2.1.1.3.0");

        Pdu reply = await AskAsync(
            agent,
            Request(PduType.GetNextRequest, "1.3.6.1.2.1.1.1.0"),
            Anyone with { ReadView = oid => !oid.Equals(hidden) });

        // sysUpTime is skipped; the walk continues to sysName rather than ending
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), Assert.Single(reply.Varbinds).Oid);
    }

    /// <summary>
    /// RFC 3416 §4.2.1 and §4.2.2: an answer that would not fit is <c>tooBig</c>, and nothing after the first
    /// binding that overflowed can change that. So the agent stops there: the view is asked about no binding
    /// past it, where it used to resolve every one for a reply that would carry none.
    /// </summary>
    [Theory]
    [InlineData(PduType.GetRequest)]
    [InlineData(PduType.GetNextRequest)]
    public async Task A_read_stops_resolving_at_the_first_binding_that_does_not_fit(PduType verb)
    {
        var agent = new SnmpAgent(System());
        int asked = 0;

        Pdu reply = await AskAsync(
            agent,
            Request(verb, [.. Enumerable.Repeat("1.3.6.1.2.1.1.1.0", 200)]),
            Anyone with { MaxResponseSize = 100, ReadView = _ => { asked++; return true; } });

        Assert.Equal(SnmpErrorStatus.TooBig, reply.Status);
        Assert.Empty(reply.Varbinds);
        Assert.InRange(asked, 1, 20);
    }

    /// <summary>
    /// A request is bounded by count as well as by octets: one naming more bindings than
    /// <see cref="SnmpAgent.MaxVarbindsPerRequest"/> is answered <c>tooBig</c> and none of it is resolved.
    /// </summary>
    [Fact]
    public async Task A_request_naming_more_bindings_than_the_agent_allows_is_tooBig_unresolved()
    {
        var agent = new SnmpAgent(System()) { MaxVarbindsPerRequest = 3 };
        int asked = 0;
        SnmpRequestContext counted = Anyone with { ReadView = _ => { asked++; return true; } };

        Pdu within = await AskAsync(agent, Request(PduType.GetRequest, [.. Enumerable.Repeat("1.3.6.1.2.1.1.5.0", 3)]), counted);
        Assert.Equal(3, within.Varbinds.Count);

        asked = 0;
        Pdu over = await AskAsync(agent, Request(PduType.GetNextRequest, [.. Enumerable.Repeat("1.3.6.1.2.1.1.5.0", 4)]), counted);

        Assert.Equal(SnmpErrorStatus.TooBig, over.Status);
        Assert.Empty(over.Varbinds);
        Assert.Equal(0, asked);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SnmpAgent(System()) { MaxVarbindsPerRequest = 0 });
    }

    /// <summary>A device captured from the wire can be served straight back — that is the whole point.</summary>
    [Fact]
    public async Task A_snapshot_can_be_served()
    {
        SnmpVariableSet captured = System();

        Pdu reply = await AskAsync(new SnmpAgent(captured), Request(PduType.GetRequest, "1.3.6.1.2.1.1.1.0"));

        Assert.Equal("a switch", Assert.Single(reply.Varbinds).Value.As<string>());
    }
}

/// <summary>
/// <b>The loop the design closes.</b> A walk materialises a device into a variable set; serving that set
/// re-materialises it as something another manager reads. A simulator, a test rig and a proxy are one verb.
/// </summary>
public class ServeTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    private static SnmpVariableSet Captured() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a captured switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.2"), SnmpValue.Counter32(900)),
    ], Mib);

    [Fact]
    public async Task A_captured_device_is_served_and_read_back_over_real_udp()
    {
        await using ISnmpListener served = Captured().Serve();
        await using var exchange = new UdpSnmpExchange();

        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "sim", EndPoint = served.EndPoint, Timeout = TimeSpan.FromSeconds(10) },
            exchange,
            new BerSnmpCodec());

        SnmpVariableSet read = await channel.GetVariablesAsync(
            [Mib.Reference("sysDescr.0"), Mib.Reference("sysName.0")], Mib);

        Assert.Equal("a captured switch", read.Get<string>("sysDescr.0"));
        Assert.Equal("core-1", read.Get<string>("sysName.0"));
    }

    /// <summary>And a walk of it terminates, which is the property a simulator most often gets wrong.</summary>
    [Fact]
    public async Task A_served_set_can_be_walked_to_the_end()
    {
        await using ISnmpListener served = Captured().Serve();
        await using var exchange = new UdpSnmpExchange();

        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "sim", EndPoint = served.EndPoint, Timeout = TimeSpan.FromSeconds(10) },
            exchange,
            new BerSnmpCodec());

        var walked = new List<string>();
        await foreach (SnmpVariableSample sample in channel.WalkAsync(Mib.Reference("1.3.6.1.2.1")))
            walked.Add(Mib.Describe(sample.Object.Oid));

        Assert.Equal(["sysDescr.0", "sysName.0", "ifInOctets.1", "ifInOctets.2"], walked);
    }

    /// <summary>A table served from a capture reads back as a table.</summary>
    [Fact]
    public async Task A_served_capture_reads_back_as_a_typed_table()
    {
        await using ISnmpListener served = Captured().Serve();
        await using var exchange = new UdpSnmpExchange();

        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "sim", EndPoint = served.EndPoint, Timeout = TimeSpan.FromSeconds(10) },
            exchange,
            new BerSnmpCodec());

        SnmpTable table = await channel.GetTableAsync("ifTable", Mib);

        Assert.Equal(2, table.Count);
        Assert.Equal(500u, table[Oid.Parse("1")].Get<uint>("ifInOctets"));
    }

    /// <summary>A community the served agent does not know gets no answer — so the read times out.</summary>
    [Fact]
    public async Task A_wrong_community_gets_no_answer_at_all()
    {
        await using ISnmpListener served = Captured().Serve(community: "s3cret");
        await using var exchange = new UdpSnmpExchange();

        await using var channel = new SnmpChannel(
            new SnmpTarget
            {
                Name = "sim",
                EndPoint = served.EndPoint,
                Community = "public",
                Timeout = TimeSpan.FromMilliseconds(300),
            },
            exchange,
            new BerSnmpCodec());

        await Assert.ThrowsAsync<SnmpUnreachableException>(
            async () => await channel.GetAsync([Mib.Reference("sysName.0")]).ToListAsync());
    }

    private static SnmpChannel Channel(ISnmpListener served, UdpSnmpExchange exchange, string community) => new(
        new SnmpTarget { Name = "sim", EndPoint = served.EndPoint, Community = community, Timeout = TimeSpan.FromSeconds(10) },
        exchange,
        new BerSnmpCodec());

    private static readonly Varbind Renamed = new(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("renamed"u8.ToArray()));

    /// <summary>
    /// <b>H1, over the wire.</b> <c>set.Serve(community: "public")</c> then <c>snmpset -c public</c>: the
    /// read community is refused with <c>authorizationError</c> and the served value is unchanged.
    /// </summary>
    [Fact]
    public async Task A_served_set_refuses_a_write_with_its_read_community()
    {
        SnmpVariableSet values = Captured();
        await using ISnmpListener served = values.Serve(community: "public");
        await using var exchange = new UdpSnmpExchange();
        await using SnmpChannel channel = Channel(served, exchange, "public");

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await channel.SetAsync([Renamed]).ToListAsync());

        Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.ErrorStatus);
        Assert.Equal("core-1", (await channel.GetVariablesAsync([Mib.Reference("sysName.0")], Mib)).Get<string>("sysName.0"));
    }

    [Trait("Regression", "Standards")]
    [Trait("Category", "Integration")]
    [Fact]
    public async Task A_rejected_udp_set_reports_the_failing_binding_and_preserves_both_values()
    {
        Oid serial = Oid.Parse("1.3.6.1.6.3.1.1.6.1.0");
        SnmpVariableSet values = SnmpVariableSet.From(
            [new Varbind(Renamed.Oid, SnmpValue.OctetString("before")), new Varbind(serial, SnmpValue.Integer(5))], Mib);
        await using ISnmpListener served = values.Serve(community: "public", writeCommunity: "private");
        await using var exchange = new UdpSnmpExchange();
        await using SnmpChannel writer = Channel(served, exchange, "private");
        await using SnmpChannel reader = Channel(served, exchange, "public");
        CancellationToken stop = TestContext.Current.CancellationToken;

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(async () =>
            await writer.SetAsync([Renamed, new Varbind(serial, SnmpValue.Integer(4))], stop).ToListAsync(stop));

        Assert.Equal((SnmpErrorStatus.InconsistentValue, 2), (refused.ErrorStatus, refused.ErrorIndex));
        SnmpVariableSet read = await reader.GetVariablesAsync([Renamed.Oid, serial], Mib, stop);
        Assert.Equal("before", read[Renamed.Oid].As<string>());
        Assert.Equal(5, read[serial].As<int>());
    }

    /// <summary>And a served set that names a write community accepts a write carrying it.</summary>
    [Fact]
    public async Task A_served_set_accepts_a_write_with_its_write_community()
    {
        await using ISnmpListener served = Captured().Serve(community: "public", writeCommunity: "private");
        await using var exchange = new UdpSnmpExchange();
        await using SnmpChannel writer = Channel(served, exchange, "private");
        await using SnmpChannel reader = Channel(served, exchange, "public");

        await writer.SetAsync([Renamed]).ToListAsync();

        Assert.Equal("renamed", (await reader.GetVariablesAsync([Mib.Reference("sysName.0")], Mib)).Get<string>("sysName.0"));
    }
}

/// <summary>
/// <b>Access control is a decorator, not a framework.</b> VACM (RFC 3415) confines reads to a view and
/// refuses out-of-view writes around <i>any</i> inner agent — which is the proof that a new server concern
/// costs a decorator and one verb rather than a new hierarchy.
/// </summary>
public class VacmTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    private static SnmpVariableSet Everything() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
    ], Mib);

    private static ISnmpAgent Confined() => new VacmAgent(
        new SnmpAgent(Everything()),
        new Vacm()
            .AddCommunity("public", "readers")
            .AddView("systemOnly", view => view.Include("1.3.6.1.2.1.1"))
            .Grant("readers", readView: "systemOnly"));

    private static SnmpMessage Request(PduType type, string oid, string community = "public") => new()
    {
        Version = SnmpVersion.V2c,
        Community = community,
        Pdu = new Pdu
        {
            Type = type,
            RequestId = 7,
            Varbinds = [new Varbind(Oid.Parse(oid), SnmpValue.Null)],
        },
    };

    private static SnmpRequestContext From(string community) => new()
    {
        SecurityModel = 2,
        SecurityName = community,
    };

    [Fact]
    public async Task An_object_inside_the_view_is_served()
    {
        SnmpMessage? reply = await Confined().HandleAsync(
            Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0"), From("public"));

        Assert.NotNull(reply);
        Assert.Equal("core-1", Assert.Single(reply!.Pdu.Varbinds).Value.As<string>());
    }

    [Fact]
    public async Task An_object_outside_the_view_is_not_served()
    {
        SnmpMessage? reply = await Confined().HandleAsync(
            Request(PduType.GetRequest, "1.3.6.1.2.1.2.2.1.10.1"), From("public"));

        Assert.NotNull(reply);
        Assert.True(Assert.Single(reply!.Pdu.Varbinds).Value.IsException);
    }

    /// <summary>
    /// The walk property again, from the agent's side: a GETNEXT that would leave the view stops with
    /// endOfMibView rather than handing out the next object beyond it.
    /// </summary>
    [Fact]
    public async Task A_walk_stops_at_the_edge_of_the_view()
    {
        SnmpMessage? reply = await Confined().HandleAsync(
            Request(PduType.GetNextRequest, "1.3.6.1.2.1.1.5.0"), From("public"));

        Assert.NotNull(reply);
        Assert.Equal(SmiType.EndOfMibView, Assert.Single(reply!.Pdu.Varbinds).Value.Type);
    }

    /// <summary>A community nothing maps is dropped, so an unmapped principal gets the same silence a bad one does.</summary>
    [Fact]
    public async Task An_unmapped_community_is_dropped()
    {
        Assert.Null(await Confined().HandleAsync(
            Request(PduType.GetRequest, "1.3.6.1.2.1.1.5.0", "guessed"), From("guessed")));
    }

    /// <summary>Without a write view granted, a SET is refused however well the reader is known.</summary>
    [Fact]
    public async Task A_write_is_refused_when_no_write_view_was_granted()
    {
        SnmpMessage write = Request(PduType.SetRequest, "1.3.6.1.2.1.1.5.0");
        write = write with
        {
            Pdu = write.Pdu with
            {
                Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("hacked"u8.ToArray()))],
            },
        };

        SnmpMessage? reply = await Confined().HandleAsync(write, From("public"));

        Assert.NotNull(reply);
        // The exact status, not merely "an error". This principal was granted NO write view, which RFC 3413
        // §3.2(5) answers with authorizationError(16) and error-index 0 -- no single binding is at fault.
        // noAccess(6) with the binding's index (RFC 3416 §4.2.5.1) is the *other* denial: a binding outside a
        // view that exists. This test previously asserted that second pair for the first situation, so it
        // pinned the non-conformant answer and had to be inverted before A11 could be fixed.
        Assert.Equal(SnmpErrorStatus.AuthorizationError, reply.Pdu.Status);
        Assert.Equal(0, reply.Pdu.ErrorIndex);
    }
}

/// <summary>Agents as a deployment composes them: named, bound once, and read back over the wire.</summary>
public class AgentCompositionTests
{
    [Fact]
    public async Task A_named_agent_binds_and_answers()
    {
        SnmpVariableSet served = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("simulated"u8.ToArray()))],
            SnmpMib.Default);

        ServiceProvider services = new ServiceCollection()
            .AddSnmpAgent("sim", _ => new SnmpAgent(served), agent => agent.Bind = "127.0.0.1:0")
            .Services.BuildValidated();

        await using (services)
        {
            ISnmpListener listener = services.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");
            await using var exchange = new UdpSnmpExchange();

            await using var channel = new SnmpChannel(
                new SnmpTarget { Name = "sim", EndPoint = listener.EndPoint, Timeout = TimeSpan.FromSeconds(10) },
                exchange,
                new BerSnmpCodec());

            SnmpVariableSet read = await channel.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0")]);
            Assert.Equal("simulated", read.Get<string>("sysName.0"));
        }
    }

    /// <summary>
    /// <b>An agent's community is a credential, and a credential that does nothing is worse than none.</b>
    /// The configuration's <c>Community</c> is documented as "who may read it; anyone when this is not set" and
    /// carries <c>[Secret]</c>, so an operator who writes it has every reason to believe the agent is now
    /// closed. It reached nothing: the host bound the code-supplied agent and read <c>Bind</c>,
    /// <c>Communities</c> and <c>Concurrency</c> past it.
    /// </summary>
    /// <remarks>
    /// The wrong community must produce silence rather than a refusal — RFC 1157 §4.1 has no "wrong
    /// community" error, and answering one would confirm to a prober that the address is an agent. Silence
    /// reaches the manager as <see cref="SnmpUnreachableException"/>, which is the same thing a dark device
    /// looks like, and that is the correct and deliberate ambiguity.
    /// </remarks>
    [Fact]
    public async Task An_agent_that_names_a_community_in_the_configuration_refuses_every_other_community()
    {
        SnmpVariableSet served = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("closed"u8.ToArray()))],
            SnmpMib.Default);

        ServiceProvider services = new ServiceCollection()
            .AddSnmpAgent("sim", _ => new SnmpAgent(served), agent =>
            {
                agent.Bind = "127.0.0.1:0";
                agent.Community = "s3cret";
            })
            .Services.BuildValidated();

        await using (services)
        {
            ISnmpListener listener = services.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");
            await using var exchange = new UdpSnmpExchange();

            SnmpTarget Speaking(string community) => new()
            {
                Name = "sim",
                EndPoint = listener.EndPoint,
                Community = community,
                Retries = 0,
                Timeout = TimeSpan.FromMilliseconds(600),
            };

            await using (var right = new SnmpChannel(Speaking("s3cret"), exchange, new BerSnmpCodec()))
                Assert.Equal("closed", (await right.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0")])).Get<string>("sysName.0"));

            await using var wrong = new SnmpChannel(Speaking("public"), exchange, new BerSnmpCodec());
            await Assert.ThrowsAsync<SnmpUnreachableException>(
                async () => await wrong.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0")]));
        }
    }

    /// <summary>
    /// <b>H1, the configuration's half.</b> The configuration's <c>Community</c> is "who may read it", and it vets the
    /// principal for the agent beneath — which must not be mistaken for a write grant.
    /// </summary>
    [Fact]
    public async Task The_configurations_read_community_does_not_grant_writes()
    {
        SnmpVariableSet served = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("closed"u8.ToArray()))],
            SnmpMib.Default);

        ServiceProvider services = new ServiceCollection()
            .AddSnmpAgent("sim", _ => new SnmpAgent(served), agent =>
            {
                agent.Bind = "127.0.0.1:0";
                agent.Community = "s3cret";
            })
            .Services.BuildValidated();

        await using (services)
        {
            ISnmpListener listener = services.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");
            await using var exchange = new UdpSnmpExchange();
            await using var channel = new SnmpChannel(
                new SnmpTarget { Name = "sim", EndPoint = listener.EndPoint, Community = "s3cret", Timeout = TimeSpan.FromSeconds(10) },
                exchange,
                new BerSnmpCodec());

            SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(async () => await channel.SetAsync(
                [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("opened"u8.ToArray()))]).ToListAsync());

            Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.ErrorStatus);
        }
    }

    /// <summary>An agent owns a socket, so one name is one bind — asking twice must not bind twice.</summary>
    [Fact]
    public async Task One_name_is_one_bound_agent()
    {
        ServiceProvider services = new ServiceCollection()
            .AddSnmpAgent("sim", _ => new SnmpAgent(SnmpVariableSet.Empty()), a => a.Bind = "127.0.0.1:0")
            .Services.BuildValidated();

        await using (services)
        {
            var factory = services.GetRequiredService<ISnmpAgentHostFactory>();
            Assert.Same(factory.Create("sim"), factory.Create("sim"));
        }
    }

    /// <summary>
    /// A file can name an agent and say where it binds, but only code can say what it serves — so an agent
    /// declared only in configuration says that plainly rather than binding and answering nothing.
    /// </summary>
    [Fact]
    public async Task An_agent_declared_with_nothing_to_serve_says_so()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
                [new("Fathom:Agents:sim:Bind", "127.0.0.1:0")]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            InvalidOperationException failed = Assert.Throws<InvalidOperationException>(
                () => services.GetRequiredService<ISnmpAgentHostFactory>().Create("sim"));

            Assert.Contains("AddSnmpAgent", failed.Message, StringComparison.Ordinal);
        }
    }
}
