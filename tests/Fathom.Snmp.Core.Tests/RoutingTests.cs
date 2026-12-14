// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Routing neighbours are a query too.</b> A router reports who it talks routing to -- its OSPF neighbours (OSPF-MIB),
/// BGP peers (BGP4-MIB) and IS-IS adjacencies (ISIS-MIB) -- and a <c>Discover</c> of <c>ospf://</c>, <c>bgp://</c> or
/// <c>isis://</c> follows them the way <c>lldp://</c> follows the cables: bounded by <c>Networks</c>, one target per
/// router id, and never a second time for a router the tree already holds.
/// </summary>
public sealed class RoutingTests
{
    private static readonly OspfNeighbor[] NoOspf = [];
    private static readonly BgpPeer[] NoBgp = [];
    private static readonly IsisAdjacency[] NoIsis = [];

    private sealed record OspfNeighbor(string Address, int AddressLess, string RouterId, OspfMib.OspfNbrStateValue State);

    private sealed record BgpPeer(string Address, string Identifier, Bgp4Mib.BgpPeerStateValue State, int RemoteAs);

    private sealed record IsisAdjacency(byte[] SystemId, IsisMib.IsisISAdjStateValue State, params string[] Addresses);

    // A router as the three routing MIBs describe it: its own router id (the same to OSPF and BGP, and the IS-IS system id
    // made from it the usual way), and who it talks each protocol to.
    private static SnmpVariableSet Router(string name, string routerId, OspfNeighbor[] ospf, BgpPeer[] bgp, IsisAdjacency[] isis)
    {
        IPAddress id = IPAddress.Parse(routerId);
        SnmpVariableSet router = IdentityTests.Twin(name, OspfMib.Module.Identity!.Value).With(SnmpVariableSet.From(
        [
            new Varbind(OspfMib.OspfRouterId.Instance.ToOid(), SnmpValue.IpAddress(id)),
            new Varbind(Bgp4Mib.BgpIdentifier.Instance.ToOid(), SnmpValue.IpAddress(id)),
            new Varbind(Bgp4Mib.BgpLocalAs.Instance.ToOid(), SnmpValue.Integer(64512)),
            new Varbind(IsisMib.IsisSysID.Instance.ToOid(), SnmpValue.OctetString(SystemId(id))),
        ]));
        if (ospf.Length > 0)
        {
            router = router.With(SnmpVariableSet.From(ospf.Select(n => new OspfMib.OspfNbrEntry
            {
                Index = Oid.Parse($"{n.Address}.{n.AddressLess}"),
                OspfNbrIpAddr = IPAddress.Parse(n.Address),
                OspfNbrAddressLessIndex = n.AddressLess,
                OspfNbrRtrId = IPAddress.Parse(n.RouterId),
                OspfNbrState = n.State,
            }).ToArray()));
        }

        if (bgp.Length > 0)
        {
            router = router.With(SnmpVariableSet.From(bgp.Select(p => new Bgp4Mib.BgpPeerEntry
            {
                Index = Oid.Parse(p.Address),
                BgpPeerIdentifier = IPAddress.Parse(p.Identifier),
                BgpPeerState = p.State,
                BgpPeerRemoteAddr = IPAddress.Parse(p.Address),
                BgpPeerRemoteAs = p.RemoteAs,
            }).ToArray()));
        }

        for (int i = 0; i < isis.Length; i++)
        {
            string adjacency = $"1.{i + 1}";
            router = router.With(SnmpVariableSet.From(
            [
                new Varbind(IsisMib.IsisISAdjState.Oid.Concat(Oid.Parse(adjacency)), SnmpValue.Integer((long)isis[i].State)),
                new Varbind(IsisMib.IsisISAdjNeighSysID.Oid.Concat(Oid.Parse(adjacency)), SnmpValue.OctetString(isis[i].SystemId)),
            ]));
            router = router.With(SnmpVariableSet.From(isis[i].Addresses.Select((a, j) => new IsisMib.IsisISAdjIPAddrEntry
            {
                Index = Oid.Parse($"{adjacency}.{j + 1}"),
                IsisISAdjIPAddrType = IPAddress.Parse(a).AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? IsisMib.InetAddressType.Ipv6 : IsisMib.InetAddressType.Ipv4,
                IsisISAdjIPAddrAddress = IPAddress.Parse(a),
            }).ToArray()));
        }

        return router;
    }

    // 10.255.0.2 -> 0102.5500.0002: each octet as three decimal digits, the twelve digits read as six bytes of hex.
    private static byte[] SystemId(IPAddress id)
        => Convert.FromHexString(string.Concat(id.GetAddressBytes().Select(b => b.ToString("D3", System.Globalization.CultureInfo.InvariantCulture))));

    private static IConfigurationSection Section(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("Fathom");

    /// <summary>
    /// One router's neighbours, every protocol, every state: who each is (a router id, an IS-IS system id as routers
    /// print it), where the protocol reaches it, the state in the MIB's own word, and whether it is up.
    /// </summary>
    [Fact]
    public async Task A_router_reports_its_OSPF_neighbours_BGP_peers_and_IS_IS_adjacencies()
    {
        await using ISnmpListener a = Router("core-1", "10.255.0.1",
            [new("10.40.0.2", 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full), new("0.0.0.0", 7, "10.255.0.9", OspfMib.OspfNbrStateValue.Init)],
            [new("10.255.0.2", "10.255.0.2", Bgp4Mib.BgpPeerStateValue.Established, 64512), new("198.51.100.1", "0.0.0.0", Bgp4Mib.BgpPeerStateValue.Active, 64501)],
            [new(SystemId(IPAddress.Parse("10.255.0.2")), IsisMib.IsisISAdjStateValue.Up, "fe80::2", "10.40.0.2")]).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", a.EndPoint.ToString())));

        IReadOnlyList<SnmpRoutingNeighbor> neighbors = await context.Environments["lab"].Targets["core-1"].RoutingNeighborsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
        [
            new SnmpRoutingNeighbor("core-1", SnmpRoutingProtocol.Ospf, "10.255.0.9", null, "init", false, null),          // unnumbered: no address, and not up yet
            new SnmpRoutingNeighbor("core-1", SnmpRoutingProtocol.Ospf, "10.255.0.2", IPAddress.Parse("10.40.0.2"), "full", true, null),
            new SnmpRoutingNeighbor("core-1", SnmpRoutingProtocol.Bgp, "10.255.0.2", IPAddress.Parse("10.255.0.2"), "established", true, 64512),
            new SnmpRoutingNeighbor("core-1", SnmpRoutingProtocol.Bgp, null, IPAddress.Parse("198.51.100.1"), "active", false, 64501),   // never opened: no identifier
            new SnmpRoutingNeighbor("core-1", SnmpRoutingProtocol.Isis, "0102.5500.0002", IPAddress.Parse("10.40.0.2"), "up", true, null),  // IPv4, not the link-local
        ], neighbors);
        Assert.Equal("core-1 -> bgp 10.255.0.2 (established)", neighbors[2].ToString());
    }

    /// <summary>One protocol asked is that protocol's neighbours alone; a device that runs no routing protocol has none.</summary>
    [Fact]
    public async Task One_protocol_is_read_alone_and_a_device_without_routing_has_no_neighbours()
    {
        await using ISnmpListener a = Router("core-1", "10.255.0.1",
            [new("10.40.0.2", 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full)],
            [new("10.255.0.2", "10.255.0.2", Bgp4Mib.BgpPeerStateValue.Established, 64512)], NoIsis).Serve();
        await using ISnmpListener printer = IdentityTests.Twin("printer", IfMib.Module.Identity!.Value).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab
            .Target("core-1", a.EndPoint.ToString())
            .Target("printer", printer.EndPoint.ToString())));

        SnmpRoutingNeighbor peer = Assert.Single(await context.Environments["lab"].Targets["core-1"].RoutingNeighborsAsync(SnmpRoutingProtocol.Bgp, TestContext.Current.CancellationToken));
        Assert.Equal(SnmpRoutingProtocol.Bgp, peer.Protocol);
        Assert.Empty(await context.Environments["lab"].Targets["printer"].RoutingNeighborsAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// <b>Follow the routing.</b> A <c>Discover</c> of <c>ospf://</c> makes the seed's OSPF neighbours targets at the
    /// address OSPF speaks to them on -- the ones that are neighbours: one stuck in <c>init</c> is not followed.
    /// </summary>
    [Fact]
    public async Task Exploring_OSPF_from_a_seed_makes_its_neighbours_targets()
    {
        await using ISnmpListener b = Router("core-2", "10.255.0.2", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1",
            [new(b.EndPoint.Address.ToString(), 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full), new("127.0.0.9", 0, "10.255.0.9", OspfMib.OspfNbrStateValue.Init)],
            NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                "Discover": { "Service": "ospf://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{b.EndPoint.Port}} }, "Tags": { "found": "by-ospf" } } } } } }
            """));

        Assert.Equal(2, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
        SnmpTarget found = Assert.Single(root.Targets.Select(node => node.Target), target => target.Name != "core-1");
        Assert.Equal(b.EndPoint, found.ResolvedEndPoint);
        Assert.Equal("by-ospf", found.Tag("found"));
        Assert.Equal("core-2", await root["lab"].Targets[found.Name].GetValueAsync(SnmpV2Mib.SysName, TestContext.Current.CancellationToken));
    }

    /// <summary>An OSPF neighbour on an unnumbered link has no address of its own there, and is reached at its router id.</summary>
    [Fact]
    public async Task An_unnumbered_OSPF_neighbour_is_reached_at_its_router_id()
    {
        await using ISnmpListener b = Router("core-2", "127.0.0.1", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new("0.0.0.0", 3, "127.0.0.1", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                "Discover": { "Service": "ospf://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """));

        Assert.Equal(2, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(root.Targets, node => Equals(node.Target.ResolvedEndPoint, b.EndPoint));
    }

    /// <summary>
    /// <b>Only an established BGP session is a peer to follow, and only inside the Networks.</b> An eBGP peer is a router
    /// in somebody else's company: it lands outside, and is said; a peer that never came up names an address somebody once
    /// typed, and is not followed at all.
    /// </summary>
    [Fact]
    public async Task Exploring_BGP_follows_established_peers_inside_the_Networks()
    {
        await using ISnmpListener b = Router("core-2", "10.255.0.2", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", NoOspf,
            [
                new(b.EndPoint.Address.ToString(), "10.255.0.2", Bgp4Mib.BgpPeerStateValue.Established, 64512),
                new("192.0.2.1", "192.0.2.1", Bgp4Mib.BgpPeerStateValue.Established, 64500),
                new("127.0.0.3", "0.0.0.0", Bgp4Mib.BgpPeerStateValue.Active, 64512),
            ], NoIsis).Serve();
        await using FathomContext context = FathomContext.From(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                "Discover": { "Service": "bgp://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """), services => Microsoft.Extensions.DependencyInjection.FakeLoggerServiceCollectionExtensions.AddFakeLogging(services));
        var log = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.Logging.Testing.FakeLogCollector>(context.Services);

        Assert.Equal(2, await context.Environments.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(context.Environments.Targets, node => Equals(node.Target.ResolvedEndPoint, b.EndPoint));
        Assert.Contains(log.GetSnapshot(), record => record.Message.Contains("192.0.2.1", StringComparison.Ordinal) && record.Message.Contains("bgp://core-1", StringComparison.Ordinal));
        Assert.DoesNotContain(log.GetSnapshot(), record => record.Message.Contains("127.0.0.3", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>A router the tree already holds is the router it is</b>, whatever address a neighbour reaches it at: its own
    /// router id says so. Held as <c>edge</c> at its management address, core-2 is not discovered again at the link
    /// address core-1's OSPF table names it by.
    /// </summary>
    [Fact]
    public async Task A_router_held_under_another_name_and_address_is_recognised_by_its_router_id()
    {
        await using ISnmpListener b = Router("core-2", "10.255.0.2", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new("127.0.0.42", 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" }, { "Name": "edge", "Address": "{{b.EndPoint}}" } ],
                "Discover": { "Service": "ospf://core-1", "Networks": [ "127.0.0.0/8" ] } } } } }
            """));

        Assert.Equal(2, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(["core-1", "edge"], root.Targets.Select(node => node.Target.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>Two seeds that each talk OSPF to one new router, on two links of its, discover it once: one target per router id.</summary>
    [Fact]
    public async Task Two_seeds_hearing_one_new_router_on_two_links_discover_it_once()
    {
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new("127.0.0.31", 0, "10.255.0.3", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using ISnmpListener b = Router("core-2", "10.255.0.2", [new("127.0.0.32", 0, "10.255.0.3", OspfMib.OspfNbrStateValue.TwoWay)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" }, { "Name": "core-2", "Address": "{{b.EndPoint}}" } ],
                "Discover": { "Service": "ospf://*", "Networks": [ "127.0.0.0/8" ] } } } } }
            """));

        Assert.Equal(3, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// An IS-IS adjacency is reached at the address it reports, IPv4 first and never a link-local one, which reaches it
    /// only through the interface it was heard on.
    /// </summary>
    [Fact]
    public async Task Exploring_IS_IS_reaches_an_adjacency_at_its_address()
    {
        await using ISnmpListener b = Router("core-2", "10.255.0.2", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", NoOspf, NoBgp,
            [
                new(SystemId(IPAddress.Parse("10.255.0.2")), IsisMib.IsisISAdjStateValue.Up, "fe80::2", b.EndPoint.Address.ToString()),
                new(SystemId(IPAddress.Parse("10.255.0.8")), IsisMib.IsisISAdjStateValue.Down, "127.0.0.8"),
            ]).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                "Discover": { "Service": "isis://core-1", "Networks": [ "127.0.0.0/8", "fe80::/10" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """));

        Assert.Equal(2, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(root.Targets, node => Equals(node.Target.ResolvedEndPoint, b.EndPoint));
    }

    /// <summary>Every neighbour source states where it may discover into: a routing source naming no network is refused where it is written, as an LLDP one is.</summary>
    /// <param name="service">The source.</param>
    [Theory]
    [InlineData("ospf://core-1")]
    [InlineData("bgp://*")]
    [InlineData("ISIS://core-1")]
    public void A_routing_source_naming_no_network_is_refused_when_the_configuration_binds(string service)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "127.0.0.1:161" } ],
                "Discover": { "Service": "{{service}}" } } } } }
            """)));

        Assert.Contains("Discover:Networks", refused.Message, StringComparison.Ordinal);
        Assert.Contains(service, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The schemes round-trip through their protocol, in any case, and nothing else is one.</summary>
    [Fact]
    public void The_routing_schemes_name_their_protocols()
    {
        Assert.Equal(["ospf://", "bgp://", "isis://"], SnmpRouting.Protocols.Select(SnmpRouting.Scheme));
        Assert.True(SnmpRouting.TryParseScheme("BGP://core-1", out SnmpRoutingProtocol bgp));
        Assert.Equal(SnmpRoutingProtocol.Bgp, bgp);
        Assert.False(SnmpRouting.TryParseScheme("lldp://core-1", out _));
        Assert.True(FathomEnvironments.IsNeighborSource("lldp://core-1"));
        Assert.True(FathomEnvironments.IsNeighborSource("isis://*"));
        Assert.False(FathomEnvironments.IsNeighborSource("10.0.0.0/24"));
    }
}
