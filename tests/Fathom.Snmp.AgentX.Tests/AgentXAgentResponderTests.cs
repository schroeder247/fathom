// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.AgentX.Tests;

[Trait("Regression", "Standards")]
public sealed class AgentXAgentResponderTests
{
    private static readonly Oid Name = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid Location = Oid.Parse("1.3.6.1.2.1.1.6.0");
    private static readonly Oid Serial = Oid.Parse("1.3.6.1.6.3.1.1.6.1.0");
    private static readonly Oid Entry = Oid.Parse("1.3.6.1.6.3.12.1.2.1");
    private static readonly Oid Lab = Oid.Parse("108.97.98"); // IMPLIED snmpTargetAddrName, RFC 3413
    private static readonly Oid Status = Entry.Append(9).Concat(Lab);
    private static readonly SnmpRequestContext Writer = new() { SecurityModel = 2, SecurityName = "lab" };

    private static Varbind Number(Oid oid, int value) => new(oid, SnmpValue.Integer(value));
    private static Varbind Text(Oid oid, string value) => new(oid, SnmpValue.OctetString(value));

    private static SnmpAgent Agent() => new(SnmpVariableSet.From(
        [Text(Name, "old"), Text(Location, "west"), Number(Serial, 5)], SnmpMib.Default), writeCommunity: "lab");

    private static SnmpMessage Set(params Varbind[] writes) => new()
    {
        Version = SnmpVersion.V2c,
        Community = "lab",
        Pdu = new Pdu { Type = PduType.SetRequest, RequestId = 12, Varbinds = writes },
    };

    private static async Task<Pdu> ReplyAsync(SnmpAgent agent, SnmpMessage message)
    {
        SnmpMessage? reply = await agent.HandleAsync(message, Writer, TestContext.Current.CancellationToken);
        Assert.NotNull(reply);
        return reply.Pdu;
    }

    [Fact]
    public async Task AgentX_test_does_not_publish_a_change_before_commitAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Text(Name, "new"));
        var request = new AgentXRequest(1, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        AgentXAnswer? answer = await responder.TestSetAsync(request, message.Pdu.Varbinds, stop);
        Assert.True(answer?.Succeeded);
        string during = agent.Values[Name].As<string>();
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal("old", agent.Values[Name].As<string>());
        Assert.Equal("old", during);
    }

    [Fact]
    public async Task AgentX_abandoned_test_does_not_consume_a_serial_numberAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5));
        var request = new AgentXRequest(2, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        AgentXAnswer? answer = await responder.TestSetAsync(request, message.Pdu.Varbinds, stop);
        Assert.True(answer?.Succeeded);
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal(5, agent.Values[Serial].As<int>());
    }

    [Fact]
    public async Task AgentX_undo_restores_the_serial_and_removes_a_created_rowAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5), Number(Status, 5));
        var request = new AgentXRequest(3, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.False(agent.Values.ContainsKey(Status));
        Assert.True((await responder.CommitSetAsync(request, stop)).Succeeded);
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal(3, agent.Values[Status].As<int>());
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Text(Location, "east")))).Status);
        Assert.True((await responder.UndoSetAsync(request, stop)).Succeeded);
        Assert.False(agent.Values.ContainsKey(Status));
        Assert.Equal(5, agent.Values[Serial].As<int>());
        Assert.Equal("east", agent.Values[Location].As<string>());
    }

    [Fact]
    public async Task AgentX_stale_commit_cannot_replace_a_later_writeAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5), Text(Name, "pending"));
        var request = new AgentXRequest(4, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Number(Serial, 5), Text(Name, "accepted")))).Status);
        Assert.Equal(SnmpErrorStatus.CommitFailed, (await responder.CommitSetAsync(request, stop)).Status);
        Assert.True((await responder.UndoSetAsync(request, stop)).Succeeded);
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal("accepted", agent.Values[Name].As<string>());
    }

    [Fact]
    public async Task AgentX_commit_survives_updates_to_other_objects_and_undo_keeps_themAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5), Text(Name, "new"), Number(Status, 5));
        var request = new AgentXRequest(5, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Text(Location, "east")))).Status);
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Text(Name, "old")))).Status);   // refreshed, not changed

        Assert.True((await responder.CommitSetAsync(request, stop)).Succeeded);
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal("new", agent.Values[Name].As<string>());
        Assert.Equal(3, agent.Values[Status].As<int>());
        Assert.Equal("east", agent.Values[Location].As<string>());

        Assert.True((await responder.UndoSetAsync(request, stop)).Succeeded);
        Assert.Equal(5, agent.Values[Serial].As<int>());
        Assert.Equal("old", agent.Values[Name].As<string>());
        Assert.False(agent.Values.ContainsKey(Status));
        Assert.Equal("east", agent.Values[Location].As<string>());
    }

    [Fact]
    public async Task AgentX_commit_fails_when_the_row_it_was_judged_by_is_goneAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        CancellationToken stop = TestContext.Current.CancellationToken;
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Number(Status, 5)))).Status);
        Oid timeout = Entry.Append(4).Concat(Lab);
        SnmpMessage message = Set(Number(timeout, 100));
        var request = new AgentXRequest(6, "", message, Writer, TimeSpan.FromSeconds(5));
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Number(Status, 6)))).Status);   // destroy

        Assert.Equal(SnmpErrorStatus.CommitFailed, (await responder.CommitSetAsync(request, stop)).Status);
        Assert.False(agent.Values.ContainsKey(timeout));
    }

    private sealed class CustomAgent(bool stages) : ISnmpStagingAgent
    {
        public bool CanStage => stages;
        public int Published { get; private set; }
        public int Released { get; private set; }

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            if (!stages || context.PrepareSet is not { } stage)
                throw new InvalidOperationException("A non-staging adapter cannot be used for a test write.");
            stage(new Pending(this));
            return ValueTask.FromResult<SnmpMessage?>(request with { Pdu = request.Pdu with { Type = PduType.Response } });
        }

        private sealed class Pending(CustomAgent agent) : ISnmpSetTransaction
        {
            private bool _released;

            public ValueTask<bool> CommitAsync(CancellationToken cancellationToken = default)
            {
                ObjectDisposedException.ThrowIf(_released, this);
                agent.Published++;
                return ValueTask.FromResult(true);
            }

            public ValueTask<bool> UndoAsync(CancellationToken cancellationToken = default)
            {
                agent.Published = 0;
                return ValueTask.FromResult(true);
            }

            public ValueTask DisposeAsync()
            {
                ObjectDisposedException.ThrowIf(_released, this);
                _released = true;
                agent.Released++;
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task An_unsupported_agent_refuses_TestSet_without_a_writeAsync()
    {
        SnmpMessage message = Set(Text(Name, "new"));
        var request = new AgentXRequest(7, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        var unsupported = new AgentXAgentResponder(new CustomAgent(false));
        Assert.Equal(SnmpErrorStatus.NotWritable, (await unsupported.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Status);
    }

    [Fact]
    public async Task Cleanup_releases_the_committed_change_even_if_repeatedAsync()
    {
        SnmpMessage message = Set(Text(Name, "new"));
        var request = new AgentXRequest(7, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        var agent = new CustomAgent(true);
        var responder = new AgentXAgentResponder(new SnmpSecurityFloor(agent, SnmpSecurityLevel.NoAuthNoPriv));
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.Equal(0, agent.Published);
        Assert.True((await responder.CommitSetAsync(request, stop)).Succeeded);
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal(1, agent.Published);
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal(1, agent.Released);
    }

    [Fact]
    public async Task A_duplicate_transaction_releases_only_the_rejected_changeAsync()
    {
        SnmpMessage message = Set(Text(Name, "new"));
        var request = new AgentXRequest(8, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        var agent = new CustomAgent(true);
        var responder = new AgentXAgentResponder(agent);
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);

        AgentXAnswer? duplicate = await responder.TestSetAsync(request, message.Pdu.Varbinds, stop);

        Assert.Equal(SnmpErrorStatus.ResourceUnavailable, duplicate?.Status);
        Assert.Equal(1, agent.Released);
        Assert.True((await responder.CommitSetAsync(request, stop)).Succeeded);
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal(1, agent.Published);
        Assert.Equal(2, agent.Released);
    }

    [Fact]
    public async Task Ending_the_session_discards_an_uncommitted_writeAsync()
    {
        SnmpMessage message = Set(Text(Name, "new"));
        var request = new AgentXRequest(9, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        var agent = new CustomAgent(true);
        var responder = new AgentXAgentResponder(agent);
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);

        await responder.EndSessionAsync();

        Assert.Equal(1, agent.Released);
        Assert.Equal(SnmpErrorStatus.CommitFailed, (await responder.CommitSetAsync(request, stop)).Status);
        Assert.Equal(0, agent.Published);
    }

    [Fact]
    public async Task Undo_after_a_conflicting_write_restores_neither_bindingAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5), Text(Name, "first"));
        var request = new AgentXRequest(10, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.True((await responder.CommitSetAsync(request, stop)).Succeeded);
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Text(Name, "second")))).Status);

        AgentXAnswer result = await responder.UndoSetAsync(request, stop);

        Assert.Equal((SnmpErrorStatus.UndoFailed, 0), (result.Status, result.Index));
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal("second", agent.Values[Name].As<string>());
    }

    [Fact]
    public async Task Bulk_past_the_last_object_returns_one_terminal_row_unless_zero_were_requestedAsync()
    {
        var responder = new AgentXAgentResponder(Agent());
        SnmpMessage message = Set();
        var request = new AgentXRequest(11, "", message with { Pdu = message.Pdu with { Type = PduType.GetBulkRequest } }, Writer, TimeSpan.FromSeconds(5));
        AgentXSearchRange[] ranges = [new(Oid.Parse("2.99"), false, default)];
        CancellationToken stop = TestContext.Current.CancellationToken;
        AgentXAnswer? none = await responder.GetBulkAsync(request, 0, 0, ranges, stop);
        AgentXAnswer? terminal = await responder.GetBulkAsync(request, 0, 3, ranges, stop);
        Assert.Empty(none!.Value.Varbinds);
        Varbind last = Assert.Single(terminal!.Value.Varbinds);
        Assert.Equal((ranges[0].Start, SmiType.EndOfMibView), (last.Oid, last.Value.Type));
    }
}
