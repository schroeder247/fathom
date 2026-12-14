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

    /// <summary>
    /// <b>A router found by following the routing is a target like any other.</b> Its row is its Discover block, settled
    /// through the same cascade as a declared one: the environment's variables reach it, and a policy that selects on
    /// what a device said it implements reaches it once the next pass has asked it.
    /// </summary>
    [Fact]
    public async Task A_router_found_by_its_neighbours_is_shaped_by_the_policies_and_variables_like_any_target()
    {
        await using ISnmpListener b = Router("core-2", "10.255.0.2", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new(b.EndPoint.Address.ToString(), 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": {
                "Policies": { "routers": { "When": "Implements(\"OSPF-MIB\")", "Set": { "Retries": 4 } } },
                "Environments": { "lab": {
                  "Variables": [ { "OidPrefix": "system" } ],
                  "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                  "Discover": { "Service": "ospf://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """));

        await root.ExploreAsync(hops: 2, cancellationToken: TestContext.Current.CancellationToken);       // the second pass asks what it is

        IFathomTargetNode found = Assert.Single(root.Targets, node => Equals(node.Target.ResolvedEndPoint, b.EndPoint));
        Assert.Equal(4, found.Target.Retries);
        Assert.Equal(["1.3.6.1.2.1.1"], found.Variables.Select(branch => branch.Branch.Oid.ToString()));
    }

    /// <summary>
    /// <b>The branches a configuration reads its devices for do not decide what the SDK may ask them.</b> With
    /// <c>Variables: [ifTable]</c> every read of the caller's keeps to ifTable; identify, a device's routing neighbours and
    /// an exploration read the device whole -- where they read through the branches, and the tree identified nothing,
    /// heard no neighbour and found no router.
    /// </summary>
    [Fact]
    public async Task Variables_that_name_one_table_leave_identify_neighbours_and_exploration_whole()
    {
        await using ISnmpListener b = Router("core-2", "10.255.0.2", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new(b.EndPoint.Address.ToString(), 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Variables": [ { "OidPrefix": "ifTable" } ],
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                "Discover": { "Service": "ospf://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """));
        IFathomTargetNode core1 = root["lab"].Targets["core-1"];

        Assert.Empty(await core1.GetAsync([SnmpV2Mib.SysName], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));   // the caller's read keeps to ifTable
        Assert.Equal(1, await root.IdentifyAsync(TestContext.Current.CancellationToken));
        Assert.Single(await core1.RoutingNeighborsAsync(SnmpRoutingProtocol.Ospf, TestContext.Current.CancellationToken));
        Assert.Equal(2, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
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

    /// <summary>
    /// <b>Two sources that reach one router at two addresses keep one copy of it, pass after pass.</b> OSPF reaches it at
    /// one address, BGP at another (in the field, a link address and a loopback). Each copy says who it is, so were each
    /// source to count the other's copy as held, each would drop its own and the router would come and go on alternate
    /// passes. The source written first holds it; the second, once the first's copy is in the tree, leaves it to it --
    /// the one pass before that, the router is held twice.
    /// </summary>
    [Fact]
    public async Task Two_sources_reaching_one_router_at_two_addresses_keep_one_copy_of_it_pass_after_pass()
    {
        // Two addresses for one router: 127.0.0.2 where the host has IPv4's whole loopback block (Linux, Windows).
        SnmpVariableSet r = Router("core-5", "10.255.0.5", NoOspf, NoBgp, NoIsis);
        ISnmpListener second;
        try { second = r.Serve(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0)); }
        catch (System.Net.Sockets.SocketException) { Assert.Skip("this host has no second loopback address to reach one router at two"); return; }
        await using ISnmpListener overBgp = second;
        await using ISnmpListener overOspf = r.Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1",
            [new("127.0.0.1", 0, "10.255.0.5", OspfMib.OspfNbrStateValue.Full)],
            [new("127.0.0.2", "10.255.0.5", Bgp4Mib.BgpPeerStateValue.Established, 64512)], NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                "Scopes": {
                  "links": { "Discover": { "Service": "ospf://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{overOspf.EndPoint.Port}} } } },
                  "peers": { "Discover": { "Service": "bgp://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{overBgp.EndPoint.Port}} } } } } } } } }
            """));

        Assert.Equal(3, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));      // both copies, the one pass
        for (int pass = 2; pass <= 5; pass++)
        {
            Assert.Equal(2, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains(root.Targets, node => Equals(node.Target.ResolvedEndPoint, overOspf.EndPoint));        // the first source's
        }
    }

    /// <summary>
    /// A router is claimed when one of its addresses is taken, not when it is first heard: the first seed hears it at an
    /// address outside the Networks, the second inside, and it is found at the second.
    /// </summary>
    [Fact]
    public async Task A_router_heard_first_outside_the_Networks_is_found_where_a_later_seed_hears_it_inside()
    {
        await using ISnmpListener r = Router("core-5", "10.255.0.5", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new("192.0.2.5", 0, "10.255.0.5", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using ISnmpListener b = Router("core-2", "10.255.0.2", [new(r.EndPoint.Address.ToString(), 0, "10.255.0.5", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" }, { "Name": "core-2", "Address": "{{b.EndPoint}}" } ],
                "Discover": { "Service": "ospf://*", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{r.EndPoint.Port}} } } } } } }
            """));

        Assert.Equal(3, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(root.Targets, node => Equals(node.Target.ResolvedEndPoint, r.EndPoint));
    }

    /// <summary>
    /// <b><c>ospf://*</c> in two environments is two sources.</b> Each environment learns its own seeds' neighbours, where
    /// one learned set keyed by the service alone handed both environments whichever explored last.
    /// </summary>
    [Fact]
    public async Task One_service_in_two_environments_learns_each_environment_its_own_neighbours()
    {
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new("127.0.0.1", 0, "10.255.0.5", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using ISnmpListener b = Router("core-2", "10.255.0.2", [new("127.0.0.2", 0, "10.255.0.6", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": {
                "east": { "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" } ],
                          "Discover": { "Service": "ospf://*", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": 9, "Timeout": "00:00:00.2", "Retries": 0 } } },
                "west": { "Targets": [ { "Name": "core-2", "Address": "{{b.EndPoint}}" } ],
                          "Discover": { "Service": "ospf://*", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": 9, "Timeout": "00:00:00.2", "Retries": 0 } } } } } }
            """));

        await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(root["east"].Targets, node => node.Target.TryGetResolvedEndPoint(out IPEndPoint? at) && at.Address.Equals(IPAddress.Parse("127.0.0.1")) && at.Port == 9);
        Assert.DoesNotContain(root["east"].Targets, node => node.Target.TryGetResolvedEndPoint(out IPEndPoint? at) && at.Address.Equals(IPAddress.Parse("127.0.0.2")));
        Assert.Contains(root["west"].Targets, node => node.Target.TryGetResolvedEndPoint(out IPEndPoint? at) && at.Address.Equals(IPAddress.Parse("127.0.0.2")) && at.Port == 9);
        Assert.DoesNotContain(root["west"].Targets, node => node.Target.TryGetResolvedEndPoint(out IPEndPoint? at) && at.Address.Equals(IPAddress.Parse("127.0.0.1")) && at.Port == 9);
    }

    /// <summary>
    /// Asked of every protocol, an agent that answers one protocol's table with an error status (genErr, as a hung
    /// subagent does) has none of that protocol's neighbours, and the others are still read; asked of that one, it throws.
    /// </summary>
    [Fact]
    public async Task An_agent_that_refuses_one_protocols_table_with_an_error_still_has_the_others()
    {
        var agent = new SnmpAgent(Router("core-1", "10.255.0.1",
            [new("10.40.0.2", 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full)],
            [new("10.255.0.2", "10.255.0.2", Bgp4Mib.BgpPeerStateValue.Established, 64512)], NoIsis), "public");
        await using ISnmpListener a = new RefusingOspf(agent).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", a.EndPoint.ToString())));
        IFathomTargetNode node = context.Environments["lab"].Targets["core-1"];

        SnmpRoutingNeighbor peer = Assert.Single(await node.RoutingNeighborsAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(SnmpRoutingProtocol.Bgp, peer.Protocol);
        await Assert.ThrowsAsync<SnmpErrorException>(async () => await node.RoutingNeighborsAsync(SnmpRoutingProtocol.Ospf, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A held router that answers its router id with the wrong type names no router, and the exploration goes on, where
    /// reading it as an address threw and ended the exploration of the whole tree.
    /// </summary>
    [Fact]
    public async Task A_router_id_of_the_wrong_type_names_no_router_and_the_exploration_goes_on()
    {
        await using ISnmpListener b = Router("core-2", "10.255.0.2", NoOspf, NoBgp, NoIsis).Serve();
        await using ISnmpListener odd = Router("odd-1", "10.255.0.9", NoOspf, NoBgp, NoIsis)
            .With(SnmpVariableSet.From([new Varbind(OspfMib.OspfRouterId.Instance.ToOid(), SnmpValue.OctetString(Array.Empty<byte>()))])).Serve();
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new(b.EndPoint.Address.ToString(), 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": [ { "Name": "core-1", "Address": "{{a.EndPoint}}" }, { "Name": "odd-1", "Address": "{{odd.EndPoint}}" } ],
                "Discover": { "Service": "ospf://core-1", "Networks": [ "127.0.0.0/8" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """));

        Assert.Equal(3, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>A BGP peer whose row has no AS (it reads as 0, which RFC 7607 reserves) has no AS, not AS 0.</summary>
    [Fact]
    public async Task A_peer_without_an_AS_has_none()
    {
        await using ISnmpListener a = Router("core-1", "10.255.0.1", NoOspf, [new("192.0.2.1", "192.0.2.1", Bgp4Mib.BgpPeerStateValue.Established, 0)], NoIsis).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", a.EndPoint.ToString())));

        SnmpRoutingNeighbor peer = Assert.Single(await context.Environments["lab"].Targets["core-1"].RoutingNeighborsAsync(SnmpRoutingProtocol.Bgp, TestContext.Current.CancellationToken));
        Assert.Null(peer.RemoteAs);
    }

    /// <summary>
    /// A router read through a channel, not a node of the tree, is named by the channel's target -- the address it was
    /// opened at, when it was -- where it used to be named <c>device</c>, whichever router it was.
    /// </summary>
    [Fact]
    public async Task A_router_read_through_a_channel_is_named_by_the_channel_s_target()
    {
        await using ISnmpListener a = Router("core-1", "10.255.0.1", [new("10.40.0.2", 0, "10.255.0.2", OspfMib.OspfNbrStateValue.Full)], NoBgp, NoIsis).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration());
        ISnmpChannel channel = context.Channels.Create(new SnmpTarget { Name = a.EndPoint.ToString(), EndPoint = a.EndPoint });

        SnmpRoutingNeighbor neighbor = Assert.Single(await channel.RoutingNeighborsAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(a.EndPoint.ToString(), neighbor.Target);
    }

    /// <summary>An agent that answers every question under OSPF-MIB with genErr, and everything else as the agent it wraps.</summary>
    private sealed class RefusingOspf(ISnmpAgent inner) : ISnmpAgent
    {
        private static readonly Oid Ospf = Oid.Parse("1.3.6.1.2.1.14");

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => request.Pdu.Any(binding => binding.Oid.StartsWith(Ospf))
                ? ValueTask.FromResult<SnmpMessage?>(request with { Pdu = request.Pdu with { Type = PduType.Response, ErrorStatus = 5, ErrorIndex = 1 } })
                : inner.HandleAsync(request, context, cancellationToken);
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
