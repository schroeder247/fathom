// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Core.Tests.Compiled;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A module is a client.</b> As a gRPC service compiles to <c>Greeter.GreeterClient</c>, a MIB module compiles to
/// <c>AcmeFanMib.Client</c>: one target's channel, the module's objects read as methods, and what arrives named by
/// the module itself — no MIB to register beside it. Registered the way <c>AddHttpClient&lt;T&gt;</c> and
/// <c>AddGrpcClient&lt;T&gt;</c> are.
/// </summary>
public sealed class MibClientTests
{
    private static readonly Oid Fan = AcmeFanMib.AcmeFanEntry.Key(2, 5).Index;

    // A fan tray as a device serves it, with one object no compiled module defines.
    private static ISnmpListener FanTray(string chassis = "chassis-7") => SnmpVariableSet.From(
    [
        new Varbind(AcmeFanMib.AcmeFanChassis.Instance.ToOid(), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(chassis))),
        new Varbind(AcmeFanMib.AcmeFanSpeed.Oid.Concat(Fan), SnmpValue.Gauge32(4200)),
        new Varbind(AcmeFanMib.AcmeFanHealthy.Oid.Concat(Fan), SnmpValue.Integer(2)),
        new Varbind(Oid.Parse("1.3.6.1.4.1.99999.9.0"), SnmpValue.OctetString("rev-b"u8.ToArray())),
    ], SnmpMib.Default).Serve();

    [Fact]
    public async Task A_client_built_by_hand_reads_its_module_as_methods_and_names_what_arrives()
    {
        await using ISnmpListener tray = FanTray();
        await using var exchange = new UdpSnmpExchange();

        await using var channel = new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = tray.EndPoint }, exchange, new BerSnmpCodec());
        var fans = new AcmeFanMib.Client(channel);

        Assert.Equal("chassis-7", await fans.GetAcmeFanChassisAsync());
        IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry> rows = await fans.GetAcmeFanTableAsync();
        Assert.Equal(4200u, rows[(2, 5)].AcmeFanSpeed);
        Assert.Equal(4200u, (await fans.GetAcmeFanEntryAsync(2, 5)).AcmeFanSpeed);                 // a row, by its INDEX
        Assert.Equal(AcmeFanMib.AcmeFanHealthyValue.Failing, (await fans.GetSnapshotAsync()).AcmeFanHealthTable[(2, 5)].AcmeFanHealthy);
        Assert.Equal(["acmeFanSpeed.2.5 = 4200"], await fans.WalkAsync(AcmeFanMib.AcmeFanTable).Select(sample => sample.ToString()).ToListAsync());
    }

    /// <summary>
    /// The client is a channel, so what no compiled module knows is still one call away — read as any channel reads
    /// it, named as far as the MIB knows: the untyped read on the same client, as <c>GetStringAsync</c> is on a typed
    /// HttpClient's.
    /// </summary>
    [Fact]
    public async Task A_client_reads_what_its_module_does_not_know_as_its_channel_does()
    {
        await using ISnmpListener tray = FanTray();
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = tray.EndPoint }, exchange, new BerSnmpCodec());
        var fans = new AcmeFanMib.Client(channel);

        Assert.Equal(["enterprises.99999.9.0 = rev-b"], await fans.WalkAsync("1.3.6.1.4.1.99999.9").Select(sample => sample.ToString()).ToListAsync());
    }

    /// <summary>A channel that already names with a MIB keeps every name it had; the client's module is added to them.</summary>
    [Fact]
    public async Task A_client_over_a_named_channel_adds_its_module_to_what_the_channel_knew()
    {
        const string Board = """
            ACME-BOARD-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, enterprises FROM SNMPv2-SMI;
            acmeBoardRevision OBJECT-TYPE
                SYNTAX      OCTET STRING
                MAX-ACCESS  read-only
                STATUS      current
                DESCRIPTION "The board's revision."
                ::= { enterprises 99999 9 }
            END
            """;
        SnmpMib known = SnmpMib.Default.With(SmiImporter.Import([("ACME-BOARD-MIB.mib", Board)], SnmpMib.Default));
        await using ISnmpListener tray = FanTray();
        await using var exchange = new UdpSnmpExchange();
        ISnmpChannel channel = new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = tray.EndPoint }, exchange, new BerSnmpCodec()).WithMib(known).AsReadOnly();

        var fans = new AcmeFanMib.Client(channel);
        List<string> walked = await fans.WalkAsync("1.3.6.1.4.1.99999").Select(sample => sample.Object.Name).ToListAsync();

        Assert.Contains("acmeFanSpeed.2.5", walked);                                                 // the client's module
        Assert.Contains("acmeBoardRevision.0", walked);                                              // what the channel knew
    }

    /// <summary>
    /// <b>The tree mints its own clients</b>, as Azure's <c>BlobContainerClient.GetBlobClient(name)</c> does: a target the
    /// configuration declares is a client by its name, over the target's own channel — settled reach, policies, sockets —
    /// with nothing declared twice.
    /// </summary>
    [Fact]
    public async Task A_target_in_the_tree_mints_its_client()
    {
        await using ISnmpListener tray = FanTray();
        using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("fan-1", tray.EndPoint.ToString())));

        AcmeFanMib.Client fan = context.Environments.Targets["fan-1"].GetClient<AcmeFanMib.Client>();

        Assert.Equal(4200u, (await fan.GetAcmeFanEntryAsync(2, 5)).AcmeFanSpeed);
        Assert.Equal(["acmeFanSpeed.2.5 = 4200"], await fan.WalkAsync(AcmeFanMib.AcmeFanTable).Select(sample => sample.ToString()).ToListAsync());
    }

    /// <summary>
    /// <b>A scope and an environment mint clients too</b>: one per device beneath, by name, beside the scope's own batched
    /// read, one answer per target.
    /// </summary>
    [Fact]
    public async Task A_scope_and_an_environment_mint_a_client_per_device()
    {
        await using ISnmpListener one = FanTray(), two = FanTray();
        using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Scope("dallas",
            dallas => dallas.Target("fan-1", one.EndPoint.ToString()).Target("fan-2", two.EndPoint.ToString()))));
        IFathomScope dallas = context.Environments["lab"]["dallas"];

        IReadOnlyDictionary<string, AcmeFanMib.Client> fans = dallas.GetClients<AcmeFanMib.Client>();
        IReadOnlyDictionary<string, IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry>> tables = await dallas.GetAsync(AcmeFanMib.AcmeFanTable);

        Assert.Equal(["fan-1", "fan-2"], fans.Keys.Order());
        Assert.Equal(["fan-1", "fan-2"], context.Environments["lab"].GetClients<AcmeFanMib.Client>().Keys.Order());
        Assert.Equal(4200u, (await fans["fan-2"].GetAcmeFanEntryAsync(2, 5)).AcmeFanSpeed);
        Assert.Equal(4200u, tables["fan-1"][(2, 5)].AcmeFanSpeed);
    }

    /// <summary>A client the tree mints is a view over the node's channel: it owns nothing, so it has nothing to dispose.</summary>
    [Fact]
    public async Task A_client_minted_by_a_node_leaves_the_nodes_channel_open()
    {
        await using ISnmpListener tray = FanTray();
        await using var exchange = new UdpSnmpExchange();
        var wire = new DisposalWitness(new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = tray.EndPoint }, exchange, new BerSnmpCodec()));
        await using var node = new FathomTargetNode(wire.Target, wire);

        AcmeFanMib.Client fan = node.GetClient<AcmeFanMib.Client>();

        Assert.IsNotAssignableFrom<IAsyncDisposable>(fan);
        Assert.Equal(4200u, (await fan.GetAcmeFanEntryAsync(2, 5)).AcmeFanSpeed);
        Assert.False(wire.Disposed);
    }

    /// <summary>
    /// Keyed DI by the device's name — Microsoft's current advice over typed clients, and SNMP's case: many devices
    /// implement one module. <c>AddSnmpClient&lt;T&gt;()</c> makes the client resolvable by the name of any target in the
    /// tree, and teaches the container's MIB the module.
    /// </summary>
    [Fact]
    public async Task A_target_in_the_tree_is_a_keyed_client_by_its_name()
    {
        await using ISnmpListener tray = FanTray();
        var services = new ServiceCollection();
        services.AddFathom(configuration => configuration.Environment("lab", lab => lab.Target("fan-1", tray.EndPoint.ToString())));

        services.AddSnmpClient<AcmeFanMib.Client>();
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        AcmeFanMib.Client fan = provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1");

        Assert.Equal("chassis-7", await fan.GetAcmeFanChassisAsync());
        Assert.Equal("acmeFanSpeed.2.5", provider.GetRequiredService<SnmpMib>().Describe(AcmeFanMib.AcmeFanSpeed.Oid.Concat(Fan)));
        // No device was declared with this client, so its type alone names none, and the refusal says how to name one.
        InvalidOperationException unnamed = Assert.Throws<InvalidOperationException>(() => provider.GetService<AcmeFanMib.Client>());
        Assert.Contains("[FromKeyedServices(", unnamed.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>SNMP without the tree</b> — <c>AddHttpClient</c>'s place: <c>AddSnmp(…).AddClient&lt;T&gt;()</c> injects a client per
    /// device the configuration declares, with no tree, plane or hosted service composed, and one client per name for the
    /// container's life.
    /// </summary>
    [Fact]
    public async Task AddSnmp_alone_injects_a_client_per_declared_device_without_a_tree()
    {
        await using ISnmpListener tray = FanTray();
        var services = new ServiceCollection();

        services.AddSnmp(snmp => snmp.Environment("lab", lab => lab.Scope("dallas", dallas => dallas.Target("fan-1", tray.EndPoint.ToString()))))
            .AddClient<AcmeFanMib.Client>();
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        AcmeFanMib.Client fan = provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1");

        Assert.Equal("chassis-7", await fan.GetAcmeFanChassisAsync());
        Assert.Same(fan, provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1"));
        Assert.Equal("fan-1", provider.GetRequiredKeyedService<ISnmpChannel>("fan-1").Target.Name);
        Assert.Null(provider.GetService<FathomEnvironments>());
        // What runs with a host is the devices' half -- agents bound, receivers opened, secrets read again -- and never a poll.
        Assert.Equal(
            ["SnmpHostedConfiguration", "FathomSecretRefresh"],
            services.Where(descriptor => descriptor.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)).Select(descriptor => descriptor.ImplementationType?.Name));
        InvalidOperationException unknown = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-9"));
        Assert.Contains("fan-9", unknown.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// An injected client is a view of what its name means <i>now</i>: the configuration moves the device, and the client
    /// a consumer already holds reads the device where it went.
    /// </summary>
    [Fact]
    public async Task A_keyed_client_follows_a_reload_that_moves_its_device()
    {
        await using ISnmpListener before = FanTray("chassis-7"), after = FanTray("chassis-9");
        IConfigurationRoot configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Targets:fan-1:Address"] = before.EndPoint.ToString(),
        }).Build();
        var services = new ServiceCollection();

        services.AddSnmp(configuration).AddClient<AcmeFanMib.Client>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        AcmeFanMib.Client fan = provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1");
        Assert.Equal("chassis-7", await fan.GetAcmeFanChassisAsync());

        configuration["Fathom:Environments:lab:Targets:fan-1:Address"] = after.EndPoint.ToString();
        configuration.Reload();

        Assert.Equal("chassis-9", await fan.GetAcmeFanChassisAsync());
    }

    /// <summary>
    /// <b>Every part of the tree injects from a code-first setup</b> — what "Inject devices into an app" shows: the devices
    /// declared on the service collection, then a module client, a channel, a node, an environment and the root, each by
    /// what names it, and a device outside the tree by its profile.
    /// </summary>
    [Fact]
    public async Task Every_part_of_the_tree_injects_from_a_code_first_setup()
    {
        await using ISnmpListener fan1 = FanTray(), fan2 = FanTray(), bench = FanTray();
        await using ISnmpListener core = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default).Serve();
        var services = new ServiceCollection();

        services.AddFathom(snmp => snmp.Environment("lab", lab => lab
            .Scope("dallas", dallas => dallas.Target("fan-1", fan1.EndPoint.ToString()).Target("fan-2", fan2.EndPoint.ToString()))
            .Target("core-1", core.EndPoint.ToString())));
        services.AddSnmpClient<AcmeFanMib.Client>();
        services.AddSnmpClient<AcmeFanMib.Client>("bench", bench.EndPoint.ToString());
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.Equal(4200u, (await provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1").GetAcmeFanEntryAsync(2, 5)).AcmeFanSpeed);
        Assert.Equal("core-1", (await provider.GetRequiredKeyedService<ISnmpChannel>("core-1").GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0"));
        Assert.Equal("fan-2", provider.GetRequiredKeyedService<IFathomTargetNode>("fan-2").Target.Name);
        Assert.Equal(["fan-1", "fan-2"], (await provider.GetRequiredKeyedService<IFathomEnvironment>("lab")["dallas"].GetAsync(AcmeFanMib.AcmeFanTable)).Keys.Order());
        Assert.Equal(2, provider.GetRequiredService<FathomEnvironments>()["lab"]["dallas"].Count);
        Assert.Equal("chassis-7", await provider.GetRequiredKeyedService<AcmeFanMib.Client>("bench").GetAcmeFanChassisAsync());
    }

    /// <summary>
    /// The injection page's <c>appsettings.json</c>, read from the page as it stands and bound the way a host binds it —
    /// the configuration registered, then <c>AddFathom()</c> — composes the tree its code-first setup declares.
    /// </summary>
    [Fact]
    public async Task The_appsettings_example_on_the_injection_page_composes()
    {
        string page = await File.ReadAllTextAsync(Path.Combine(Repository.Root, "docfx", "articles", "how-to", "inject-devices.md"));
        string json = System.Text.RegularExpressions.Regex.Match(page, "```json\n(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        IConfiguration configuration = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();
        var services = new ServiceCollection();

        services.AddSingleton(configuration);
        services.AddFathom();
        await using ServiceProvider provider = services.BuildServiceProvider();
        FathomEnvironments environments = provider.GetRequiredService<FathomEnvironments>();

        Assert.Equal(["core-1", "fan-1", "fan-2"], environments.Targets.Select(node => node.Name).Order());
        Assert.Equal(["fan-1", "fan-2"], environments["lab"]["dallas"].Select(node => node.Name).Order());
    }

    /// <summary>A name means one device: one two targets in the tree share is refused, never guessed.</summary>
    [Fact]
    public async Task A_name_two_targets_share_is_refused()
    {
        await using ISnmpListener tray = FanTray();
        var services = new ServiceCollection();
        services.AddFathom(configuration => configuration.Environment("lab", lab => lab.Target("fan-1", tray.EndPoint.ToString())));

        services.AddSnmpClient<AcmeFanMib.Client>("fan-1", tray.EndPoint.ToString());
        await using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1"));
        Assert.Contains("fan-1", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>AddGrpcClient&lt;T&gt;("name", …)</c>'s shape, for many targets of one kind: keyed by its name, minted by the
    /// factory, decorated through the builder the verb returns, and injected by its type alone while it is the only one.
    /// </summary>
    [Fact]
    public async Task A_named_client_is_keyed_minted_by_the_factory_and_decorated_by_its_builder()
    {
        await using ISnmpListener tray = FanTray();
        var services = new ServiceCollection();

        services.AddSnmpClient<AcmeFanMib.Client>("fan-1", tray.EndPoint.ToString())
            .AddDecorator(channel => channel.AsReadOnly());
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        AcmeFanMib.Client keyed = provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1");
        AcmeFanMib.Client minted = provider.GetRequiredService<ISnmpChannelFactory>().Create<AcmeFanMib.Client>("fan-1");
        await using ISnmpChannel channel = minted.Channel;

        Assert.Equal("chassis-7", await keyed.GetAcmeFanChassisAsync());
        Assert.Equal(4200u, (await minted.GetAcmeFanEntryAsync(2, 5)).AcmeFanSpeed);
        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await minted.Channel.SetAsync([new Varbind(AcmeFanMib.AcmeFanChassis.Instance.ToOid(), SnmpValue.OctetString("x"u8.ToArray()))]).ToListAsync());
        Assert.Same(keyed, provider.GetRequiredService<AcmeFanMib.Client>());
    }

    /// <summary>A type says which device only while one was declared with it; otherwise the message says how to name one.</summary>
    [Theory]
    [InlineData(0, "no device was declared with it")]
    [InlineData(2, "2 devices were declared with it (fan-1, fan-2)")]
    public async Task A_client_by_type_alone_refuses_to_guess_the_device(int devices, string says)
    {
        var services = new ServiceCollection();
        services.AddSnmpClient<AcmeFanMib.Client>();
        for (int i = 1; i <= devices; i++) services.AddSnmpClient<AcmeFanMib.Client>($"fan-{i}", "127.0.0.1:1161");
        await using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<AcmeFanMib.Client>());

        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
        Assert.Contains("[FromKeyedServices(", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>What a varbind holds is looked up by its OID: the instance's object, or a message when nothing is above it.</summary>
    [Fact]
    public void An_oid_indexes_the_mib()
    {
        Assert.Equal("ifInOctets", SnmpMib.Default[Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")].Name);
        Assert.Throws<KeyNotFoundException>(() => SnmpMib.Default[Oid.Parse("2.99.1")]);
    }

    /// <summary>
    /// An untyped read names with the MIB of what it runs on — here a client, whose names include its module — so a table
    /// or an object written as a string resolves with no MIB passed. If every caller had to pass the MIB the source
    /// already has, the source should know it.
    /// </summary>
    [Fact]
    public async Task An_untyped_read_on_a_client_names_with_the_clients_mib()
    {
        await using ISnmpListener tray = FanTray();
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = tray.EndPoint }, exchange, new BerSnmpCodec());
        var fans = new AcmeFanMib.Client(channel);

        SnmpTable table = await fans.GetTableAsync("acmeFanTable");
        SnmpVariableSet read = await fans.GetVariablesAsync(["acmeFanChassis.0"]);

        Assert.Equal(4200u, Assert.Single(table).Get<uint>("acmeFanSpeed"));
        Assert.Equal("chassis-7", read.Get<string>("acmeFanChassis.0"));
    }

    /// <summary>A channel that says whether it was disposed: the witness the ownership fact reads.</summary>
    private sealed class DisposalWitness(ISnmpChannel inner) : SnmpChannelDecorator(inner)
    {
        public bool Disposed { get; private set; }

        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return base.DisposeAsync();
        }
    }

    /// <summary>The standard modules ship their clients, as they ship their types.</summary>
    [Fact]
    public async Task The_standard_modules_ship_their_clients()
    {
        await using ISnmpListener agent = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default).Serve();
        await using var exchange = new UdpSnmpExchange();

        await using var channel = new SnmpChannel(new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint }, exchange, new BerSnmpCodec());
        var system = new SnmpV2Mib.Client(channel);

        Assert.Equal("core-1", await system.GetSysNameAsync());
        Assert.Same(SnmpV2Mib.Module, SnmpV2Mib.Client.Definition);
    }
}
