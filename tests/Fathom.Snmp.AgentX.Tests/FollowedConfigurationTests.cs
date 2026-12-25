// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.AgentX.Tests;

/// <summary>
/// <b>AgentX follows the config as everything else does.</b> <c>Fathom:AgentX</c> used to be read once, when the host
/// first needed it: a subagent added to a running config was not started, and a master's changed address waited for a
/// restart. It is followed now through the section's own <c>IOptionsMonitor</c>: a subagent the config stops naming is
/// stopped, one it starts naming is started, one whose words changed opens its next session from them, and the master
/// opens and closes the addresses its words name while the sessions it has stay open.
/// </summary>
public sealed class FollowedConfigurationTests
{
    private sealed class Written : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void Write(params (string Key, string Value)[] words)
        {
            Data = words.ToDictionary(word => word.Key, word => (string?)word.Value, StringComparer.OrdinalIgnoreCase);
            OnReload();
        }
    }

    private static SnmpVariableSet Enterprise() => Lab.Values(("1.3.6.1.4.1.99999.1.0", Lab.Text("from the subagent")));

    private static (HostApplicationBuilder Builder, FakeLogCollector Log) Builder(Written file)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        ((IConfigurationBuilder)builder.Configuration).Add(file);
        var log = new FakeLogCollector();
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(new FakeLoggerProvider(log));
        return (builder, log);
    }

    private static async Task<(IHost Host, SnmpAgentXMaster Master, Written File, FakeLogCollector Log)> MasterAsync(params (string Key, string Value)[] more)
    {
        var file = new Written();
        file.Write([("Fathom:AgentX:Master:Listen:0", "tcp:127.0.0.1:0"), .. more]);
        (HostApplicationBuilder builder, FakeLogCollector log) = Builder(file);
        builder.Services.AddSnmpAgent("main", _ => new SnmpAgent(Lab.Values(("1.3.6.1.2.1.1.5.0", Lab.Text("master-1")))), agent => agent.Bind = "127.0.0.1:0");
        builder.Services.AddSnmpAgentX();
        IHost host = builder.Build();
        await host.StartAsync();
        return (host, host.Services.GetRequiredService<SnmpAgentXMaster>(), file, log);
    }

    private static string Address(SnmpAgentXMaster master, int listener = 0) => $"tcp:127.0.0.1:{((IPEndPoint)master.Endpoints[listener]).Port}";

    private static (string Key, string Value)[] Subagent(string name, string master, string description) =>
    [
        ($"Fathom:AgentX:Subagents:{name}:Master", master),
        ($"Fathom:AgentX:Subagents:{name}:Subtrees:0", "1.3.6.1.4.1.99999"),
        ($"Fathom:AgentX:Subagents:{name}:Description", description),
    ];

    [Fact]
    public async Task A_subagent_whose_words_change_opens_its_next_session_from_them_and_stays_the_same_subagent()
    {
        (IHost masterHost, SnmpAgentXMaster master, Written _, FakeLogCollector _) = await MasterAsync();
        using IHost closing = masterHost;
        var file = new Written();
        file.Write(Subagent("enterprise", Address(master), "as first declared"));
        (HostApplicationBuilder builder, FakeLogCollector log) = Builder(file);
        builder.Services.AddSnmpAgentXSubagent("enterprise", _ => new SnmpAgent(Enterprise()));
        using IHost host = builder.Build();
        await host.StartAsync();
        SnmpAgentXSubagent subagent = host.Services.GetRequiredKeyedService<SnmpAgentXSubagent>("enterprise");
        Assert.True(await Eventually.TrueAsync(() => master.Sessions is [{ Description: "as first declared" }]));

        file.Write(Subagent("enterprise", Address(master), "as changed"));

        Assert.True(await Eventually.TrueAsync(() => master.Sessions is [{ Description: "as changed" }]));
        Assert.Same(subagent, host.Services.GetRequiredKeyedService<SnmpAgentXSubagent>("enterprise"));
        Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1820);
        await host.StopAsync();
        await masterHost.StopAsync();
    }

    [Fact]
    public async Task A_subagent_added_to_a_running_config_is_started_and_one_removed_is_stopped()
    {
        (IHost masterHost, SnmpAgentXMaster master, Written _, FakeLogCollector _) = await MasterAsync();
        using IHost closing = masterHost;
        string serves = Path.Combine(Path.GetTempPath(), $"fathom-agentx-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(serves, Enterprise().ToJson());
        try
        {
            var file = new Written();
            file.Write();
            (HostApplicationBuilder builder, FakeLogCollector _) = Builder(file);
            builder.Services.AddSnmpAgentX();
            using IHost host = builder.Build();
            await host.StartAsync();
            Assert.Empty(master.Sessions);

            file.Write([.. Subagent("enterprise", Address(master), "added while running"), ("Fathom:AgentX:Subagents:enterprise:Serves", serves)]);
            Assert.True(await Eventually.TrueAsync(() => master.Sessions is [{ Description: "added while running" }]));

            file.Write();
            Assert.True(await Eventually.TrueAsync(() => master.Sessions.Count == 0));
            await host.StopAsync();
        }
        finally
        {
            File.Delete(serves);
            await masterHost.StopAsync();
        }
    }

    [Fact]
    public async Task A_master_opens_an_address_its_words_start_naming_and_keeps_the_sessions_it_has()
    {
        (IHost masterHost, SnmpAgentXMaster master, Written file, FakeLogCollector log) = await MasterAsync();
        using IHost closing = masterHost;
        using var first = new SnmpAgentXSubagent("first", new SnmpAgent(Enterprise()), new SnmpAgentXSubagentOptions { Master = Address(master), Subtrees = { "1.3.6.1.4.1.99999" } });
        await first.StartAsync(CancellationToken.None);
        Assert.True(await Eventually.TrueAsync(() => master.Sessions.Count == 1));
        uint held = master.Sessions[0].Id;

        // An address something else already listens on cannot be opened: the words are not taken, and say so; the master is as it was.
        using (var taken = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            taken.Server.ExclusiveAddressUse = true;
            taken.Start();
            file.Write(("Fathom:AgentX:Master:Listen:0", "tcp:127.0.0.1:0"), ("Fathom:AgentX:Master:Listen:1", $"tcp:127.0.0.1:{((IPEndPoint)taken.LocalEndpoint).Port}"));

            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1821);
            Assert.Single(master.Endpoints);
        }

        int free;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            free = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        file.Write(("Fathom:AgentX:Master:Listen:0", "tcp:127.0.0.1:0"), ("Fathom:AgentX:Master:Listen:1", $"tcp:127.0.0.1:{free}"));

        Assert.True(await Eventually.TrueAsync(() => master.Endpoints.Count == 2));
        Assert.Equal(held, Assert.Single(master.Sessions).Id);
        using var second = new SnmpAgentXSubagent("second", new SnmpAgent(Enterprise()), new SnmpAgentXSubagentOptions { Master = Address(master, 1), Subtrees = { "1.3.6.1.4.1.99998" } });
        await second.StartAsync(CancellationToken.None);
        Assert.True(await Eventually.TrueAsync(() => master.Sessions.Count == 2));

        file.Write(("Fathom:AgentX:Master:Listen:0", "tcp:127.0.0.1:0"));
        Assert.True(await Eventually.TrueAsync(() => master.Endpoints.Count == 1));
        Assert.Equal(2, master.Sessions.Count);                                        // closing an address closes no session
        await second.StopAsync(CancellationToken.None);
        await first.StopAsync(CancellationToken.None);
        await masterHost.StopAsync();
    }
}
