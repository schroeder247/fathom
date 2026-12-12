// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Testing.Tests;

/// <summary>
/// A fake agent is a real agent a test controls: served on a real socket, it answers as the agent it wraps, records
/// what it was asked, and stays silent or answers late when the test says. Every fact here crosses the codec and the
/// exchange, so what a test of the caller sees is what production sees.
/// </summary>
public sealed class FakeSnmpAgentTests
{
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid SysLocation = Oid.Parse("1.3.6.1.2.1.1.6.0");

    private static SnmpVariableSet Values(string name) => SnmpVariableSet.From(
        [new Varbind(SysName, SnmpValue.OctetString(name)), new Varbind(SysLocation, SnmpValue.OctetString("rack 4"))], SnmpMib.Default);

    private static ISnmpChannel Channel(FathomContext context, ISnmpListener device, int retries = 0)
        => context.Channels.Create(device.Target with { Timeout = TimeSpan.FromMilliseconds(300), Retries = retries });

    [Fact]
    public async Task A_fake_agent_answers_as_the_agent_it_wraps()
    {
        var fake = new FakeSnmpAgent(Values("fixture-1"));
        await using ISnmpListener device = fake.Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration());

        SnmpVariableSet read = await Channel(context, device).ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("fixture-1", read.Get<string>("sysName"));
    }

    [Fact]
    public async Task It_records_every_request_in_order()
    {
        var fake = new FakeSnmpAgent(new SnmpAgent(Values("fixture-1"), community: "public"));
        await using ISnmpListener device = fake.Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration());
        ISnmpChannel channel = Channel(context, device);

        await channel.ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken);
        await channel.ReadAsync(["sysLocation"], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Collection(fake.Requests,
            first => Assert.Equal(SysName, Assert.Single(first.Pdu.Varbinds).Oid),
            second => Assert.Equal(SysLocation, Assert.Single(second.Pdu.Varbinds).Oid));
        Assert.All(fake.Requests, request => Assert.Equal("public", request.Community));
    }

    [Fact]
    public async Task A_silent_agent_is_a_target_that_does_not_answer()
    {
        var fake = new FakeSnmpAgent(Values("fixture-1")) { Silent = true };
        await using ISnmpListener device = fake.Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration());

        await Assert.ThrowsAsync<SnmpUnreachableException>(
            async () => await Channel(context, device).ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken));

        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task Silence_ends_when_the_test_says()
    {
        var fake = new FakeSnmpAgent(Values("fixture-1")) { Silent = true };
        await using ISnmpListener device = fake.Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration());
        ISnmpChannel channel = Channel(context, device);
        await Assert.ThrowsAsync<SnmpUnreachableException>(
            async () => await channel.ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken));

        fake.Silent = false;
        SnmpVariableSet read = await channel.ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("fixture-1", read.Get<string>("sysName"));
    }

    /// <summary>The fact a flaky target is for: the first two attempts go unanswered and the retransmit, the same request again, is answered.</summary>
    [Fact]
    public async Task Declining_the_next_requests_is_answered_by_a_retransmit()
    {
        var fake = new FakeSnmpAgent(Values("fixture-1"));
        fake.Decline(2);
        await using ISnmpListener device = fake.Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration());

        SnmpVariableSet read = await Channel(context, device, retries: 2).ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("fixture-1", read.Get<string>("sysName"));
        Assert.Equal(3, fake.Requests.Count);
        Assert.Single(fake.Requests.Select(request => request.Pdu.RequestId).Distinct());
    }

    [Fact]
    public async Task Latency_answers_late_on_the_given_clock()
    {
        var clock = new FakeTimeProvider();
        var fake = new FakeSnmpAgent(new SnmpAgent(Values("fixture-1")), clock) { Latency = TimeSpan.FromSeconds(5) };
        var request = new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 7, Varbinds = [new Varbind(SysName, SnmpValue.Null)] },
        };

        ValueTask<SnmpMessage?> answer = fake.HandleAsync(request, new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" }, TestContext.Current.CancellationToken);
        Assert.False(answer.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(5));
        SnmpMessage? reply = await answer;

        Assert.Equal("fixture-1", Assert.Single(reply!.Pdu.Varbinds).Value.As<string>());
    }

    [Fact]
    public void Its_arguments_are_checked()
    {
        Assert.Throws<ArgumentNullException>(() => new FakeSnmpAgent((ISnmpAgent)null!));
        Assert.Throws<ArgumentNullException>(() => new FakeSnmpAgent((SnmpVariableSet)null!));
        Assert.Throws<ArgumentNullException>(() => new FakeSnmpAgent(new SnmpAgent(Values("x")), null!));
        var fake = new FakeSnmpAgent(Values("x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => fake.Decline(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => fake.Latency = TimeSpan.FromSeconds(-1));
    }

    [Fact]
    public async Task A_request_it_declines_is_recorded_too()
    {
        var fake = new FakeSnmpAgent(Values("fixture-1"));
        fake.Decline(1);
        var request = new SnmpMessage { Version = SnmpVersion.V2c, Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [new Varbind(SysName, SnmpValue.Null)] } };
        var context = new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" };

        SnmpMessage? declined = await fake.HandleAsync(request, context, TestContext.Current.CancellationToken);
        SnmpMessage? answered = await fake.HandleAsync(request, context, TestContext.Current.CancellationToken);

        Assert.Null(declined);
        Assert.NotNull(answered);
        Assert.Equal(2, fake.Requests.Count);
    }

    /// <summary>Requests is a snapshot: a request recorded after it was read does not change what the test already holds.</summary>
    [Fact]
    public async Task Requests_is_a_snapshot()
    {
        var fake = new FakeSnmpAgent(Values("fixture-1"));
        var request = new SnmpMessage { Version = SnmpVersion.V2c, Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [new Varbind(SysName, SnmpValue.Null)] } };
        var context = new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" };
        await fake.HandleAsync(request, context, TestContext.Current.CancellationToken);

        IReadOnlyList<SnmpMessage> before = fake.Requests;
        await fake.HandleAsync(request, context, TestContext.Current.CancellationToken);

        Assert.Single(before);
        Assert.Equal(2, fake.Requests.Count);
    }
}
