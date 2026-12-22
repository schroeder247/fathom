// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Tests;

/// <summary>
/// <b>An agent is a section of a running context.</b> Written in, it serves; changed, it is bound again on its new
/// words; taken out, its socket closes. Its floor (<c>SecurityLevel</c>) refuses what arrives below it, and a
/// recording is something it serves as it is.
/// </summary>
public class AgentFollowingTests
{
    private static readonly SnmpVariableSet System = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "recorded" });

    private static SnmpMessage Get(SnmpVersion version) => new()
    {
        Version = version,
        Community = "public",
        Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 7, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)] },
    };

    [Fact]
    public async Task A_floor_silences_the_community_models_below_it()
    {
        var floor = new SnmpSecurityFloor(new SnmpAgent(System), SnmpSecurityLevel.AuthPriv);
        SnmpMessage? answer = await floor.HandleAsync(Get(SnmpVersion.V2c), new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" }, TestContext.Current.CancellationToken);
        Assert.Null(answer);
    }

    [Fact]
    public async Task A_floor_answers_a_v3_request_below_it_with_authorizationError()
    {
        var floor = new SnmpSecurityFloor(new SnmpAgent(System), SnmpSecurityLevel.AuthPriv);
        SnmpMessage? answer = await floor.HandleAsync(
            Get(SnmpVersion.V3), new SnmpRequestContext { SecurityModel = 3, SecurityName = "operator", SecurityLevel = SnmpSecurityLevel.AuthNoPriv }, TestContext.Current.CancellationToken);
        Assert.Equal(SnmpErrorStatus.AuthorizationError, answer?.Pdu.Status);
    }

    [Fact]
    public async Task A_floor_hands_on_what_arrives_at_or_above_it()
    {
        var floor = new SnmpSecurityFloor(new SnmpAgent(System), SnmpSecurityLevel.AuthNoPriv);
        SnmpMessage? answer = await floor.HandleAsync(
            Get(SnmpVersion.V3), new SnmpRequestContext { SecurityModel = 3, SecurityName = "operator", SecurityLevel = SnmpSecurityLevel.AuthPriv }, TestContext.Current.CancellationToken);
        Assert.Equal(SnmpErrorStatus.NoError, answer?.Pdu.Status);
        Assert.Equal("recorded", answer?.Pdu.Varbinds[0].Value.ToString());
    }

    [Fact]
    public async Task An_agent_written_into_a_running_context_serves_a_recording_and_follows_its_words()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-agent-").FullName;
        try
        {
            string recording = Path.Combine(folder, "core-1.snmprec");
            System.SaveSnmprec(recording);
            await using FathomContext context = FathomContext.From(new FathomConfiguration());
            await context.StartAsync(TestContext.Current.CancellationToken);

            context.Set(new Dictionary<string, object?> { ["Agents:replay:Bind"] = "127.0.0.1:0", ["Agents:replay:Serves"] = recording });
            ISnmpListener first = context.Agents.Create("replay");
            Assert.Equal("recorded", await SysName(first, "public"));

            // A changed word is a new agent: bound again, the old socket closed, and the new community in force.
            context.Set("Agents:replay:Community", "lab");
            ISnmpListener second = context.Agents.Create("replay");
            Assert.NotSame(first, second);
            Assert.Equal("recorded", await SysName(second, "lab"));
            await Assert.ThrowsAsync<SnmpUnreachableException>(() => SysName(second, "public"));

            // Taken out, it is gone from the context and its socket is closed.
            context.Set("Agents:replay", null);
            Assert.Throws<InvalidOperationException>(() => context.Agents.Create("replay"));
            await Assert.ThrowsAsync<SnmpUnreachableException>(() => SysName(second, "lab"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary><b>1606.</b> An agent that cannot be bound is said by name, and the context and its other agents carry on.</summary>
    [Fact]
    public async Task An_agent_that_cannot_be_bound_is_logged_and_the_others_still_serve()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-agent-").FullName;
        try
        {
            string recording = Path.Combine(folder, "core-1.snmprec");
            System.SaveSnmprec(recording);
            string broken = Path.Combine(folder, "broken.json");
            await File.WriteAllTextAsync(broken, "{ not a variable set", TestContext.Current.CancellationToken);
            await using FathomContext context = FathomContext.From(new FathomConfiguration(), services => services.AddFakeLogging());
            var log = context.Services.GetRequiredService<FakeLogCollector>();
            await context.StartAsync(TestContext.Current.CancellationToken);

            context.Set(new Dictionary<string, object?>
            {
                ["Agents:good:Bind"] = "127.0.0.1:0",
                ["Agents:good:Serves"] = recording,
                ["Agents:lost:Bind"] = "127.0.0.1:0",
                ["Agents:lost:Serves"] = broken,
            });

            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1606 && record.Message.Contains("'lost'", StringComparison.Ordinal));
            Assert.Equal("recorded", await SysName(context.Agents.Create("good"), "public"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<string> SysName(ISnmpListener agent, string community)
    {
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "replay", EndPoint = agent.EndPoint, Community = community, Timeout = TimeSpan.FromMilliseconds(500), Retries = 0 },
            exchange,
            new BerSnmpCodec());
        SnmpVariableSet read = await channel.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0")], cancellationToken: TestContext.Current.CancellationToken);
        return read.Get<string>("sysName.0");
    }
}
