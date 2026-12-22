// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Fathom.Tests;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A named thing is composed through its own builder.</b> <c>AddSnmpAgent</c>, <c>AddSnmpTarget</c> and
/// <c>AddSnmpNotificationReceiver</c> return a <c>(Name, Services)</c> builder, and what a verb on it adds
/// reaches that one name — a view on this agent, a decorator on this device — and nothing registered beside it.
/// </summary>
public sealed class BuilderTests
{
    private static readonly SnmpVariableSet Served = SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("simulated"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
    ], SnmpMib.Default);

    // A read the agent answers gets ten seconds: one second timed out on a loopback agent under a full parallel
    // run on macOS (the nightly Repeat run). An answer ends it at once, so only a read meant to meet silence says
    // its own, short, timeout.
    private static Task<SnmpVariableSet> ReadAsync(ISnmpListener listener, string community, params string[] objects)
        => ReadAsync(listener, community, TimeSpan.FromSeconds(10), objects);

    private static async Task<SnmpVariableSet> ReadAsync(ISnmpListener listener, string community, TimeSpan timeout, params string[] objects)
    {
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "sim", EndPoint = listener.EndPoint, Community = community, Timeout = timeout, Retries = 0 },
            exchange,
            new BerSnmpCodec());
        return await channel.GetVariablesAsync([.. objects.Select(name => SnmpMib.Default.Reference(name))]);
    }

    [Fact]
    public async Task A_view_added_on_one_agent_confines_that_agent_and_not_its_neighbour()
    {
        var services = new ServiceCollection();
        // The view names "system" with no ResolveSubtreesWith: the builder resolves through the container's MIB.
        services.AddSnmpAgent("confined", _ => new SnmpAgent(Served), agent => agent.Bind = "127.0.0.1:0")
            .AddVacm(vacm => vacm.AddCommunity("public", "ops").AddView("sys", "system").Grant("ops", readView: "sys"));
        services.AddSnmpAgent("open", _ => new SnmpAgent(Served), agent => agent.Bind = "127.0.0.1:0");
        await using ServiceProvider provider = services.BuildValidated();
        ISnmpAgentHostFactory agents = provider.GetRequiredService<ISnmpAgentHostFactory>();

        SnmpVariableSet confined = await ReadAsync(agents.Create("confined"), "public", "sysName.0", "ifDescr.1");
        SnmpVariableSet open = await ReadAsync(agents.Create("open"), "public", "sysName.0", "ifDescr.1");

        Assert.Equal("simulated", confined.Get<string>("sysName.0"));
        Assert.True(confined[Oid.Parse("1.3.6.1.2.1.2.2.1.2.1")].IsException);              // outside the view
        Assert.Equal("eth0", open.Get<string>("ifDescr.1"));                                   // the neighbour is untouched
    }

    [Fact]
    public async Task A_community_required_on_the_builder_answers_nothing_else()
    {
        var services = new ServiceCollection();
        services.AddSnmpAgent("sim", _ => new SnmpAgent(Served), agent => agent.Bind = "127.0.0.1:0").RequireCommunity("ops");
        await using ServiceProvider provider = services.BuildValidated();
        ISnmpListener listener = provider.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");

        Assert.Equal("simulated", (await ReadAsync(listener, "ops", "sysName.0")).Get<string>("sysName.0"));
        await Assert.ThrowsAsync<SnmpUnreachableException>(() => ReadAsync(listener, "public", TimeSpan.FromSeconds(1), "sysName.0"));
    }

    /// <summary>
    /// v3 users in the configuration are as often the manager's as an agent's, so an agent with users and no engine
    /// identity serves v1 and v2c (and logs how to serve v3) instead of refusing to start.
    /// </summary>
    [Fact]
    public async Task An_agent_beside_v3_users_but_without_an_engine_identity_still_serves_v2c()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddFakeLogging());
        services.AddFathom(snmp => snmp.AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase"));
        services.AddSnmpAgent("sim", _ => new SnmpAgent(Served), agent => agent.Bind = "127.0.0.1:0");
        await using ServiceProvider provider = services.BuildValidated();

        ISnmpListener listener = provider.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");

        Assert.Equal("simulated", (await ReadAsync(listener, "public", "sysName.0")).Get<string>("sysName.0"));
        Assert.Contains(provider.GetRequiredService<FakeLogCollector>().GetSnapshot(), r => r.Id.Id == 1602);   // and it says how to serve v3
    }

    /// <summary>
    /// With an engine identity the same agent serves v3, and then a community left unset no longer means "anyone":
    /// it answers no v1 or v2c request, and says which key opens it (1607). Design review V3-02.
    /// </summary>
    [Fact]
    public async Task An_agent_that_serves_v3_and_names_no_community_says_that_it_answers_none()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddFakeLogging());
        services.AddFathom(snmp => snmp.AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase"));
        services.AddSnmpAgent("sim", _ => new SnmpAgent(Served), agent =>
        {
            agent.Bind = "127.0.0.1:0";
            agent.EngineId = "80001F88046F7073";
        });
        await using ServiceProvider provider = services.BuildValidated();

        ISnmpListener listener = provider.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");

        await Assert.ThrowsAsync<SnmpUnreachableException>(() => ReadAsync(listener, "public", TimeSpan.FromSeconds(1), "sysName.0"));
        Assert.Contains(provider.GetRequiredService<FakeLogCollector>().GetSnapshot(), r => r.Id.Id == 1607);
    }

    [Fact]
    public void A_name_registered_again_with_something_else_to_serve_is_refused_where_it_is_written()
    {
        var services = new ServiceCollection();
        services.AddSnmpAgent("sim", _ => new SnmpAgent(Served));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => services.AddSnmpAgent("SIM", _ => new SnmpAgent(Served)));

        Assert.Contains("'SIM'", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_network_that_is_not_cidr_is_refused_by_the_verb()
    {
        ISnmpAgentBuilder agent = new ServiceCollection().AddSnmpAgent("sim", _ => new SnmpAgent(Served));

        Assert.Throws<ArgumentException>(() => agent.RequireCommunity("ten-dot-something", "ops"));
    }

    /// <summary>
    /// <b>A device declared in code that names a user speaks as that user</b>, settled as a configuration row is: a v3
    /// channel for that user, never v2c with the community <c>public</c>.
    /// </summary>
    [Fact]
    public async Task A_target_declared_in_code_that_names_a_user_mints_a_v3_channel_for_that_user()
    {
        var services = new ServiceCollection();
        services.AddFathom(configuration => configuration.AddUser("ops", AuthProtocol.HmacSha256, "ops-passphrase-1"));
        services.AddSnmpTarget("uplink", "127.0.0.1:16100", target => target.User = "ops");
        await using ServiceProvider provider = services.BuildValidated();

        await using ISnmpChannel channel = provider.GetRequiredService<ISnmpChannelFactory>().Create("uplink");

        Assert.Equal(SnmpVersion.V3, channel.Target.Version);
        Assert.Equal("ops", channel.Target.User?.UserName);
    }

    /// <summary>
    /// A target with a USM user is SNMPv3 unless it says otherwise, as one composed from a configuration row is: a
    /// community message carries no user, so a user beside v2c can only be a version nobody wrote.
    /// </summary>
    [Fact]
    public void A_target_with_a_user_is_snmpv3_unless_it_says_otherwise()
    {
        var user = new UsmUser { UserName = "ops", Auth = AuthProtocol.HmacSha256, AuthPassword = "ops-passphrase-1" };

        Assert.Equal(SnmpVersion.V3, new SnmpTarget { EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161), User = user }.Version);
        Assert.Equal(SnmpVersion.V2c, new SnmpTarget { EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) }.Version);
        Assert.Equal(SnmpVersion.V1, new SnmpTarget { EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161), Version = SnmpVersion.V1 }.Version);
    }

    [Fact]
    public async Task A_decorator_added_on_one_target_wraps_that_targets_channels_only()
    {
        var services = new ServiceCollection();
        services.AddSnmpTarget("uplink", "127.0.0.1:16100").AddDecorator(channel => new Marked(channel));
        services.AddSnmpTarget("plain", "127.0.0.1:16101");
        await using ServiceProvider provider = services.BuildValidated();

        // The keyed channel is a view that follows the name; what the factory mints beneath it is what the target's decorator wraps.
        ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();
        await using ISnmpChannel uplink = factory.Create("uplink");
        await using ISnmpChannel plain = factory.Create("plain");

        Assert.IsType<Marked>(uplink);
        Assert.IsNotType<Marked>(plain);
    }

    /// <summary>
    /// A name means one device, whichever face injects it: <c>[FromKeyedServices("core-1")] ISnmpChannel</c> is the channel
    /// of the target the tree names <c>core-1</c>, as a module client of that name is — lent, so a container scope that
    /// disposes what it resolved leaves the wire the tree polls over.
    /// </summary>
    [Fact]
    public async Task A_target_in_the_tree_is_a_keyed_channel_by_its_name()
    {
        await using ISnmpListener agent = Served.Serve();
        var services = new ServiceCollection();
        services.AddFathom(configuration => configuration.Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        await using ServiceProvider provider = services.BuildValidated();

        await using (AsyncServiceScope scope = provider.CreateAsyncScope())
        {
            ISnmpChannel channel = scope.ServiceProvider.GetRequiredKeyedService<ISnmpChannel>("core-1");
            Assert.Equal("core-1", channel.Target.Name);
            Assert.NotEmpty(await channel.GetAsync(["1.3.6.1.2.1.1.5.0"]).ToListAsync());
        }

        IFathomTargetNode node = provider.GetRequiredService<FathomEnvironments>().Targets["core-1"];
        Assert.NotEmpty(await node.GetAsync(["1.3.6.1.2.1.1.5.0"]).ToListAsync());
    }

    /// <summary>A name means one device: two targets of one name, in two environments, are refused as a channel, naming both.</summary>
    [Fact]
    public async Task A_name_two_targets_share_is_refused_as_a_channel()
    {
        var services = new ServiceCollection();
        services.AddSnmp(configuration => configuration
            .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16102"))
            .Target("core-1", "127.0.0.1:16103"));
        await using ServiceProvider provider = services.BuildValidated();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredKeyedService<ISnmpChannel>("core-1"));

        Assert.Contains("'core-1' names 2 targets", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A top-level target and a default-environment target of one name are one device declared twice: refused, naming both.</summary>
    [Fact]
    public async Task A_top_level_target_the_default_environment_also_declares_is_refused()
    {
        var services = new ServiceCollection();
        services.AddSnmp(configuration => configuration
            .Environment(FathomConfiguration.DefaultEnvironment, held => held.Target("core-1", "127.0.0.1:16102"))
            .Target("core-1", "127.0.0.1:16103"));
        await using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptions<FathomConfiguration>>().Value);

        Assert.Contains("Fathom:Targets:core-1", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_receiver_registered_in_code_is_a_row_of_the_receivers_section()
    {
        var services = new ServiceCollection();
        ISnmpNotificationReceiverBuilder receiver = services.AddSnmpNotificationReceiver("traps", options => options.Bind = "127.0.0.1:0");
        await using ServiceProvider provider = services.BuildValidated();

        Assert.Equal("traps", receiver.Name);
        Assert.Equal("127.0.0.1:0", provider.GetRequiredService<IOptions<FathomConfiguration>>().Value.Receivers["traps"].Bind);
    }

    private sealed class Marked(ISnmpChannel inner) : SnmpChannelDecorator(inner);
}
