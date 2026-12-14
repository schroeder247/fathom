// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>"You hold no view" and "your view does not hold this" are two answers.</b> RFC 3415 §3.2 tells them
/// apart — <c>noSuchView</c> (and <c>noAccessEntry</c>) against <c>notInView</c> — and RFC 3413 §3.2(5) answers
/// them differently on every operation: the first halts the request with <c>authorizationError(16)</c>,
/// index 0, because no binding is at fault; the second is the object simply not being there, per binding.
/// </summary>
public sealed class VacmAgentTests
{
    private static SnmpVariableSet System() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
    ], SnmpMib.Default);

    /// <summary>Three groups: one that reads, one granted a write view and no read view, one mapped and granted nothing.</summary>
    private static ISnmpAgent Guarded() => new VacmAgent(
        new SnmpAgent(System()),
        new Vacm()
            .AddCommunity("public", "readers")
            .AddCommunity("config", "writers")
            .AddCommunity("lobby", "visitors")
            .AddView("system", view => view.Include("1.3.6.1.2.1.1"))
            .Grant("readers", readView: "system")
            .Grant("writers", writeView: "system"));

    private static SnmpMessage Ask(PduType type, string community, SnmpVersion version = SnmpVersion.V2c) => new()
    {
        Version = version,
        Community = community,
        Pdu = new Pdu
        {
            Type = type,
            RequestId = 7,
            ErrorIndex = type == PduType.GetBulkRequest ? 5 : 0,       // max-repetitions
            Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)],
        },
    };

    private static SnmpRequestContext From(string community, int model = 2) => new() { SecurityModel = model, SecurityName = community };

    /// <summary>
    /// A group granted a write view and no read view reads nothing — and is told why. Answered
    /// <c>noSuchObject</c> or <c>endOfMibView</c>, its manager would conclude the agent holds no such objects,
    /// which is false: it holds them, and this principal may not read.
    /// </summary>
    [Theory]
    [InlineData(PduType.GetRequest)]
    [InlineData(PduType.GetNextRequest)]
    [InlineData(PduType.GetBulkRequest)]
    public async Task A_read_by_a_group_with_no_read_view_is_an_authorizationError(PduType read)
    {
        SnmpMessage? reply = await Guarded().HandleAsync(Ask(read, "config"), From("config"));

        Assert.NotNull(reply);
        Assert.Equal(PduType.Response, reply!.Pdu.Type);
        Assert.Equal(SnmpErrorStatus.AuthorizationError, reply.Pdu.Status);
        Assert.Equal(0, reply.Pdu.ErrorIndex);
        Assert.Equal(SmiType.Null, Assert.Single(reply.Pdu.Varbinds).Value.Type);          // the request's bindings back: nothing disclosed
    }

    /// <summary>A principal mapped to a group that was granted nothing at all — RFC 3415's <c>noAccessEntry</c> — is answered the same.</summary>
    [Fact]
    public async Task A_read_by_a_group_with_no_access_entry_is_an_authorizationError()
    {
        SnmpMessage? reply = await Guarded().HandleAsync(Ask(PduType.GetRequest, "lobby"), From("lobby"));

        Assert.NotNull(reply);
        Assert.Equal(SnmpErrorStatus.AuthorizationError, reply!.Pdu.Status);
        Assert.Equal(0, reply.Pdu.ErrorIndex);
    }

    /// <summary>
    /// RFC 1157 has no <c>authorizationError</c>, and its own answer to a name that is not "available for get
    /// operations in the relevant MIB view" is already the right one for a view that holds nothing:
    /// <c>noSuchName</c>, naming the binding (§4.1.2). A v1 manager is told that, not a status folded to
    /// <c>noSuchName</c> with no binding named.
    /// </summary>
    [Fact]
    public async Task A_v1_read_by_a_group_with_no_read_view_is_noSuchName_naming_the_binding()
    {
        SnmpMessage? reply = await Guarded().HandleAsync(Ask(PduType.GetRequest, "config", SnmpVersion.V1), From("config", model: 1));

        Assert.NotNull(reply);
        Pdu sent = SnmpErrorStatus.ForVersion(SnmpVersion.V1, reply!.Pdu);       // as the codec writes it for a v1 manager (RFC 3584 §4.3)
        Assert.Equal(SnmpErrorStatus.NoSuchName, sent.Status);
        Assert.Equal(1, sent.ErrorIndex);
    }

    /// <summary>
    /// The other answer stays what it was: a group that has a read view, asked for an object outside it, is
    /// told the object is not there (<c>notInView</c>, RFC 3413 §3.2), not that it is unauthorised.
    /// </summary>
    [Fact]
    public async Task An_object_outside_a_read_view_that_exists_is_still_noSuchObject()
    {
        SnmpMessage ask = Ask(PduType.GetRequest, "public");
        ask = ask with { Pdu = ask.Pdu with { Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Null)] } };

        SnmpMessage? reply = await Guarded().HandleAsync(ask, From("public"));

        Assert.Equal(SnmpErrorStatus.NoError, reply!.Pdu.Status);
        Assert.Equal(SmiType.NoSuchObject, Assert.Single(reply.Pdu.Varbinds).Value.Type);
    }

    /// <summary>
    /// What is not a request is not answered, view or no view: a Response or a Report arriving at an agent is
    /// dropped (RFC 3416 §4.2.4), and a refusal sent back to one would be the first packet of a loop.
    /// </summary>
    [Theory]
    [InlineData(PduType.Response)]
    [InlineData(PduType.Report)]
    public async Task What_is_not_a_request_is_dropped_whatever_view_its_sender_lacks(PduType type)
        => Assert.Null(await Guarded().HandleAsync(Ask(type, "config"), From("config")));
}
