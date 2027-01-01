// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.NetworkInformation;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A scope's targets from a device's ARP table.</b> <c>Discover: arp://core-1</c> makes the machines core-1 has talked to
/// targets, inside the networks the source names, as <c>lldp://core-1</c> does with the ones it is cabled to.
/// </summary>
public sealed class ArpDiscoveryTests
{
    private const string Everywhere = """ "Networks": [ "0.0.0.0/0", "::/0" ] """;

    private static Oid Index(string address)
    {
        byte[] octets = IPAddress.Parse(address).GetAddressBytes();
        return Oid.Parse($"{(octets.Length == 4 ? 1 : 2)}.{octets.Length}.{string.Join('.', octets)}");
    }

    private static IpMib.IpNetToPhysicalEntry Row(
        string address, string hardware, IpMib.IpNetToPhysicalTypeValue type = IpMib.IpNetToPhysicalTypeValue.Dynamic, IpMib.IpNetToPhysicalStateValue state = IpMib.IpNetToPhysicalStateValue.Reachable)
        => new() { Index = Oid.Parse($"1.{Index(address)}"), IpNetToPhysicalPhysAddress = PhysicalAddress.Parse(hardware), IpNetToPhysicalType = type, IpNetToPhysicalState = state };

    // A router: what it is, and who it has talked to.
    private static SnmpVariableSet Router(string name, params IpMib.IpNetToPhysicalEntry[] rows)
        => IdentityTests.Twin(name, IpMib.Module.Identity!.Value).With(SnmpVariableSet.From(rows));

    private static SnmpVariableSet Owns(params string[] addresses)
        => SnmpVariableSet.From([.. addresses.Select(address => new IpMib.IpAddressEntry { Index = Index(address), IpAddressIfIndex = 1 })]);

    private static IConfigurationSection Section(string environments)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes($$"""{ "Fathom": { "Environments": {{environments}} } }"""))).Build().GetSection("Fathom");

    private static string[] Names(IFathomScope scope) => [.. scope.Select(node => node.Target.Name).Order(StringComparer.Ordinal)];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Every machine in the seed's table becomes a target, spoken to with the block's words; the one that is an agent answers through the tree.</summary>
    [Fact]
    public async Task Exploring_from_a_seed_makes_the_machines_in_its_ARP_table_targets()
    {
        await using ISnmpListener b = IdentityTests.Twin("core-2").Serve();
        await using ISnmpListener a = Router("core-1", Row(b.EndPoint.Address.ToString(), "001A2B000002"), Row("10.40.0.9", "001A2B000009")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "arp://core-1", {{Everywhere}}, "Channel": { "Port": {{b.EndPoint.Port}} }, "Tags": { "found": "by-arp" } } } }
            """));
        Assert.Single(root.Targets);

        Assert.Equal(3, await root.ExploreAsync(cancellationToken: Cancel));

        IFathomTargetNode found = Assert.Single(root.Targets, node => b.EndPoint.Equals(node.Target.ResolvedEndPoint));
        Assert.Equal("by-arp", found.Target.Tag("found"));
        Assert.Equal("core-2", await found.GetAsync(SnmpV2Mib.SysName, Cancel));
        Assert.Single(root.Targets, node => node.Target.ResolvedEndPoint?.Address.ToString() == "10.40.0.9");       // an agent or not
    }

    /// <summary>
    /// A row is a machine when a hardware address answered for it. The device's own addresses, the entries nobody answered,
    /// the group and broadcast ones and the link-local ones are none.
    /// </summary>
    [Fact]
    public async Task Only_the_rows_that_name_a_machine_are_targets()
    {
        await using ISnmpListener a = Router("core-1",
            Row("10.40.0.1", "001A2B000001", IpMib.IpNetToPhysicalTypeValue.Local),
            Row("10.40.0.3", "001A2B000003", IpMib.IpNetToPhysicalTypeValue.Invalid),
            Row("10.40.0.4", "001A2B000004", state: IpMib.IpNetToPhysicalStateValue.Incomplete),
            Row("10.40.0.5", "001A2B000005", state: IpMib.IpNetToPhysicalStateValue.Invalid),
            Row("10.40.0.6", ""),
            Row("10.40.0.7", "000000000000"),
            Row("10.40.0.255", "FFFFFFFFFFFF", IpMib.IpNetToPhysicalTypeValue.Static),
            Row("224.0.0.22", "01005E000016", IpMib.IpNetToPhysicalTypeValue.Static),
            Row("fe80::1", "001A2B000008"),
            Row("ff02::1", "333300000001"),
            Row("10.40.0.9", "001A2B000009", state: IpMib.IpNetToPhysicalStateValue.Stale)).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } }, "Discover": { "Service": "arp://core-1", {{Everywhere}} } } }
            """));

        await root.ExploreAsync(cancellationToken: Cancel);

        Assert.Equal(["10.40.0.9", "core-1"], Names(root));
    }

    /// <summary>
    /// A machine with IPv4 and IPv6 is one target, at its IPv4 address; one with several IPv6 addresses is one target. Two IPv4
    /// addresses behind one hardware address are two machines: a router answers ARP for others.
    /// </summary>
    [Fact]
    public async Task A_machine_on_both_families_is_one_target()
    {
        await using ISnmpListener a = Router("core-1",
            Row("10.40.0.9", "001A2B000009"), Row("2001:db8::9", "001A2B000009"),
            Row("2001:db8::a", "001A2B00000A"), Row("2001:db8::1:a", "001A2B00000A"),
            Row("10.40.0.20", "001A2B0000FF"), Row("10.40.0.21", "001A2B0000FF")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } }, "Discover": { "Service": "arp://core-1", {{Everywhere}} } } }
            """));

        await root.ExploreAsync(cancellationToken: Cancel);

        Assert.Equal(["10.40.0.20", "10.40.0.21", "10.40.0.9", "[2001:db8::a]", "core-1"], Names(root));
    }

    /// <summary>An older device keeps its table in <c>ipNetToMediaTable</c>, and some keep only IPv6 in the newer one: both are read.</summary>
    [Fact]
    public async Task An_older_device_s_table_is_read_too()
    {
        static IpMib.IpNetToMediaEntry Older(string address, IpMib.IpNetToMediaTypeValue type)
            => new() { Index = Oid.Parse($"1.{address}"), IpNetToMediaPhysAddress = PhysicalAddress.Parse("001A2B000009"), IpNetToMediaType = type };
        await using ISnmpListener a = Router("core-1", Row("2001:db8::a", "001A2B00000A"))
            .With(SnmpVariableSet.From([Older("10.40.0.9", IpMib.IpNetToMediaTypeValue.Dynamic), Older("10.40.0.10", IpMib.IpNetToMediaTypeValue.Invalid)])).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } }, "Discover": { "Service": "arp://core-1", {{Everywhere}} } } }
            """));

        await root.ExploreAsync(cancellationToken: Cancel);

        Assert.Equal(["10.40.0.9", "[2001:db8::a]", "core-1"], Names(root));
    }

    /// <summary>A machine in none of the source's networks is not made a target, and the log says which were left.</summary>
    [Fact]
    public async Task A_machine_in_none_of_the_Networks_is_left_and_said()
    {
        await using ISnmpListener a = Router("core-1", Row("10.40.0.9", "001A2B000009"), Row("203.0.113.9", "001A2B000010")).Serve();
        await using FathomHost fathom = FathomHost.From(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } }, "Discover": { "Service": "arp://core-1", "Networks": [ "10.40.0.0/24" ] } } }
            """), services => services.AddFakeLogging());

        await fathom.Environments.ExploreAsync(cancellationToken: Cancel);

        Assert.Equal(["10.40.0.9", "core-1"], Names(fathom.Environments));
        FakeLogRecord said = Assert.Single(fathom.Services.GetRequiredService<FakeLogCollector>().GetSnapshot(), r => r.Id.Id == 1034);
        Assert.Contains("203.0.113.9", said.Message, StringComparison.Ordinal);
        Assert.Contains("arp://core-1", said.Message, StringComparison.Ordinal);
    }

    /// <summary>An ARP table says nothing of how wide it reaches, so a source that names no network is refused where it is written.</summary>
    [Fact]
    public void A_source_naming_no_network_is_refused_when_the_configuration_binds()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomEnvironments.Build(Section("""
            { "lab": { "Targets": { "core-1": { "Address": "127.0.0.1:161" } }, "Discover": { "Service": "arp://core-1" } } }
            """)));

        Assert.Contains("Discover:Networks", refused.Message, StringComparison.Ordinal);
        Assert.Contains("arp://core-1", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A device the environment holds is known by every address it says is its own, the seed's own among them.</summary>
    [Fact]
    public async Task A_device_already_held_is_recognised_by_any_of_its_own_addresses()
    {
        await using ISnmpListener b = IdentityTests.Twin("core-2").With(Owns("10.40.0.2", "10.41.0.2")).Serve();
        await using ISnmpListener a = Router("core-1", Row("10.40.0.1", "001A2B000001"), Row("10.41.0.2", "001A2B000002"), Row("10.40.0.9", "001A2B000009"))
            .With(SnmpVariableSet.From([new IpMib.IpAddrEntry { Index = Oid.Parse("10.40.0.1"), IpAdEntAddr = IPAddress.Parse("10.40.0.1") }])).Serve();   // as an older agent says it
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "core-2": { "Address": "{{b.EndPoint}}" } },
                "Discover": { "Service": "arp://*", {{Everywhere}} } } }
            """));

        await root.ExploreAsync(cancellationToken: Cancel);

        Assert.Equal(["10.40.0.9", "core-1", "core-2"], Names(root));
    }

    /// <summary>A new device in the table at two of its addresses is one target, once it has said both are its own.</summary>
    [Fact]
    public async Task A_found_device_with_two_addresses_settles_on_one()
    {
        await using ISnmpListener b = IdentityTests.Twin("core-2").With(Owns("127.0.0.1", "127.0.0.7")).Serve();
        await using ISnmpListener a = Router("core-1", Row("127.0.0.1", "001A2B000002"), Row("127.0.0.7", "001A2B000002")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "arp://core-1", {{Everywhere}}, "Channel": { "Port": {{b.EndPoint.Port}}, "Timeout": "00:00:00.5", "Retries": 0 } } } }
            """));

        Assert.Equal(3, await root.ExploreAsync(cancellationToken: Cancel));
        Assert.Equal(2, await root.ExploreAsync(cancellationToken: Cancel));
        Assert.Equal(2, await root.ExploreAsync(cancellationToken: Cancel));
        Assert.Single(root.Targets, node => b.EndPoint.Equals(node.Target.ResolvedEndPoint));
    }

    /// <summary>
    /// <b>One seed, divided by network.</b> Two scopes name one router and take a network of it each, and another environment
    /// has a router of the same name: each scope gets its own machines and nobody else's.
    /// </summary>
    [Fact]
    public async Task Scopes_naming_one_seed_each_take_their_own_networks()
    {
        await using ISnmpListener a = Router("core-1", Row("10.40.0.9", "001A2B000009"), Row("10.50.0.9", "001A2B000010")).Serve();
        await using ISnmpListener other = Router("core-1", Row("10.40.0.9", "001A2B000011")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "acme": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } }, "Scopes": {
                "floor": { "Discover": { "Service": "arp://core-1", "Networks": [ "10.40.0.0/24" ] } },
                "hall": { "Discover": { "Service": "arp://core-1", "Networks": [ "10.50.0.0/24" ] } } } },
              "globex": { "Targets": { "core-1": { "Address": "{{other.EndPoint}}" } },
                "Discover": { "Service": "arp://core-1", "Networks": [ "10.0.0.0/8" ] } } }
            """));

        await root.ExploreAsync(cancellationToken: Cancel);

        Assert.Equal(["10.40.0.9"], Names(root["acme"]["floor"]));
        Assert.Equal(["10.50.0.9"], Names(root["acme"]["hall"]));
        Assert.Equal(["10.40.0.9", "core-1"], Names(root["globex"]));       // the same address in another address space is another device
    }

    /// <summary>A device two sources hear is found by one of them, pass after pass.</summary>
    [Fact]
    public async Task A_device_two_sources_hear_is_found_once_and_stays()
    {
        await using ISnmpListener a = Router("core-1", Row("10.40.0.9", "001A2B000009")).Serve();
        await using ISnmpListener b = Router("core-2", Row("10.40.0.9", "001A2B000009")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "core-2": { "Address": "{{b.EndPoint}}" } }, "Scopes": {
                "one": { "Discover": { "Service": "arp://core-1", {{Everywhere}}, "Channel": { "Timeout": "00:00:00.2", "Retries": 0 } } },
                "two": { "Discover": { "Service": "arp://core-2", {{Everywhere}}, "Channel": { "Timeout": "00:00:00.2", "Retries": 0 } } } } } }
            """));

        for (int pass = 0; pass < 3; pass++)
        {
            await root.ExploreAsync(cancellationToken: Cancel);
            Assert.Equal(["10.40.0.9", "core-1", "core-2"], Names(root));
        }
    }

    /// <summary>A seed that does not answer says nothing about what is behind it: what it gave before stands. What it no longer has, leaves.</summary>
    [Fact]
    public async Task What_a_seed_gave_stands_while_it_is_dark_and_leaves_when_its_table_forgets_it()
    {
        ISnmpListener a = Router("core-1", Row("127.0.0.8", "001A2B000008"), Row("127.0.0.9", "001A2B000009")).Serve();
        IPEndPoint at = a.EndPoint;
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "lab": { "Timeout": "00:00:00.3", "Retries": 0, "Targets": { "core-1": { "Address": "{{at}}" } }, "Discover": { "Service": "arp://core-1", {{Everywhere}} } } }
            """));
        Assert.Equal(3, await root.ExploreAsync(cancellationToken: Cancel));

        await a.DisposeAsync();
        Assert.Equal(3, await root.ExploreAsync(cancellationToken: Cancel));

        await using ISnmpListener again = Router("core-1", Row("127.0.0.9", "001A2B000009")).Serve(at);
        await root.ExploreAsync(cancellationToken: Cancel);
        Assert.Equal(["127.0.0.9", "core-1"], Names(root));
    }
}
