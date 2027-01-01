// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A SET is judged whole before any of it is applied</b> (RFC 3416 §4.2.5) — by what the MIB says of the
/// object where a MIB describes it, and by whether its answer can be sent at all, which is known before the
/// first binding is looked at because the answer to a SET is its own bindings back.
/// </summary>
public sealed class AgentSetTests
{
    private static readonly SnmpRequestContext Writer = new()
    {
        SecurityModel = 2,
        SecurityName = "private",
    };

    private static SnmpMessage Set(SnmpVersion version, params Varbind[] writes) => new()
    {
        Version = version,
        Community = "private",
        Pdu = new Pdu { Type = PduType.SetRequest, RequestId = 9, Varbinds = writes },
    };

    private static async Task<Pdu> AnswerAsync(ISnmpAgent agent, SnmpMessage request, SnmpRequestContext? context = null)
    {
        SnmpMessage? reply = await agent.HandleAsync(request, context ?? Writer, TestContext.Current.CancellationToken);
        Assert.NotNull(reply);
        return reply!.Pdu;
    }

    /// <summary>
    /// An agent serving a captured device, or standing in front of one, holds objects no compiled MIB names.
    /// MAX-ACCESS is a MIB's word about an object type, so where there is no object type there is nothing to
    /// refuse the write by: the nearest node above such an object is a branch of the tree, whose access says
    /// nothing about what hangs below it.
    /// </summary>
    [Fact]
    public async Task A_held_object_no_mib_describes_stays_writable()
    {
        Oid vendor = Oid.Parse("1.3.6.1.4.1.99999.7.1.0");
        var agent = new SnmpAgent(SnmpVariableSet.From([new Varbind(vendor, SnmpValue.Integer(1))], SnmpMib.Default), writeCommunity: "private");

        Pdu reply = await AnswerAsync(agent, Set(SnmpVersion.V2c, new Varbind(vendor, SnmpValue.Integer(2))));

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(2, agent.Values.Get<int>(vendor.ToString()));
    }

    /// <summary>The same object written with another type than it holds is still refused: what no MIB describes is held to its own type.</summary>
    [Fact]
    public async Task A_held_object_no_mib_describes_is_still_held_to_its_type()
    {
        Oid vendor = Oid.Parse("1.3.6.1.4.1.99999.7.1.0");
        var agent = new SnmpAgent(SnmpVariableSet.From([new Varbind(vendor, SnmpValue.Integer(1))], SnmpMib.Default), writeCommunity: "private");

        Pdu reply = await AnswerAsync(agent, Set(SnmpVersion.V2c, new Varbind(vendor, SnmpValue.OctetString("two"u8.ToArray()))));

        Assert.Equal(7, reply.ErrorStatus);                 // wrongType
        Assert.Equal(1, agent.Values.Get<int>(vendor.ToString()));
    }

    /// <summary>
    /// RFC 3416 §4.2.5: a SET whose response — the request's own bindings, back — would be larger than the
    /// requester can receive is answered <c>tooBig</c>, index 0, with no bindings, and "processing of the
    /// SetRequest-PDU terminates immediately thereafter". Judged before the commit: applied first, the write
    /// would have happened and the manager been told nothing it could act on.
    /// </summary>
    [Fact]
    public async Task A_set_whose_answer_would_not_fit_is_tooBig_and_writes_nothing()
    {
        Oid name = Oid.Parse("1.3.6.1.2.1.1.5.0");          // sysName.0, read-write
        var agent = new SnmpAgent(SnmpVariableSet.From([new Varbind(name, SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default), writeCommunity: "private");

        Pdu reply = await AnswerAsync(
            agent,
            Set(SnmpVersion.V2c, new Varbind(name, SnmpValue.OctetString(new byte[600]))),
            Writer with { MaxResponseSize = 484 });

        Assert.Equal(SnmpErrorStatus.TooBig, reply.Status);
        Assert.Equal(0, reply.ErrorIndex);
        Assert.Empty(reply.Varbinds);
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    /// <summary>
    /// RFC 1157 §4.1.5: a v1 agent answering <c>tooBig</c> sends "the GetResponse-PDU of identical form" to
    /// the request, its error fields aside — the bindings come back as they were sent, where RFC 3416 sends none.
    /// </summary>
    [Fact]
    public async Task A_v1_set_answered_tooBig_carries_the_requests_bindings_back()
    {
        Oid name = Oid.Parse("1.3.6.1.2.1.1.5.0");
        var agent = new SnmpAgent(SnmpVariableSet.From([new Varbind(name, SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default), writeCommunity: "private");
        Varbind write = new(name, SnmpValue.OctetString(new byte[600]));

        Pdu reply = await AnswerAsync(agent, Set(SnmpVersion.V1, write), Writer with { SecurityModel = 1, MaxResponseSize = 484 });

        Assert.Equal(SnmpErrorStatus.TooBig, reply.Status);
        Assert.Equal(0, reply.ErrorIndex);
        Assert.Equal(write, Assert.Single(reply.Varbinds));
        Assert.Equal("core-1", agent.Values.Get<string>("sysName.0"));
    }

    private static readonly Oid Name = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid Location = Oid.Parse("1.3.6.1.2.1.1.6.0");
    private static readonly Oid Serial = Oid.Parse("1.3.6.1.6.3.1.1.6.1.0");

    private static Varbind Number(Oid oid, int value) => new(oid, SnmpValue.Integer(value));
    private static Varbind Text(Oid oid, string value) => new(oid, SnmpValue.OctetString(value));

    private static SnmpAgent Agent() => new(SnmpVariableSet.From(
        [Text(Name, "old"), Text(Location, "west"), Number(Serial, 5)], SnmpMib.Default), writeCommunity: "private");

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task Two_managers_cannot_both_take_the_same_serial_numberAsync()
    {
        SnmpAgent agent = Agent();
        using var writers = new Barrier(2);
        CancellationToken stop = TestContext.Current.CancellationToken;
        // A legal interleaving. Both managers have validated the first binding by the time they
        // reach the second. The bound lets a serialized implementation proceed with one writer.
        SnmpRequestContext context = Writer with
        {
            WriteView = oid =>
            {
                if (oid == Name) writers.SignalAndWait(TimeSpan.FromSeconds(2), stop);
                return true;
            },
        };
        Task<Pdu> WriteAsync(string name, int id) => Task.Run(() =>
        {
            SnmpMessage message = Set(SnmpVersion.V2c, Number(Serial, 5), Text(Name, name));
            return AnswerAsync(agent, message with { Pdu = message.Pdu with { RequestId = id } }, context);
        }, stop);
        Pdu[] answers = await Task.WhenAll(WriteAsync("east", 1), WriteAsync("west", 2));
        Pdu winner = Assert.Single(answers, p => p.Status == SnmpErrorStatus.NoError);
        Assert.Single(answers, p => p.Status == SnmpErrorStatus.InconsistentValue && p.ErrorIndex == 1);
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal(winner.RequestId == 1 ? "east" : "west", agent.Values[Name].As<string>());
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task Reading_only_the_first_answer_still_applies_one_whole_twin_setAsync()
    {
        await using SnmpTwin twin = Agent().Twin;
        _ = await twin.SetAsync([Text(Name, "new"), Text(Location, "east")], TestContext.Current.CancellationToken)
            .FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal("new", twin.Values[Name].As<string>());
        Assert.Equal("east", twin.Values[Location].As<string>());
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task A_failed_second_binding_leaves_the_first_unchangedAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await AnswerAsync(agent, Set(SnmpVersion.V2c, Text(Name, "new"), Number(Location, 9)));
        Assert.Equal((SnmpErrorStatus.WrongType, 2), (reply.Status, reply.ErrorIndex));
        Assert.Equal("old", agent.Values[Name].As<string>());
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task SysName_is_at_most_255_octetsAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await AnswerAsync(agent, Set(SnmpVersion.V2c, Text(Location, "east"), Text(Name, new string('a', 256))));
        Assert.Equal((SnmpErrorStatus.WrongLength, 2), (reply.Status, reply.ErrorIndex));
        Assert.Equal("west", agent.Values[Location].As<string>());
    }
}
