// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.AgentX.Tests;

/// <summary>
/// <b>AgentX as a host composes it</b>: the master built into the agent it names, beneath the agent's own access
/// control whatever order the registrations ran in; subagents declared in the configuration; and a manager reading
/// a subagent's object over UDP, through the master, with nothing between them but Fathom.
/// </summary>
public sealed class CompositionTests
{
    private static SnmpVariableSet Served() => Lab.Values(("1.3.6.1.2.1.1.5.0", Lab.Text("master-1")));

    private static SnmpVariableSet Enterprise() => Lab.Values(
        ("1.3.6.1.4.1.99999.1.0", Lab.Text("from the subagent")),
        ("1.3.6.1.4.1.99999.2.0", SnmpValue.Integer(42)));

    private static HostApplicationBuilder Builder(IDictionary<string, string?>? configuration = null, ILoggerProvider? log = null)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        if (configuration is not null) builder.Configuration.AddInMemoryCollection(configuration);
        if (log is not null) builder.Logging.AddProvider(log);
        return builder;
    }

    private static async Task<SnmpVariableSet> ReadAsync(IPEndPoint agent, params string[] oids)
    {
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "main", EndPoint = agent, Community = "public", Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec());
        return await channel.ReadAsync([.. oids.Select(oid => SnmpMib.Default.Reference(oid))]);
    }

    [Fact]
    public async Task A_manager_reads_a_subagents_object_through_the_master_over_UDP()
    {
        // The master's host: an agent on UDP, and the master extending it.
        HostApplicationBuilder masterHost = Builder();
        masterHost.Services.AddSnmpAgent("main", _ => new SnmpAgent(Served()), agent => agent.Bind = "127.0.0.1:0")
            .AddAgentXMaster(master => master.Listen.Add("tcp:127.0.0.1:0"));
        using IHost master = masterHost.Build();
        await master.StartAsync();
        string address = $"tcp:127.0.0.1:{((IPEndPoint)master.Services.GetRequiredService<SnmpAgentXMaster>().Endpoints[0]).Port}";

        // The subagent's host, declared wholly in configuration: a saved variable set served under a subtree.
        string serves = Path.Combine(Path.GetTempPath(), $"fathom-agentx-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(serves, Enterprise().ToJson());
        try
        {
            HostApplicationBuilder subagentHost = Builder(new Dictionary<string, string?>
            {
                ["Fathom:AgentX:Subagents:enterprise:Master"] = address,
                ["Fathom:AgentX:Subagents:enterprise:Subtrees:0"] = "1.3.6.1.4.1.99999",
                ["Fathom:AgentX:Subagents:enterprise:Serves"] = serves,
                ["Fathom:AgentX:Subagents:enterprise:Description"] = "the enterprise subtree",
            });
            subagentHost.Services.AddSnmpAgentX();
            using IHost subagent = subagentHost.Build();
            await subagent.StartAsync();
            SnmpAgentXSubagent enterprise = subagent.Services.GetRequiredKeyedService<SnmpAgentXSubagent>("enterprise");
            Assert.True(await Eventually.TrueAsync(() => enterprise.Registered.Count == 1));

            IPEndPoint agent = master.Services.GetRequiredService<ISnmpAgentHostFactory>().Create("main").EndPoint;
            SnmpVariableSet read = await ReadAsync(agent, "sysName.0", "1.3.6.1.4.1.99999.1.0");

            Assert.Equal("master-1", read.Get<string>("sysName.0"));
            Assert.Equal("from the subagent", read.Get<string>("1.3.6.1.4.1.99999.1.0"));
            Assert.Equal("the enterprise subtree", Assert.Single(master.Services.GetRequiredService<SnmpAgentXMaster>().Sessions).Description);
            await subagent.StopAsync();
        }
        finally
        {
            File.Delete(serves);
            await master.StopAsync();
        }
    }

    [Fact]
    public async Task The_agents_VACM_covers_the_subagents_objects_whichever_was_registered_first()
    {
        HostApplicationBuilder builder = Builder();
        builder.Services.AddSnmpAgent("main", _ => new SnmpAgent(Served()), agent => agent.Bind = "127.0.0.1:0")
            .AddVacm(vacm => vacm.AddCommunity("public", "ops").AddView("seen", "system", "1.3.6.1.4.1.99999.1").Grant("ops", readView: "seen"))
            .AddAgentXMaster(master => master.Listen.Add("tcp:127.0.0.1:0"));
        using IHost host = builder.Build();
        await host.StartAsync();
        SnmpAgentXMaster master = host.Services.GetRequiredService<SnmpAgentXMaster>();
        using var subagent = new SnmpAgentXSubagent("enterprise", new SnmpAgent(Enterprise()),
            new SnmpAgentXSubagentOptions { Master = $"tcp:127.0.0.1:{((IPEndPoint)master.Endpoints[0]).Port}", Subtrees = { "1.3.6.1.4.1.99999" } });
        await subagent.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == 1));
            SnmpVariableSet read = await ReadAsync(host.Services.GetRequiredService<ISnmpAgentHostFactory>().Create("main").EndPoint, "1.3.6.1.4.1.99999.1.0", "1.3.6.1.4.1.99999.2.0");

            Assert.Equal("from the subagent", read.Get<string>("1.3.6.1.4.1.99999.1.0"));
            Assert.False(read.TryGetValue("1.3.6.1.4.1.99999.2.0", out SnmpValue hidden) && !hidden.IsException);
        }
        finally
        {
            await subagent.StopAsync(CancellationToken.None);
            await host.StopAsync();
        }
    }

    /// <summary>
    /// AgentX's words written on the configuration object (<c>WithAgentX</c>) are the section a file says: each key as it
    /// differs from AgentX's defaults, a second call over what the first wrote, and read back by AgentX's own binding.
    /// </summary>
    [Fact]
    public void WithAgentX_writes_the_section_on_the_object_as_a_file_says_it()
    {
        FathomConfiguration configuration = new FathomConfiguration().WithAgentX(agentx =>
        {
            agentx.Master = new SnmpAgentXMasterOptions { Agent = "main" };
            agentx.Master.Listen.Add("unix:/var/agentx/master");
            var ups = new SnmpAgentXSubagentOptions { Master = "unix:/var/agentx/master", Serves = "ups.json" };
            ups.Subtrees.Add("1.3.6.1.2.1.33");
            agentx.Subagents["ups"] = ups;
        }).WithAgentX(agentx => agentx.Subagents["ups"].PingInterval = TimeSpan.FromSeconds(30));

        var said = (IReadOnlyDictionary<string, object?>)FathomConfiguration.ToDictionary(configuration)["AgentX"]!;
        Assert.Equal(["Agent", "Listen"], ((IReadOnlyDictionary<string, object?>)said["Master"]!).Keys.Order(StringComparer.Ordinal));
        var ups = (IReadOnlyDictionary<string, object?>)((IReadOnlyDictionary<string, object?>)said["Subagents"]!)["ups"]!;
        Assert.Equal(["Master", "PingInterval", "Serves", "Subtrees"], ups.Keys.Order(StringComparer.Ordinal));

        var read = new SnmpAgentXOptions();
        configuration.GetSection("AgentX", typeof(SnmpAgentXOptions)).Bind(read, binder => binder.ErrorOnUnknownConfiguration = true);
        Assert.Equal(("main", "unix:/var/agentx/master", "1.3.6.1.2.1.33", TimeSpan.FromSeconds(30), 127),
            (read.Master!.Agent, read.Master.Listen[0], read.Subagents["ups"].Subtrees[0], read.Subagents["ups"].PingInterval, read.Subagents["ups"].Priority));
    }

    /// <summary>
    /// A master or a subagent whose every word is a default is still there: <c>Master = new()</c> makes this process a
    /// master, with net-snmp's socket and timeout, and was dropped from the section as saying nothing.
    /// </summary>
    [Fact]
    public void WithAgentX_keeps_a_master_or_a_subagent_that_says_only_that_it_is_there()
    {
        FathomConfiguration configuration = new FathomConfiguration().WithAgentX(agentx =>
        {
            agentx.Master = new SnmpAgentXMasterOptions();
            agentx.Subagents["ups"] = new SnmpAgentXSubagentOptions();
        });

        var read = new SnmpAgentXOptions();
        configuration.GetSection("AgentX", typeof(SnmpAgentXOptions)).Bind(read, binder => binder.ErrorOnUnknownConfiguration = true);
        Assert.NotNull(read.Master);
        Assert.Equal(("0660", 127), (read.Master.SocketPermissions, read.Subagents["ups"].Priority));
    }

    [Fact]
    public void A_master_naming_no_agent_extends_the_only_one()
    {
        var services = new ServiceCollection();
        services.AddSnmpAgent("only", _ => new SnmpAgent(Served()));
        services.AddSnmpAgentXMaster();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal("only", provider.GetRequiredService<IOptions<SnmpAgentXOptions>>().Value.Master!.Agent);
        Assert.Equal("only", provider.GetRequiredService<SnmpAgentXMaster>().Agent);
    }

    [Theory]
    [InlineData("Fathom:AgentX:Master:Agent", "nowhere", "no agent is named 'nowhere'")]
    [InlineData("Fathom:AgentX:Master:Listen:0", "udp:1.2.3.4", "is not an AgentX address")]
    [InlineData("Fathom:AgentX:Master:Timeout", "00:10:00", "is not 1 to 255 seconds")]
    [InlineData("Fathom:AgentX:Master:SocketPermissions", "rw", "is not octal permissions")]
    [InlineData("Fathom:AgentX:Master:NotificationTargets:0", "nms", "no channel profile is named 'nms'")]
    public async Task A_master_the_configuration_gets_wrong_is_refused_at_start_naming_its_key(string key, string value, string said)
    {
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?> { [key] = value, ["Fathom:AgentX:Master:Listen:1"] = "tcp:127.0.0.1:0" });
        builder.Services.AddSnmpAgent("main", _ => new SnmpAgent(Served()), agent => agent.Bind = "127.0.0.1:0");
        builder.Services.AddSnmpAgentX();
        using IHost host = builder.Build();

        OptionsValidationException refused = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(said, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subagent_the_configuration_gets_wrong_is_refused_with_every_reason()
    {
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:AgentX:Subagents:broken:Master"] = "somewhere",
            ["Fathom:AgentX:Subagents:broken:Priority"] = "0",
            ["Fathom:AgentX:Subagents:broken:ObjectId"] = "noSuchThingAnywhere",
        });
        builder.Services.AddSnmpAgentX();
        using IHost host = builder.Build();

        OptionsValidationException refused = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("Fathom:AgentX:Subagents:broken:Master", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fathom:AgentX:Subagents:broken:Subtrees", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fathom:AgentX:Subagents:broken:Priority", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fathom:AgentX:Subagents:broken:ObjectId", refused.Message, StringComparison.Ordinal);
        Assert.Contains("has nothing to serve", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The section's durations are written as the core's are: with their unit.</summary>
    [Fact]
    public void The_sections_durations_are_read_with_their_unit()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Agents:main:Bind"] = "127.0.0.1:0",
            ["Fathom:AgentX:Master:Agent"] = "main",
            ["Fathom:AgentX:Master:Timeout"] = "7s",
            ["Fathom:AgentX:Subagents:ups:Master"] = "tcp:127.0.0.1:705",
            ["Fathom:AgentX:Subagents:ups:Subtrees:0"] = "1.3.6.1.4.1.99999",
            ["Fathom:AgentX:Subagents:ups:Serves"] = "ups.json",
            ["Fathom:AgentX:Subagents:ups:PingInterval"] = "30s",
            ["Fathom:AgentX:Subagents:ups:MaxReconnectDelay"] = "2m",
        }).Build());
        services.AddSnmpAgentX();
        using ServiceProvider provider = services.BuildServiceProvider();

        SnmpAgentXOptions agentx = provider.GetRequiredService<IOptionsMonitor<SnmpAgentXOptions>>().CurrentValue;

        Assert.Equal(TimeSpan.FromSeconds(7), agentx.Master!.Timeout);
        Assert.Equal((TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)), (agentx.Subagents["ups"].PingInterval, agentx.Subagents["ups"].MaxReconnectDelay));
    }

    [Fact]
    public void A_key_the_section_does_not_have_is_refused_naming_it()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Fathom:AgentX:Master:Lisen:0"] = "tcp:127.0.0.1:0" }).Build());
        services.AddSnmpAgentX();
        using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptions<SnmpAgentXOptions>>().Value);

        Assert.Contains("Lisen", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Asking_for_a_master_or_a_subagent_that_is_not_declared_says_what_is()
    {
        var services = new ServiceCollection();
        services.AddSnmpAgentXSubagent("ups", _ => new SnmpAgent(Enterprise()), subagent => subagent.Subtrees.Add("1.3.6.1.4.1.99999"));
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Contains("Fathom:AgentX:Master", Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<SnmpAgentXMaster>()).Message, StringComparison.Ordinal);
        Assert.Contains("the subagents are ups", Assert.Throws<InvalidOperationException>(() => provider.GetRequiredKeyedService<SnmpAgentXSubagent>("upss")).Message, StringComparison.Ordinal);
        Assert.Equal("ups", provider.GetRequiredKeyedService<SnmpAgentXSubagent>("ups").Name);
    }

    [Fact]
    public async Task A_notification_that_cannot_be_sent_on_is_logged_and_the_next_one_still_goes()
    {
        var log = new FakeLoggerProvider();
        HostApplicationBuilder builder = Builder(log: log);
        builder.Services.AddSnmpChannel("nms", channel => channel.Address = "127.0.0.1:16299");
        builder.Services.AddSnmpAgent("main", _ => new SnmpAgent(Served()), agent => agent.Bind = "127.0.0.1:0")
            .AddAgentXMaster(master =>
            {
                master.Listen.Add("tcp:127.0.0.1:0");
                master.NotificationTargets.Add("nms");
            });
        var refusing = new RefusingSenders();
        builder.Services.AddSingleton<ISnmpNotificationSenderFactory>(refusing);
        using IHost host = builder.Build();
        await host.StartAsync();
        SnmpAgentXMaster master = host.Services.GetRequiredService<SnmpAgentXMaster>();
        using var subagent = new SnmpAgentXSubagent("enterprise", new SnmpAgent(Enterprise()),
            new SnmpAgentXSubagentOptions { Master = $"tcp:127.0.0.1:{((IPEndPoint)master.Endpoints[0]).Port}", Subtrees = { "1.3.6.1.4.1.99999" } });
        await subagent.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await Eventually.TrueAsync(() => subagent.SessionId is not null));
            Assert.True(await subagent.Trap(Oid.Parse("1.3.6.1.4.1.99999.0.1")).SendAsync());
            Assert.True(await subagent.Trap(Oid.Parse("1.3.6.1.4.1.99999.0.2")).SendAsync());

            Assert.True(await Eventually.TrueAsync(() => refusing.Attempts == 2));
            Assert.Contains(log.Collector.GetSnapshot(), record => record.Id.Id == 1813 && record.Message.Contains("1.3.6.1.4.1.99999.0.1", StringComparison.Ordinal));
        }
        finally
        {
            await subagent.StopAsync(CancellationToken.None);
            await host.StopAsync();
        }
    }

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    [Fact]
    public async Task Readiness_says_a_subagent_has_no_master_until_it_has_one()
    {
        int port = FreePort();
        HostApplicationBuilder builder = Builder();
        builder.Services.AddSnmpAgentXSubagent("enterprise", _ => new SnmpAgent(Enterprise()), subagent =>
        {
            subagent.Master = $"tcp:127.0.0.1:{port}";
            subagent.Subtrees.Add("1.3.6.1.4.1.99999");
            subagent.MaxReconnectDelay = TimeSpan.FromSeconds(1);
        });
        using IHost host = builder.Build();
        await host.StartAsync();
        HealthCheckService health = host.Services.GetRequiredService<HealthCheckService>();
        try
        {
            HealthReportEntry waiting = (await health.CheckHealthAsync()).Entries["fathom-agentx"];
            Assert.Equal(HealthStatus.Degraded, waiting.Status);
            Assert.Contains("has no session with its master", waiting.Description, StringComparison.Ordinal);

            using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { $"tcp:127.0.0.1:{port}" } });
            await master.StartAsync(CancellationToken.None);
            Assert.True(await Eventually.TrueAsync(() => health.CheckHealthAsync().GetAwaiter().GetResult().Entries["fathom-agentx"].Status == HealthStatus.Healthy));
            await master.StopAsync(CancellationToken.None);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task A_subagents_reconnection_is_on_Pollys_telemetry_under_its_name()
    {
        using var events = new Microsoft.Extensions.Diagnostics.Metrics.Testing.MetricCollector<int>(null, "Polly", "resilience.polly.strategy.events");
        HostApplicationBuilder builder = Builder();
        builder.Services.AddSnmpAgentXSubagent("measured", _ => new SnmpAgent(Enterprise()), subagent =>
        {
            subagent.Master = $"tcp:127.0.0.1:{FreePort()}";
            subagent.Subtrees.Add("1.3.6.1.4.1.99999");
            subagent.MaxReconnectDelay = TimeSpan.FromSeconds(1);
        });
        using IHost host = builder.Build();
        await host.StartAsync();
        try
        {
            Assert.True(await Eventually.TrueAsync(() => events.GetMeasurementSnapshot().Any(measurement =>
                (string?)measurement.Tags["pipeline.name"] == "fathom.agentx.measured" && (string?)measurement.Tags["event.name"] == "OnRetry")));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private sealed class RefusingSenders : ISnmpNotificationSenderFactory, ISnmpNotificationSender
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public SnmpTarget Target { get; } = new() { Name = "nms", EndPoint = new IPEndPoint(IPAddress.Loopback, 16299) };

        public ISnmpNotificationSender Create(SnmpTarget target) => this;

        public SnmpNotificationSenderCollection CreateSenders(IEnumerable<SnmpTarget> targets) => new([this]);

        public Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _attempts);
            throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostUnreachable);
        }
    }
}
