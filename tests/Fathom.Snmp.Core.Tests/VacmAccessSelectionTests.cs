// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The rest of RFC 3415's access model</b>: a grant is chosen by context, security model and security level
/// (§4, <c>isAccessAllowed</c>), a context the agent does not serve is <c>noSuchContext</c> (§3.2 step 1,
/// reported as <c>snmpUnknownContexts</c> per RFC 3413 §3.2(5)), and a view family's mask leaves arcs as
/// wildcards (<c>vacmViewTreeFamilyMask</c>).
/// </summary>
public sealed class VacmAccessSelectionTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");

    // ifEntry's columns for interface 3, the 0 arc a wildcard: ff:a0 marks arcs 1-9 and 11.
    private const string IfEntryForThree = "1.3.6.1.2.1.2.2.1.0.3";
    private static readonly byte[] ColumnWildcard = [0xFF, 0xA0];

    private static Vacm Frozen(Vacm vacm)
    {
        vacm.MakeReadOnly();
        return vacm;
    }

    /// <summary>A masked family reaches every column of one row and nothing of the next.</summary>
    [Fact]
    public void A_masked_family_matches_any_value_in_its_wildcard_arcs()
    {
        Vacm vacm = Frozen(new Vacm().AddView("row3", v => v.Include(IfEntryForThree, ColumnWildcard)));

        Assert.True(vacm.InView("row3", Oid.Parse("1.3.6.1.2.1.2.2.1.2.3")));     // ifDescr.3
        Assert.True(vacm.InView("row3", Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")));    // ifInOctets.3
        Assert.False(vacm.InView("row3", Oid.Parse("1.3.6.1.2.1.2.2.1.2.4")));    // ifDescr.4
        Assert.False(vacm.InView("row3", Oid.Parse("1.3.6.1.2.1.2.2.1.2")));      // shorter than the family
    }

    /// <summary>Two families of one length can both match; the lexicographically greater subtree decides (RFC 3415).</summary>
    [Fact]
    public void Between_families_of_one_length_the_greater_subtree_decides()
    {
        Vacm vacm = Frozen(new Vacm()
            .AddView("row3", v => v.Include(IfEntryForThree, ColumnWildcard).Exclude("1.3.6.1.2.1.2.2.1.7.3"))
            .AddView("admin3", v => v.Exclude(IfEntryForThree, ColumnWildcard).Include("1.3.6.1.2.1.2.2.1.7.3")));

        Assert.False(vacm.InView("row3", Oid.Parse("1.3.6.1.2.1.2.2.1.7.3")));    // ifAdminStatus.3: 7 > 0, the exclusion
        Assert.True(vacm.InView("row3", Oid.Parse("1.3.6.1.2.1.2.2.1.8.3")));
        Assert.True(vacm.InView("admin3", Oid.Parse("1.3.6.1.2.1.2.2.1.7.3")));
        Assert.False(vacm.InView("admin3", Oid.Parse("1.3.6.1.2.1.2.2.1.8.3")));
    }

    /// <summary>A grant for the request's own security model is chosen over one for any model.</summary>
    [Fact]
    public void A_grant_for_the_requests_model_wins_over_any_model()
    {
        Vacm vacm = Frozen(new Vacm().Grant("ops", readView: "any").Grant("ops", readView: "usm", securityModel: 3));

        Assert.Equal("usm", vacm.AccessFor("ops", "", 3, SnmpSecurityLevel.AuthPriv)?.Read);
        Assert.Equal("any", vacm.AccessFor("ops", "", 2, SnmpSecurityLevel.NoAuthNoPriv)?.Read);
    }

    /// <summary>A grant asks for a least level: below it the grant does not apply, and a lower one serves instead.</summary>
    [Fact]
    public void A_grant_applies_only_from_its_security_level_up()
    {
        Vacm vacm = Frozen(new Vacm()
            .Grant("ops", readView: "all")
            .Grant("ops", readView: "all", writeView: "all", securityLevel: SnmpSecurityLevel.AuthPriv));

        Assert.Null(vacm.AccessFor("ops", "", 3, SnmpSecurityLevel.AuthNoPriv)?.Write);
        Assert.Equal("all", vacm.AccessFor("ops", "", 3, SnmpSecurityLevel.AuthPriv)?.Write);
    }

    /// <summary>An exact context is chosen over a prefix, and a longer prefix over a shorter.</summary>
    [Fact]
    public void An_exact_context_wins_over_a_prefix_and_a_longer_prefix_over_a_shorter()
    {
        Vacm vacm = Frozen(new Vacm()
            .Grant("ops", readView: "tenants", context: "tenant-", contextMatch: VacmContextMatch.Prefix)
            .Grant("ops", readView: "east", context: "tenant-east-", contextMatch: VacmContextMatch.Prefix)
            .Grant("ops", readView: "one", context: "tenant-east-1"));

        Assert.Equal("one", vacm.AccessFor("ops", "tenant-east-1", 3, SnmpSecurityLevel.AuthPriv)?.Read);
        Assert.Equal("east", vacm.AccessFor("ops", "tenant-east-2", 3, SnmpSecurityLevel.AuthPriv)?.Read);
        Assert.Equal("tenants", vacm.AccessFor("ops", "tenant-west", 3, SnmpSecurityLevel.AuthPriv)?.Read);
        Assert.Null(vacm.AccessFor("ops", "", 3, SnmpSecurityLevel.AuthPriv));
    }

    private static ISnmpAgent Agent(Vacm vacm) => new SnmpAgent(SnmpVariableSet.From(
    [
        new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(SysName, SnmpValue.OctetString("core-1"u8.ToArray())),
    ], SnmpMib.Default)).WithVacm(vacm);

    private static async Task<Pdu> AskAsync(ISnmpAgent agent, PduType type, string context, SnmpSecurityLevel level, Varbind binding)
    {
        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage { Version = SnmpVersion.V3, Community = string.Empty, Pdu = new Pdu { Type = type, RequestId = 3, Varbinds = [binding] } },
            new SnmpRequestContext { SecurityModel = 3, SecurityName = "alice", SecurityLevel = level, ContextName = context });
        Assert.NotNull(reply);
        return reply!.Pdu;
    }

    /// <summary>A request in a context the agent does not serve is reported as <c>snmpUnknownContexts</c>, and counted.</summary>
    [Fact]
    public async Task An_unknown_context_is_reported_as_snmpUnknownContexts()
    {
        Vacm vacm = new Vacm().AddUser("alice", "ops").AddView("all", "1.3.6.1").Grant("ops", readView: "all");
        ISnmpAgent agent = Agent(vacm);

        Pdu reply = await AskAsync(agent, PduType.GetRequest, "nowhere", SnmpSecurityLevel.AuthPriv, new Varbind(SysDescr, SnmpValue.Null));

        Assert.Equal(PduType.Report, reply.Type);
        Varbind counter = Assert.Single(reply.Varbinds);
        Assert.Equal(Oid.Parse("1.3.6.1.6.3.12.1.5.0"), counter.Oid);
        Assert.Equal(1u, counter.Value.As<uint>());
        Assert.Equal(1, vacm.UnknownContexts);
    }

    /// <summary>A context a prefix grant reaches is served once it is declared, and the default context, granted nothing, is not.</summary>
    [Fact]
    public async Task A_declared_context_is_served_by_the_prefix_grant_that_reaches_it()
    {
        ISnmpAgent agent = Agent(new Vacm()
            .AddUser("alice", "ops")
            .AddView("all", "1.3.6.1")
            .AddContext("tenant-a")
            .Grant("ops", readView: "all", context: "tenant-", contextMatch: VacmContextMatch.Prefix));

        Pdu served = await AskAsync(agent, PduType.GetRequest, "tenant-a", SnmpSecurityLevel.AuthPriv, new Varbind(SysDescr, SnmpValue.Null));
        Pdu refused = await AskAsync(agent, PduType.GetRequest, "", SnmpSecurityLevel.AuthPriv, new Varbind(SysDescr, SnmpValue.Null));

        Assert.Equal(SnmpErrorStatus.NoError, served.Status);
        Assert.Equal("a switch", served.Varbinds[0].Value.ToString());
        Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.Status);
    }

    /// <summary>A write view granted only at authPriv is not held by a request that was not encrypted.</summary>
    [Fact]
    public async Task A_write_granted_at_authPriv_is_refused_to_an_unencrypted_request()
    {
        ISnmpAgent agent = Agent(new Vacm()
            .AddUser("alice", "ops")
            .AddView("all", "1.3.6.1")
            .Grant("ops", readView: "all")
            .Grant("ops", readView: "all", writeView: "all", securityLevel: SnmpSecurityLevel.AuthPriv));
        Varbind rename = new(SysName, SnmpValue.OctetString("core-2"u8.ToArray()));

        Pdu signed = await AskAsync(agent, PduType.SetRequest, "", SnmpSecurityLevel.AuthNoPriv, rename);
        Pdu sealedWrite = await AskAsync(agent, PduType.SetRequest, "", SnmpSecurityLevel.AuthPriv, rename);

        Assert.Equal(SnmpErrorStatus.AuthorizationError, signed.Status);
        Assert.Equal(SnmpErrorStatus.NoError, sealedWrite.Status);
    }
}
