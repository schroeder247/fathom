// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Rows are made and unmade by their RowStatus</b> (RFC 2579 §2.6), judged with the rest of the SET in
/// phase 1 (RFC 3416 §4.2.5) — over <c>snmpTargetAddrTable</c>, whose entry carries a <c>RowStatus</c> and a
/// <c>StorageType</c> column, and <c>snmpSetSerialNo</c>, the standard <c>TestAndIncr</c>.
/// </summary>
public sealed class AgentRowStatusTests
{
    private static readonly SnmpRequestContext Writer = new() { SecurityModel = 2, SecurityName = "private" };

    // snmpTargetAddrEntry's columns, and the row named "lab" (an IMPLIED SnmpAdminString index).
    private static readonly Oid Entry = Oid.Parse("1.3.6.1.6.3.12.1.2.1");
    private static readonly Oid Lab = Oid.Parse("108.97.98");
    private static readonly Varbind Domain = new(Entry.Append(2).Concat(Lab), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.6.1.1")));
    private static readonly Varbind Parameters = new(Entry.Append(7).Concat(Lab), SnmpValue.OctetString("lab"));
    private static readonly Oid Address = Entry.Append(3).Concat(Lab);
    private static readonly Oid Retries = Entry.Append(5).Concat(Lab);
    private static readonly Oid Storage = Entry.Append(8).Concat(Lab);
    private static readonly Oid Status = Entry.Append(9).Concat(Lab);
    private static readonly Oid SerialNo = Oid.Parse("1.3.6.1.6.3.1.1.6.1.0");
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");

    private static SnmpAgent Agent(params Varbind[] held)
        => new(SnmpVariableSet.From([new Varbind(SysName, SnmpValue.OctetString("core-1"u8.ToArray())), .. held], SnmpMib.Default), writeCommunity: "private");

    private static SnmpAgent WithLab(long status = 1, long storage = 2) => Agent(
        Domain, Parameters, new Varbind(Address, SnmpValue.OctetString([10, 0, 0, 1, 0, 162])),
        Write(Retries, 3), new Varbind(Storage, SnmpValue.Integer(storage)),
        new Varbind(Status, SnmpValue.Integer(status)));

    private static async Task<Pdu> SetAsync(SnmpAgent agent, params Varbind[] writes)
    {
        SnmpMessage? reply = await agent.HandleAsync(
            new SnmpMessage { Version = SnmpVersion.V2c, Community = "private", Pdu = new Pdu { Type = PduType.SetRequest, RequestId = 9, Varbinds = writes } },
            Writer, TestContext.Current.CancellationToken);
        Assert.NotNull(reply);
        return reply!.Pdu;
    }

    private static Varbind Write(Oid oid, long value) => new(oid, SnmpValue.Integer(value));

    /// <summary><c>createAndGo</c> makes the row with the columns the same SET carries, and it reads back <c>active</c>.</summary>
    [Fact]
    public async Task CreateAndGo_makes_the_row_active_with_its_columns()
    {
        SnmpAgent agent = Agent();

        Pdu reply = await SetAsync(agent, Domain, new Varbind(Address, SnmpValue.OctetString([10, 0, 0, 2, 0, 162])), Write(Status, 4), Parameters);

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(1, agent.Values[Status].As<long>());
        Assert.True(agent.Values.ContainsKey(Address));
    }

    /// <summary><c>createAndWait</c> makes the row and leaves it <c>notReady</c> until the last required column arrives.</summary>
    [Fact]
    public async Task CreateAndWait_becomes_notInService_when_complete()
    {
        SnmpAgent agent = Agent();

        Pdu reply = await SetAsync(agent, Write(Status, 5));

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(3, agent.Values[Status].As<long>());
        Assert.Equal(SnmpErrorStatus.InconsistentValue, (await SetAsync(agent, Write(Status, 1))).Status);
        Assert.Equal(SnmpErrorStatus.NoError, (await SetAsync(agent, Domain, Parameters,
            new Varbind(Address, SnmpValue.OctetString([10, 0, 0, 2, 0, 162])))).Status);
        Assert.Equal(2, agent.Values[Status].As<long>());
    }

    /// <summary>A row is created once: creating it again is <c>inconsistentValue</c>, naming the status binding.</summary>
    [Fact]
    public async Task Creating_a_row_that_exists_is_inconsistentValue()
    {
        SnmpAgent agent = WithLab();

        Pdu reply = await SetAsync(agent, Write(Storage, 3), Write(Status, 4));

        Assert.Equal(SnmpErrorStatus.InconsistentValue, reply.Status);
        Assert.Equal(2, reply.ErrorIndex);
        Assert.Equal(2, agent.Values[Storage].As<long>());              // nothing of the SET was applied
    }

    /// <summary>Activating a row that does not exist is <c>inconsistentValue</c>, and nothing is made.</summary>
    [Fact]
    public async Task Activating_a_row_that_does_not_exist_is_inconsistentValue()
    {
        SnmpAgent agent = Agent();

        Pdu reply = await SetAsync(agent, Write(Status, 1));

        Assert.Equal(SnmpErrorStatus.InconsistentValue, reply.Status);
        Assert.False(agent.Values.ContainsKey(Status));
    }

    /// <summary><c>destroy</c> removes every instance of the row, and a walk no longer finds it.</summary>
    [Fact]
    public async Task Destroy_removes_every_instance_of_the_row()
    {
        SnmpAgent agent = WithLab();

        Pdu reply = await SetAsync(agent, Write(Status, 6));

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.DoesNotContain(agent.Values.Keys, oid => oid.StartsWith(Entry));
        Assert.True(agent.Values.ContainsKey(SysName));
    }

    /// <summary>Destroying a row that does not exist succeeds and writes nothing, the other columns of the SET included.</summary>
    [Fact]
    public async Task Destroying_a_row_that_does_not_exist_succeeds_and_writes_nothing()
    {
        SnmpAgent agent = Agent();

        Pdu reply = await SetAsync(agent, Write(Storage, 2), Write(Status, 6));

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.DoesNotContain(agent.Values.Keys, oid => oid.StartsWith(Entry));
    }

    /// <summary>A column of a row that does not exist, with nothing in the SET to create it, is <c>inconsistentName</c>.</summary>
    [Fact]
    public async Task A_column_of_a_row_that_does_not_exist_is_inconsistentName()
    {
        SnmpAgent agent = Agent();

        Pdu reply = await SetAsync(agent, Write(Storage, 3));

        Assert.Equal(SnmpErrorStatus.InconsistentName, reply.Status);
        Assert.Equal(1, reply.ErrorIndex);
        Assert.False(agent.Values.ContainsKey(Storage));
    }

    /// <summary><c>notReady</c> is the agent's word for a row it cannot activate; a manager writing it is <c>wrongValue</c>.</summary>
    [Fact]
    public async Task Writing_notReady_is_wrongValue()
    {
        SnmpAgent agent = WithLab();

        Pdu reply = await SetAsync(agent, Write(Status, 3));

        Assert.Equal(SnmpErrorStatus.WrongValue, reply.Status);
        Assert.Equal(1, agent.Values[Status].As<long>());
    }

    /// <summary>An existing row's columns are written as any object is, and its status moves between active and notInService.</summary>
    [Fact]
    public async Task An_existing_row_is_written_and_taken_out_of_service()
    {
        SnmpAgent agent = WithLab();

        Pdu reply = await SetAsync(agent, Write(Storage, 3), Write(Status, 2));

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(3, agent.Values[Storage].As<long>());
        Assert.Equal(2, agent.Values[Status].As<long>());
    }

    /// <summary>A new instance is held to the type its column declares: the row is not made.</summary>
    [Fact]
    public async Task A_new_instance_of_another_type_than_its_column_is_wrongType()
    {
        SnmpAgent agent = Agent();

        Pdu reply = await SetAsync(agent, Write(Address, 7), Write(Status, 4));

        Assert.Equal(SnmpErrorStatus.WrongType, reply.Status);
        Assert.Equal(1, reply.ErrorIndex);
        Assert.False(agent.Values.ContainsKey(Status));
    }

    /// <summary>A <c>permanent</c> row may be changed but not destroyed (RFC 2579 StorageType).</summary>
    [Fact]
    public async Task A_permanent_row_is_not_destroyed()
    {
        SnmpAgent agent = WithLab(storage: 4);

        Pdu reply = await SetAsync(agent, Write(Status, 6));

        Assert.Equal(SnmpErrorStatus.InconsistentValue, reply.Status);
        Assert.True(agent.Values.ContainsKey(Status));
    }

    /// <summary>A <c>readOnly</c> row may be neither changed nor destroyed (RFC 2579 StorageType).</summary>
    [Fact]
    public async Task A_readOnly_row_is_not_written()
    {
        SnmpAgent agent = WithLab(storage: 5);

        Pdu reply = await SetAsync(agent, new Varbind(Address, SnmpValue.OctetString([10, 0, 0, 9, 0, 162])));

        Assert.Equal(SnmpErrorStatus.NotWritable, reply.Status);
        Assert.Equal(new byte[] { 10, 0, 0, 1, 0, 162 }, agent.Values[Address].As<byte[]>());
    }

    /// <summary>
    /// A <c>TestAndIncr</c> is written with the value last read and then holds one more; a stale value is
    /// <c>inconsistentValue</c> — the advisory lock RFC 2579 describes, used by managers sharing an agent.
    /// </summary>
    [Trait("Regression", "Standards")]
    [Fact]
    public async Task TestAndIncr_takes_the_current_value_and_moves_on()
    {
        SnmpAgent agent = Agent(Write(SerialNo, 5));

        Pdu first = await SetAsync(agent, Write(SerialNo, 5));
        Pdu stale = await SetAsync(agent, Write(SerialNo, 5));

        Assert.Equal(SnmpErrorStatus.NoError, first.Status);
        Assert.Equal(5, Assert.Single(first.Varbinds).Value.As<long>());   // the answer echoes what was asked
        Assert.Equal(SnmpErrorStatus.InconsistentValue, stale.Status);
        Assert.Equal(6, agent.Values[SerialNo].As<long>());
    }

    /// <summary>A <c>TestAndIncr</c> at its maximum wraps to zero.</summary>
    [Fact]
    public async Task TestAndIncr_wraps_at_its_maximum()
    {
        SnmpAgent agent = Agent(Write(SerialNo, int.MaxValue));

        Pdu reply = await SetAsync(agent, Write(SerialNo, int.MaxValue));

        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(0, agent.Values[SerialNo].As<long>());
    }

    [Trait("Regression", "Standards")]
    [Theory]
    [InlineData(-1, SnmpErrorStatus.WrongValue, 3)]
    [InlineData(0, SnmpErrorStatus.NoError, 0)]
    [InlineData(255, SnmpErrorStatus.NoError, 255)]
    [InlineData(256, SnmpErrorStatus.WrongValue, 3)]
    public async Task Target_retries_are_in_the_range_zero_to_255Async(int retries, SnmpErrorStatus status, int stored)
    {
        SnmpAgent agent = WithLab();
        Pdu reply = await SetAsync(agent, Write(Retries, retries));
        Assert.Equal(status, reply.Status);
        Assert.Equal(stored, agent.Values[Retries].As<int>());
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task A_volatile_row_cannot_be_changed_to_permanentAsync()
    {
        SnmpAgent agent = WithLab();
        Pdu reply = await SetAsync(agent, Write(Storage, 4));
        Assert.Equal(SnmpErrorStatus.WrongValue, reply.Status);
        Assert.Equal(2, agent.Values[Storage].As<int>());
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task An_incomplete_target_is_not_readyAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await SetAsync(agent, Write(Status, 5));
        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(3, agent.Values[Status].As<int>());
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task An_incomplete_target_cannot_go_activeAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await SetAsync(agent, Write(Status, 4));
        Assert.Equal(SnmpErrorStatus.InconsistentValue, reply.Status);
        Assert.False(agent.Values.ContainsKey(Status));
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task An_active_target_address_cannot_change_in_placeAsync()
    {
        SnmpAgent agent = WithLab();
        Pdu reply = await SetAsync(agent, new Varbind(Address, SnmpValue.OctetString([10, 0, 0, 1, 0, 163])));
        Assert.Equal(SnmpErrorStatus.InconsistentValue, reply.Status);
        Assert.Equal(SnmpValue.OctetString([10, 0, 0, 1, 0, 162]), agent.Values[Address]);
    }

    [Fact]
    public async Task Duplicate_control_columns_do_not_replace_the_first_validation_or_commit_other_writes()
    {
        SnmpAgent agent = WithLab();
        Pdu status = await SetAsync(agent, Write(Retries, 5), Write(Status, 3), Write(Status, 1));
        Assert.Equal((SnmpErrorStatus.WrongValue, 2), (status.Status, status.ErrorIndex));
        Pdu storage = await SetAsync(agent, Write(Retries, 5), Write(Storage, 2), Write(Storage, 3));
        Assert.Equal((SnmpErrorStatus.InconsistentValue, 3), (storage.Status, storage.ErrorIndex));
        Assert.Equal(3, agent.Values[Retries].As<int>());
        Assert.Equal(2, agent.Values[Storage].As<int>());
    }

    [Fact]
    public async Task Read_only_rows_cannot_be_destroyed()
    {
        SnmpAgent agent = WithLab(storage: 5);
        Pdu reply = await SetAsync(agent, Write(Status, 6));
        Assert.Equal((SnmpErrorStatus.NotWritable, 1), (reply.Status, reply.ErrorIndex));
        Assert.True(agent.Values.ContainsKey(Status));
    }

    [Fact]
    public async Task A_wildcard_tls_row_requires_a_pin_regardless_of_column_order()
    {
        SnmpAgent agent = Agent();
        Oid entry = Oid.Parse("1.3.6.1.2.1.198.2.2.1.9.1");
        Oid status = entry.Append(4).Concat(Lab);
        Pdu reply = await SetAsync(agent, Write(status, 4), new Varbind(entry.Append(2).Concat(Lab), SnmpValue.OctetString("*")));
        Assert.Equal((SnmpErrorStatus.InconsistentValue, 1), (reply.Status, reply.ErrorIndex));
        Assert.False(agent.Values.ContainsKey(status));
    }
}
