// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.AgentX.Tests;

/// <summary>
/// <b>An agent's tree, extended by subagents over real sockets</b>: every SNMP verb answered across the agent's own objects
/// and the subagents', by whoever is authoritative for each (RFC 2741 §7.2), with the agent's access control over all of it.
/// </summary>
public sealed class MasterTests
{
    // What the master's own agent serves: a little of the system group, and an object inside the subtree a subagent takes.
    private static SnmpAgent Served() => new(Lab.Values(
        ("1.3.6.1.2.1.1.1.0", Lab.Text("the master")),
        ("1.3.6.1.2.1.1.5.0", Lab.Text("master-1")),
        ("1.3.6.1.4.1.99999.9.0", Lab.Text("shadowed")),
        ("1.3.6.1.6.3.1.1.6.1.0", SnmpValue.Integer(1))));

    // What a subagent serves under 1.3.6.1.4.1.99999.
    private static SnmpVariableSet Enterprise() => Lab.Values(
        ("1.3.6.1.4.1.99999.1.0", Lab.Text("from the subagent")),
        ("1.3.6.1.4.1.99999.2.0", SnmpValue.Integer(42)),
        ("1.3.6.1.4.1.99999.3.1", SnmpValue.Counter64(1UL << 40)),
        ("1.3.6.1.4.1.99999.3.2", SnmpValue.Gauge32(7)));

    [Fact]
    public async Task A_get_is_answered_from_the_agent_and_the_subagent_at_once()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        Pdu answer = await Lab.GetAsync(agent, "1.3.6.1.2.1.1.5.0", "1.3.6.1.4.1.99999.2.0", "1.3.6.1.4.1.99999.7.0");

        Assert.Equal(SnmpErrorStatus.NoError, answer.Status);
        Assert.Equal(Lab.Text("master-1"), answer.Varbinds[0].Value);
        Assert.Equal(SnmpValue.Integer(42), answer.Varbinds[1].Value);
        Assert.Equal(SmiType.NoSuchObject, answer.Varbinds[2].Value.Type);               // the subagent's answer for what it does not hold
    }

    [Fact]
    public async Task A_walk_crosses_from_the_agent_into_the_subagent_and_back()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        List<Varbind> walked = await Lab.WalkAsync(agent, "1.3.6.1.2.1.1");

        string[] oids = [.. walked.Select(found => found.Oid.ToString()).Where(oid => !oid.StartsWith("1.3.6.1.2.1.74", StringComparison.Ordinal))];
        Assert.Equal(
            ["1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.5.0", "1.3.6.1.4.1.99999.1.0", "1.3.6.1.4.1.99999.2.0", "1.3.6.1.4.1.99999.3.1", "1.3.6.1.4.1.99999.3.2", "1.3.6.1.6.3.1.1.6.1.0"],
            oids);
        Assert.DoesNotContain(walked, found => found.Value == Lab.Text("shadowed"));     // the subagent is authoritative in its subtree
    }

    [Fact]
    public async Task A_getbulk_lays_its_columns_out_across_regions()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        Pdu bulk = await Lab.AskAsync(agent, PduType.GetBulkRequest,
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.Null), new Varbind(Oid.Parse("1.3.6.1.4.1.99999"), SnmpValue.Null), new Varbind(Oid.Parse("1.3.6.1.3"), SnmpValue.Null)],
            nonRepeaters: 1, maxRepetitions: 3);

        Assert.Equal(SnmpErrorStatus.NoError, bulk.Status);
        Assert.Equal(
            [
                "1.3.6.1.2.1.1.5.0",                                                     // the non-repeater's successor
                "1.3.6.1.4.1.99999.1.0", "1.3.6.1.4.1.99999.1.0",                        // row 1: the subagent's column, then the agent's (it crossed in)
                "1.3.6.1.4.1.99999.2.0", "1.3.6.1.4.1.99999.2.0",
                "1.3.6.1.4.1.99999.3.1", "1.3.6.1.4.1.99999.3.1",
            ],
            bulk.Varbinds.Select(found => found.Oid.ToString()));
    }

    [Fact]
    public async Task A_getbulk_stops_at_the_requesters_size_budget()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        Pdu bulk = await Lab.AskAsync(agent, PduType.GetBulkRequest, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999"), SnmpValue.Null)],
            Lab.Reader with { MaxResponseSize = 60 }, maxRepetitions: 10);

        Assert.Equal(SnmpErrorStatus.NoError, bulk.Status);
        Assert.InRange(bulk.Varbinds.Count, 1, 3);
        Assert.True(bulk.Varbinds.Sum(found => found.EncodedLength) <= 60);
    }

    [Fact]
    public async Task A_set_reaches_the_subagent_and_changes_what_it_serves()
    {
        await using Lab lab = await Lab.StartAsync();
        SnmpVariableSet held = Enterprise();
        var served = new SnmpAgent(held);
        await lab.SubagentAsync(served, ["1.3.6.1.4.1.99999"]);
        ISnmpAgent agent = lab.Master.Extend(Served());

        Pdu set = await Lab.AskAsync(agent, PduType.SetRequest, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.0"), SnmpValue.Integer(43))], Lab.Writer);

        Assert.Equal(SnmpErrorStatus.NoError, set.Status);
        Assert.Equal(SnmpValue.Integer(43), (await Lab.GetAsync(agent, "1.3.6.1.4.1.99999.2.0")).Varbinds[0].Value);
    }

    [Fact]
    public async Task A_set_no_layer_granted_writes_is_refused_before_the_subagent_hears_of_it()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        Pdu set = await Lab.AskAsync(agent, PduType.SetRequest, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.0"), SnmpValue.Integer(43))]);

        Assert.Equal((SnmpErrorStatus.AuthorizationError, 0), (set.Status, set.ErrorIndex));
        Assert.Equal(SnmpValue.Integer(42), (await Lab.GetAsync(agent, "1.3.6.1.4.1.99999.2.0")).Varbinds[0].Value);
    }

    [Fact]
    public async Task A_set_that_fails_in_one_part_is_made_in_none()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        var served = new SnmpAgent(Lab.Values(("1.3.6.1.4.1.11111.1.0", SnmpValue.Integer(1))));
        ISnmpAgent agent = lab.Master.Extend(served);

        // The subagent rejects its value at TestSet, so the local change must never be published.
        Pdu set = await Lab.AskAsync(agent, PduType.SetRequest,
            [new Varbind(Oid.Parse("1.3.6.1.4.1.11111.1.0"), SnmpValue.Integer(2)), new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.0"), Lab.Text("not a number"))],
            Lab.Writer);

        Assert.Equal((SnmpErrorStatus.WrongType, 2), (set.Status, set.ErrorIndex));
        Assert.Equal(SnmpValue.Integer(1), (await Lab.GetAsync(agent, "1.3.6.1.4.1.11111.1.0")).Varbinds[0].Value);
        Assert.Equal(SnmpValue.Integer(42), (await Lab.GetAsync(agent, "1.3.6.1.4.1.99999.2.0")).Varbinds[0].Value);
    }

    [Fact]
    public async Task The_requesters_view_covers_the_subagents_objects()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());
        Oid hidden = Oid.Parse("1.3.6.1.4.1.99999.2");
        SnmpRequestContext viewer = Lab.Reader with { ReadView = oid => !oid.StartsWith(hidden) };

        Pdu get = await Lab.AskAsync(agent, PduType.GetRequest, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.0"), SnmpValue.Null)], viewer);
        List<Varbind> walked = await Lab.WalkAsync(agent, "1.3.6.1.4.1.99999", viewer);

        Assert.Equal(SmiType.NoSuchObject, get.Varbinds[0].Value.Type);
        Assert.Equal(["1.3.6.1.4.1.99999.1.0", "1.3.6.1.4.1.99999.3.1", "1.3.6.1.4.1.99999.3.2"], walked.Take(3).Select(found => found.Oid.ToString()));
    }

    [Fact]
    public async Task A_v1_requester_is_answered_in_v1()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        Pdu missing = await Lab.AskAsync(agent, PduType.GetRequest,
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null), new Varbind(Oid.Parse("1.3.6.1.4.1.99999.7.0"), SnmpValue.Null)], version: SnmpVersion.V1);
        List<Varbind> walked = await Lab.WalkAsync(agent, "1.3.6.1.4.1.99999", version: SnmpVersion.V1);

        Assert.Equal((SnmpErrorStatus.NoSuchName, 2), (missing.Status, missing.ErrorIndex));
        Assert.DoesNotContain(walked, found => found.Value.Type == SmiType.Counter64);    // RFC 3584 §4.2.2.1: stepped over
        Assert.Contains(walked, found => found.Oid == Oid.Parse("1.3.6.1.4.1.99999.3.2"));
    }

    [Fact]
    public async Task A_principal_the_agent_refuses_hears_nothing_even_of_the_subagents_objects()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(new SnmpAgent(Lab.Values(("1.3.6.1.2.1.1.5.0", Lab.Text("x"))), community: "secret"));

        SnmpMessage? answer = await agent.HandleAsync(
            new SnmpMessage { Version = SnmpVersion.V2c, Community = "public", Pdu = new Pdu { Type = PduType.GetRequest, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.0"), SnmpValue.Null)] } },
            Lab.Reader);

        Assert.Null(answer);
    }

    [Fact]
    public async Task When_a_subagent_leaves_its_subtree_is_the_agents_again()
    {
        await using Lab lab = await Lab.StartAsync();
        SnmpAgentXSubagent subagent = await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        await subagent.StopAsync(CancellationToken.None);

        // The session leaves the table first, then its registrations are withdrawn and the close is said (1803): wait
        // for the last of those, or the read below can still find the subagent's region.
        Assert.True(await Eventually.TrueAsync(() => lab.Log.GetSnapshot().Any(record => record.Id.Id == 1803 && record.Message.Contains("reasonShutdown", StringComparison.Ordinal))));
        Assert.Empty(lab.Master.Sessions);
        Assert.Equal(Lab.Text("shadowed"), (await Lab.GetAsync(agent, "1.3.6.1.4.1.99999.9.0")).Varbinds[0].Value);
    }

    [Fact]
    public async Task Stopping_the_master_tells_every_subagent_and_ends_cleanly()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.88888");

        await lab.Master.StopAsync(CancellationToken.None);

        Task executed = lab.Master.ExecuteTask!;                                          // a stop is not a fault of the service
        Assert.True(executed.IsCompletedSuccessfully, $"the service ended {executed.Status}: {executed.Exception}");
        Assert.DoesNotContain(lab.Log.GetSnapshot(), record => record.Level >= LogLevel.Warning && record.Category == AgentXLog.MasterCategory);
        Assert.Empty(lab.Master.Sessions);
        Assert.True(await Eventually.TrueAsync(() => lab.Log.GetSnapshot().Count(record => record.Id.Id == 1854 && record.Message.Contains("reasonShutdown", StringComparison.Ordinal)) == 2));
    }

    [Fact]
    public async Task A_subagent_that_does_not_answer_is_genErr_and_after_three_is_closed()
    {
        await using Lab lab = await Lab.StartAsync(TimeSpan.FromSeconds(1));
        RawPeer silent = await lab.PeerAsync();
        Assert.True((await silent.RegisterAsync("1.3.6.1.4.1.99999")).Succeeded);
        ISnmpAgent agent = lab.Master.Extend(Served());

        for (int i = 0; i < SnmpAgentXMaster.UnresponsiveAfter; i++)
        {
            Pdu answer = await Lab.GetAsync(agent, "1.3.6.1.4.1.99999.1.0");
            Assert.Equal((SnmpErrorStatus.GenErr, 1), (answer.Status, answer.ErrorIndex));
        }

        Assert.Empty(lab.Master.Sessions);
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1809);
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1810);
        AgentXPdu close;
        do close = await silent.NextAsync(); while (close is not AgentXClose);
        Assert.Equal(AgentXCloseReason.Timeouts, ((AgentXClose)close).Reason);
    }

    [Theory]
    [InlineData(SnmpErrorStatus.UndoFailed)]
    [InlineData(SnmpErrorStatus.GenErr)]
    public async Task A_commit_that_cannot_be_undone_is_reported_undoFailed(SnmpErrorStatus result)
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer broken = await lab.PeerAsync();
        await broken.RegisterAsync("1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());

        Task<Pdu> set = Lab.AskAsync(agent, PduType.SetRequest, [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.Integer(1))], Lab.Writer);
        AgentXPdu test = await broken.NextAsync();
        Assert.Equal(AgentXPduType.TestSet, test.Header.Type);
        await broken.AnswerAsync(test);
        AgentXPdu commit = await broken.NextAsync();
        await broken.AnswerAsync(commit, (ushort)SnmpErrorStatus.CommitFailed, 1);
        AgentXPdu undo = await broken.NextAsync();
        Assert.Equal(AgentXPduType.UndoSet, undo.Header.Type);
        Assert.Equal(test.Header.TransactionId, undo.Header.TransactionId);                // §6.1: one transaction for the request
        await broken.AnswerAsync(undo, (ushort)result, 1);

        Pdu answer = await set;
        Assert.Equal((SnmpErrorStatus.UndoFailed, 0), (answer.Status, answer.ErrorIndex));
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1815);
    }

    [Fact]
    public async Task A_subagents_notification_is_on_the_masters_stream()
    {
        await using Lab lab = await Lab.StartAsync();
        SnmpAgentXSubagent subagent = await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        await using IAsyncEnumerator<SnmpNotification> notifications = lab.Master.ReadNotificationsAsync().GetAsyncEnumerator();
        ValueTask<bool> next = notifications.MoveNextAsync();

        bool accepted = await subagent.Trap(Oid.Parse("1.3.6.1.4.1.99999.0.1")).Add(Oid.Parse("1.3.6.1.4.1.99999.2.0"), SnmpValue.Integer(42)).SendAsync();

        Assert.True(accepted);
        Assert.True(await next);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.99999.0.1"), notifications.Current.TrapOid);
        Assert.Equal(SnmpValue.Integer(42), Assert.Single(notifications.Current.Varbinds).Value);
    }

    [Fact]
    public async Task A_notification_without_its_preamble_is_refused_at_the_binding_that_broke_it()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync();

        AgentXResponse refused = await peer.AskAsync(new AgentXVarbinds(peer.Header(AgentXPduType.Notify),
            [new Varbind(SnmpAgentXMaster.SysUpTime0, SnmpValue.TimeTicks(1)), new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.Integer(1))]));

        Assert.Equal(((ushort)AgentXError.ProcessingError, (ushort)2), (refused.Error, refused.Index));
        Assert.Equal(2, refused.Varbinds.Count);                                          // §7.1 step 6: the bindings echoed
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1811);
    }

    [Fact]
    public async Task Advertised_capabilities_are_the_sysORTable_in_their_context()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync();
        ISnmpAgent agent = lab.Master.Extend(Served());

        Assert.True((await peer.AskAsync(new AgentXAgentCaps(peer.Header(AgentXPduType.AddAgentCaps), Oid.Parse("1.3.6.1.4.1.99999.10"), "the lab's capabilities"))).Succeeded);
        List<Varbind> table = await Lab.WalkAsync(agent, "1.3.6.1.2.1.1.8");

        Assert.Equal(SmiType.TimeTicks, table[0].Value.Type);                             // sysORLastChange.0
        Assert.Contains(table, found => found.Oid.StartsWith(Oid.Parse("1.3.6.1.2.1.1.9.1.2")) && found.Value == SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.99999.10")));
        Assert.Contains(table, found => found.Oid.StartsWith(Oid.Parse("1.3.6.1.2.1.1.9.1.3")) && found.Value == Lab.Text("the lab's capabilities"));
        Assert.Equal((ushort)AgentXError.UnknownAgentCaps, (await peer.AskAsync(new AgentXAgentCaps(peer.Header(AgentXPduType.RemoveAgentCaps), Oid.Parse("1.3.6.1.4.1.99999.11"), null))).Error);
        Assert.True((await peer.AskAsync(new AgentXAgentCaps(peer.Header(AgentXPduType.RemoveAgentCaps), Oid.Parse("1.3.6.1.4.1.99999.10"), null))).Succeeded);
    }

    [Fact]
    public async Task The_agentx_mib_lists_the_sessions_and_a_manager_can_close_one()
    {
        await using Lab lab = await Lab.StartAsync();
        SnmpAgentXSubagent subagent = await lab.SubagentAsync(Enterprise(), "1.3.6.1.4.1.99999");
        ISnmpAgent agent = lab.Master.Extend(Served());
        SnmpAgentXSession session = Assert.Single(lab.Master.Sessions);

        List<Varbind> mib = await Lab.WalkAsync(agent, "1.3.6.1.2.1.74");
        Oid adminStatus = Oid.Parse($"1.3.6.1.2.1.74.1.3.2.1.4.{session.Connection}.{session.Id}");
        Assert.Contains(mib, found => found.Oid == Oid.Parse("1.3.6.1.2.1.74.1.1.1.0") && found.Value == SnmpValue.Integer(5));
        Assert.Contains(mib, found => found.Oid == Oid.Parse($"1.3.6.1.2.1.74.1.3.2.1.3.{session.Connection}.{session.Id}") && found.Value == Lab.Text("lab subagent"));
        Assert.Contains(mib, found => found.Oid.StartsWith(Oid.Parse("1.3.6.1.2.1.74.1.4.2.1.3")) && found.Value == SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.99999")));
        Assert.Contains(mib, found => found.Oid == adminStatus && found.Value == SnmpValue.Integer(1));

        Pdu down = await Lab.AskAsync(agent, PduType.SetRequest, [new Varbind(adminStatus, SnmpValue.Integer(2))], Lab.Writer);

        Assert.Equal(SnmpErrorStatus.NoError, down.Status);
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1817);
        Assert.True(await Eventually.TrueAsync(() => lab.Log.GetSnapshot().Any(record => record.Id.Id == 1854 && record.Message.Contains("reasonByManager", StringComparison.Ordinal))));
        Assert.True(await Eventually.TrueAsync(() => subagent.SessionId is { } again && again != session.Id), "the subagent opened a new session");
    }

    [Fact]
    public async Task Only_a_sessions_admin_status_is_writable_and_only_to_up_or_down()
    {
        await using Lab lab = await Lab.StartAsync();
        await lab.PeerAsync();
        ISnmpAgent agent = lab.Master.Extend(Served());
        SnmpAgentXSession session = Assert.Single(lab.Master.Sessions);

        Pdu timeout = await Lab.AskAsync(agent, PduType.SetRequest, [new Varbind(Oid.Parse("1.3.6.1.2.1.74.1.1.1.0"), SnmpValue.Integer(9))], Lab.Writer);
        Pdu three = await Lab.AskAsync(agent, PduType.SetRequest, [new Varbind(Oid.Parse($"1.3.6.1.2.1.74.1.3.2.1.4.{session.Connection}.{session.Id}"), SnmpValue.Integer(3))], Lab.Writer);

        Assert.Equal(SnmpErrorStatus.NotWritable, timeout.Status);
        Assert.Equal(SnmpErrorStatus.WrongValue, three.Status);
        Assert.Single(lab.Master.Sessions);
    }

    [Fact]
    public async Task A_register_the_master_refuses_is_answered_and_logged()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer first = await lab.PeerAsync(), second = await lab.PeerAsync();
        await first.RegisterAsync("1.3.6.1.4.1.99999");

        AgentXResponse duplicate = await second.RegisterAsync("1.3.6.1.4.1.99999");

        Assert.Equal((ushort)AgentXError.DuplicateRegistration, duplicate.Error);
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1805 && record.Message.Contains("duplicateRegistration", StringComparison.Ordinal));
        Assert.Single(lab.Master.Registrations);
    }

    [Fact]
    public async Task Index_allocation_answers_with_the_values_allocated()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync();

        AgentXResponse allocated = await peer.AskAsync(new AgentXVarbinds(peer.Header(AgentXPduType.IndexAllocate, AgentXFlags.NetworkByteOrder | AgentXFlags.NewIndex),
            [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.2.1.1"), SnmpValue.Integer(0))]));

        Assert.True(allocated.Succeeded);
        Assert.Equal(SnmpValue.Integer(1), Assert.Single(allocated.Varbinds).Value);
    }

    [Fact]
    public async Task A_pdu_on_a_session_that_is_not_open_is_notOpen()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync(open: false);

        AgentXResponse ping = await peer.AskAsync(new AgentXBare(new AgentXHeader(AgentXPduType.Ping, AgentXFlags.NetworkByteOrder, 77, 0, peer.Connection.NextPacketId())));

        Assert.Equal((ushort)AgentXError.NotOpen, ping.Error);
    }

    [Fact]
    public async Task A_request_pdu_sent_to_the_master_is_the_wrong_way_round()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync();

        AgentXResponse answer = await peer.AskAsync(new AgentXGet(peer.Header(AgentXPduType.Get), [new AgentXSearchRange(Oid.Parse("1.3.6.1.2.1.1.5.0"), false, default)]));

        Assert.Equal((ushort)AgentXError.ProcessingError, answer.Error);
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1816);
    }

    [Fact]
    public async Task An_unparsable_payload_is_answered_parseError_and_an_unframeable_header_ends_the_connection()
    {
        await using Lab lab = await Lab.StartAsync();
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync((System.Net.EndPoint)lab.Master.Endpoints[0]);

        // An Open whose description claims more octets than the payload has.
        byte[] open = AgentXCodec.Encode(new AgentXOpen(new AgentXHeader(AgentXPduType.Open, AgentXFlags.NetworkByteOrder, 0, 0, 9), 0, default, "x"));
        open[AgentXHeader.Size + 11] = 200;
        await socket.SendAsync(open);
        byte[] reply = new byte[64];
        int read = await socket.ReceiveAsync(reply);
        Assert.True(AgentXCodec.TryReadHeader(reply, out AgentXHeader header, out int length, out _));
        var response = Assert.IsType<AgentXResponse>(AgentXCodec.Decode(header, reply.AsSpan(AgentXHeader.Size, length)));
        Assert.Equal(((ushort)AgentXError.ParseError, 9u), (response.Error, response.Header.PacketId));
        Assert.True(read >= AgentXHeader.Size);
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1807);

        byte[] version2 = AgentXCodec.Encode(new AgentXBare(new AgentXHeader(AgentXPduType.Ping, AgentXFlags.NetworkByteOrder, 0, 0, 1)));
        version2[0] = 2;
        await socket.SendAsync(version2);
        Assert.Equal(0, await socket.ReceiveAsync(reply));                                  // closed: nothing after it can be framed
        Assert.True(await Eventually.TrueAsync(() => lab.Log.GetSnapshot().Any(record => record.Id.Id == 1808)));
    }

    // ── what one peer may take (AgentX authenticates no one, RFC 2741 §9) ───────────────────────────────────────────

    [Fact]
    public async Task The_connection_past_the_most_the_master_holds_is_closed_as_it_arrives()
    {
        await using Lab lab = await Lab.StartAsync(configure: options => options.MaxConnections = 1);
        RawPeer held = await lab.PeerAsync();
        using var past = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await past.ConnectAsync((System.Net.EndPoint)lab.Master.Endpoints[0]);

        Assert.Equal(0, await past.ReceiveAsync(new byte[16]).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1819 && record.Message.Contains("MaxConnections", StringComparison.Ordinal));
        Assert.True((await held.RegisterAsync("1.3.6.1.4.1.99999")).Succeeded);            // the one it holds is served as before
    }

    [Fact]
    public async Task A_connection_that_opens_no_session_is_closed_and_one_that_did_is_kept()
    {
        await using Lab lab = await Lab.StartAsync(configure: options => options.OpenTimeout = TimeSpan.FromMilliseconds(300));
        RawPeer opened = await lab.PeerAsync();
        using var silent = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await silent.ConnectAsync((System.Net.EndPoint)lab.Master.Endpoints[0]);

        Assert.Equal(0, await silent.ReceiveAsync(new byte[16]).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1819 && record.Message.Contains("opened no session", StringComparison.Ordinal));
        Assert.True((await opened.RegisterAsync("1.3.6.1.4.1.99999")).Succeeded);
        Assert.Single(lab.Master.Sessions);
    }

    [Fact]
    public async Task One_connection_opens_only_so_many_sessions_and_a_session_registers_only_so_much()
    {
        await using Lab lab = await Lab.StartAsync(configure: options =>
        {
            options.MaxSessionsPerConnection = 2;
            options.MaxRegistrationsPerSession = 1;
        });
        RawPeer peer = await lab.PeerAsync();
        Assert.True((await peer.RegisterAsync("1.3.6.1.4.1.99999.1")).Succeeded);

        AgentXResponse second = await peer.RegisterAsync("1.3.6.1.4.1.99999.2");
        Assert.True((await peer.OpenAsync()).Succeeded);
        AgentXResponse third = await peer.OpenAsync();

        Assert.Equal((ushort)AgentXError.RequestDenied, second.Error);
        Assert.Equal((ushort)AgentXError.OpenFailed, third.Error);
        Assert.Equal(2, lab.Master.Sessions.Count);
        Assert.Single(lab.Master.Registrations);
        Assert.Contains(lab.Log.GetSnapshot(), record => record.Id.Id == 1819 && record.Message.Contains("openFailed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_description_longer_than_a_DisplayString_is_parseError_and_opens_nothing()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync(open: false);

        AgentXResponse within = await peer.OpenAsync(description: new string('d', AgentXCodec.MaxDescription));
        AgentXResponse over = await peer.OpenAsync(description: new string('d', AgentXCodec.MaxDescription + 1));

        Assert.True(within.Succeeded);
        Assert.Equal((ushort)AgentXError.ParseError, over.Error);
        Assert.Single(lab.Master.Sessions);
    }

    [Theory]
    [InlineData("tcp:0.0.0.0:0")]
    [InlineData("tcp:[::]:0")]
    [InlineData("tcp:192.0.2.1:705")]
    [InlineData("tcp:agentx.example:705")]
    public async Task A_master_refuses_to_listen_beyond_the_host_before_binding(string address)
    {
        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { address } });

        FormatException refused = await Assert.ThrowsAsync<FormatException>(() => master.StartAsync(CancellationToken.None));

        Assert.Contains("only on a Unix socket or loopback", refused.Message, StringComparison.Ordinal);
        Assert.Empty(master.Endpoints);
    }

    [Fact]
    public async Task A_unix_socket_left_by_a_master_that_died_is_replaced_and_a_live_one_is_not()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix-domain stream sockets are the Unix transport (RFC 2741 §8.2); Windows' are exercised by the TCP tests");
        if (OperatingSystem.IsWindows()) return;
        // A Unix socket's path is short (104 octets on macOS), and the temporary directory there is long already.
        string path = Path.Combine(Path.GetTempPath(), $"fx-{Guid.NewGuid():N}"[..11], "master");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "stale");                                       // a file no master answers on
        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { $"unix:{path}" } });
        using var second = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { path } });
        try
        {
            await master.StartAsync(CancellationToken.None);
            IOException taken = await Assert.ThrowsAsync<IOException>(() => second.StartAsync(CancellationToken.None));
            Assert.Contains("already listening", taken.Message, StringComparison.Ordinal);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite, File.GetUnixFileMode(path));

            SnmpAgentXSubagent subagent = new("unix", new SnmpAgent(Enterprise()), new SnmpAgentXSubagentOptions { Master = path, Subtrees = { "1.3.6.1.4.1.99999" } });
            await subagent.StartAsync(CancellationToken.None);
            Assert.True(await Eventually.TrueAsync(() => master.Registrations.Count == 1));
            await subagent.StopAsync(CancellationToken.None);
            subagent.Dispose();
        }
        finally
        {
            await master.StopAsync(CancellationToken.None);
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task Notify_echoes_the_original_bindings_and_preserves_context()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync();
        await using IAsyncEnumerator<SnmpNotification> notifications = lab.Master.ReadNotificationsAsync().GetAsyncEnumerator();
        ValueTask<bool> next = notifications.MoveNextAsync();
        Varbind[] bindings = [new(SnmpAgentXMaster.SnmpTrapOid0, SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.99999.0.1")))];
        AgentXResponse answer = await peer.AskAsync(new AgentXVarbinds(peer.Header(AgentXPduType.Notify), bindings) { Context = "lab" });
        Assert.Equal(bindings, answer.Varbinds);
        Assert.True(await next.AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal("lab", notifications.Current.ContextName);
    }

    [Fact]
    public async Task Advertised_rows_coexist_with_local_rows_and_last_change_outlives_the_last_advertisement()
    {
        await using Lab lab = await Lab.StartAsync();
        RawPeer peer = await lab.PeerAsync();
        const string local = "1.3.6.1.2.1.1.9.1.3.1";
        ISnmpAgent agent = lab.Master.Extend(new SnmpAgent(Lab.Values((local, Lab.Text("local")))));
        Oid id = Oid.Parse("1.3.6.1.4.1.99999.10");
        Assert.True((await peer.AskAsync(new AgentXAgentCaps(peer.Header(AgentXPduType.AddAgentCaps), id, "remote"))).Succeeded);
        List<Varbind> both = await Lab.WalkAsync(agent, "1.3.6.1.2.1.1.8");
        Assert.Contains(both, item => item.Oid == Oid.Parse(local) && item.Value == Lab.Text("local"));
        Assert.Contains(both, item => item.Value == Lab.Text("remote"));
        Assert.True((await peer.AskAsync(new AgentXAgentCaps(peer.Header(AgentXPduType.RemoveAgentCaps), id, null))).Succeeded);
        List<Varbind> remaining = await Lab.WalkAsync(agent, "1.3.6.1.2.1.1.8");
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.8.0"), remaining[0].Oid);
        Assert.Contains(remaining, item => item.Oid == Oid.Parse(local));
        Assert.DoesNotContain(remaining, item => item.Value == Lab.Text("remote"));
    }

    [Fact]
    public async Task The_master_refreshes_its_default_timeout_when_the_configuration_changes()
    {
        await using Lab lab = await Lab.StartAsync(TimeSpan.FromSeconds(5));
        ISnmpAgent agent = lab.Master.Extend(Served());
        Oid timeout = Oid.Parse("1.3.6.1.2.1.74.1.1.1.0");
        async Task<SnmpValue> ReadAsync()
        {
            Pdu reply = await Lab.AskAsync(agent, PduType.GetRequest, [new Varbind(timeout, SnmpValue.Null)], Lab.Writer);
            return Assert.Single(reply.Varbinds).Value;
        }
        Assert.Equal(SnmpValue.Integer(5), await ReadAsync());
        Assert.True(lab.Master.Follow(new SnmpAgentXMasterOptions
        {
            Listen = { "tcp:127.0.0.1:0" },
            Timeout = TimeSpan.FromSeconds(11),
        }));
        Assert.Equal(SnmpValue.Integer(11), await ReadAsync());
    }
}
