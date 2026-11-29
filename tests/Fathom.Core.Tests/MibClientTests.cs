// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Core.Tests.Compiled;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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
    private static ISnmpListener FanTray() => SnmpVariableSet.From(
    [
        new Varbind(AcmeFanMib.AcmeFanChassis.Instance.ToOid(), SnmpValue.OctetString("chassis-7"u8.ToArray())),
        new Varbind(AcmeFanMib.AcmeFanSpeed.Oid.Concat(Fan), SnmpValue.Gauge32(4200)),
        new Varbind(AcmeFanMib.AcmeFanHealthy.Oid.Concat(Fan), SnmpValue.Integer(2)),
        new Varbind(Oid.Parse("1.3.6.1.4.1.99999.9.0"), SnmpValue.OctetString("rev-b"u8.ToArray())),
    ], SnmpMib.Default).Serve();

    [Fact]
    public async Task A_client_built_by_hand_reads_its_module_as_methods_and_names_what_arrives()
    {
        await using ISnmpListener tray = FanTray();
        await using var exchange = new UdpSnmpExchange();

        await using var fans = new AcmeFanMib.Client(new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = tray.EndPoint }, exchange, new BerSnmpCodec()));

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
        await using var fans = new AcmeFanMib.Client(new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = tray.EndPoint }, exchange, new BerSnmpCodec()));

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

        await using var fans = new AcmeFanMib.Client(channel);
        List<string> walked = await fans.WalkAsync("1.3.6.1.4.1.99999").Select(sample => sample.Object.Name).ToListAsync();

        Assert.Contains("acmeFanSpeed.2.5", walked);                                                 // the client's module
        Assert.Contains("acmeBoardRevision.0", walked);                                              // what the channel knew
    }

    /// <summary>
    /// <c>AddHttpClient&lt;TodoService&gt;</c>'s shape: one verb registers the client by its type, configured under its
    /// module's name in <c>Channels</c> (so a file can say where it is), and the container's MIB learns the module.
    /// </summary>
    [Fact]
    public async Task A_container_registers_a_client_by_type_under_its_module_name()
    {
        await using ISnmpListener tray = FanTray();
        var services = new ServiceCollection();

        services.AddSnmpClient<AcmeFanMib.Client>(target => target.Address = tray.EndPoint.ToString());
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        AcmeFanMib.Client fans = provider.GetRequiredService<AcmeFanMib.Client>();

        Assert.Equal("chassis-7", await fans.GetAcmeFanChassisAsync());
        Assert.Contains("ACME-FAN-MIB", provider.GetRequiredService<IOptions<FathomConfiguration>>().Value.Channels.Keys);
        Assert.Equal("acmeFanSpeed.2.5", provider.GetRequiredService<SnmpMib>().Describe(AcmeFanMib.AcmeFanSpeed.Oid.Concat(Fan)));
    }

    /// <summary>
    /// <c>AddGrpcClient&lt;T&gt;("name", …)</c>'s shape, for many targets of one kind: keyed by its name, minted by the
    /// factory, and decorated through the builder the verb returns — never injected by its bare type.
    /// </summary>
    [Fact]
    public async Task A_named_client_is_keyed_minted_by_the_factory_and_decorated_by_its_builder()
    {
        await using ISnmpListener tray = FanTray();
        var services = new ServiceCollection();

        services.AddSnmpClient<AcmeFanMib.Client>("fan-1", target => target.Address = tray.EndPoint.ToString())
            .AddDecorator(channel => channel.AsReadOnly());
        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        AcmeFanMib.Client keyed = provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1");
        AcmeFanMib.Client minted = provider.GetRequiredService<ISnmpChannelFactory>().Create<AcmeFanMib.Client>("fan-1");

        Assert.Equal("chassis-7", await keyed.GetAcmeFanChassisAsync());
        Assert.Equal(4200u, (await minted.GetAcmeFanEntryAsync(2, 5)).AcmeFanSpeed);
        await Assert.ThrowsAsync<SnmpRefusedException>(async () => await minted.SetAsync([new Varbind(AcmeFanMib.AcmeFanChassis.Instance.ToOid(), SnmpValue.OctetString("x"u8.ToArray()))]).ToListAsync());
        Assert.Null(provider.GetService<AcmeFanMib.Client>());
    }

    /// <summary>The standard modules ship their clients, as they ship their types.</summary>
    [Fact]
    public async Task The_standard_modules_ship_their_clients()
    {
        await using ISnmpListener agent = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default).Serve();
        await using var exchange = new UdpSnmpExchange();

        await using var system = new SnmpV2Mib.Client(new SnmpChannel(new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint }, exchange, new BerSnmpCodec()));

        Assert.Equal("core-1", await system.GetSysNameAsync());
        Assert.Same(SnmpV2Mib.Module, SnmpV2Mib.Client.Definition);
    }
}
