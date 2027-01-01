// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Topology is a query.</b> A device reports who is on each port (LLDP-MIB); a scope joins every device's
/// neighbours to its devices by chassis id; a <c>Discover</c> that names a seed follows the cables and the
/// neighbours become targets. No node in the tree, no engine: typed tables and LINQ.
/// </summary>
public sealed class TopologyTests
{
    private static readonly byte[] ChassisA = [0xAA, 0x00, 0x00, 0x00, 0x00, 0x01];
    private static readonly byte[] ChassisB = [0xBB, 0x00, 0x00, 0x00, 0x00, 0x02];

    // A switch as LLDP-MIB describes it: its own chassis and ports, and the one neighbour it hears.
    private static SnmpVariableSet Switch(string name, byte[] chassis, int port, string portId, byte[] remoteChassis, string remotePortId, string remoteName, IPAddress? remoteAddress)
    {
        SnmpVariableSet lldp = SnmpVariableSet.From(
        [
            new Varbind(LldpMib.LldpLocChassisIdSubtype.Instance.ToOid(), SnmpValue.Integer((long)LldpMib.LldpChassisIdSubtype.MacAddress)),
            new Varbind(LldpMib.LldpLocChassisId.Instance.ToOid(), SnmpValue.OctetString(chassis)),
            new Varbind(LldpMib.LldpLocSysName.Instance.ToOid(), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(name))),
        ]);
        string index = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SnmpVariableSet local = SnmpVariableSet.From([new LldpMib.LldpLocPortEntry { Index = Oid.Parse(index), LldpLocPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName, LldpLocPortId = System.Text.Encoding.ASCII.GetBytes(portId), LldpLocPortDesc = $"port {port}" }]);
        SnmpVariableSet remote = SnmpVariableSet.From([new LldpMib.LldpRemEntry
        {
            Index = Oid.Parse($"0.{index}.1"),
            LldpRemChassisIdSubtype = LldpMib.LldpChassisIdSubtype.MacAddress,
            LldpRemChassisId = remoteChassis,
            LldpRemPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName,
            LldpRemPortId = System.Text.Encoding.ASCII.GetBytes(remotePortId),
            LldpRemPortDesc = "uplink",
            LldpRemSysName = remoteName,
        }]);
        // The management address index is the address subtype, its length, then its octets (LLDP-MIB,
        // LldpRemManAddrEntry). Taken from the address itself rather than written as ipV4/4: an IPv6 management
        // address is subtype 2 and sixteen octets, and a fixture that cannot say so cannot test a neighbour that
        // advertises only IPv6. For IPv4 this is byte-for-byte what `1.4.{address}` wrote.
        SnmpVariableSet managed = remoteAddress is null ? SnmpVariableSet.Empty() : SnmpVariableSet.From([new LldpMib.LldpRemManAddrEntry
        {
            Index = Oid.Parse($"0.{index}.1.{(remoteAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 2 : 1)}."
                + $"{remoteAddress.GetAddressBytes().Length}." + string.Join('.', remoteAddress.GetAddressBytes())),
            LldpRemManAddrIfSubtype = LldpMib.LldpManAddrIfSubtype.IfIndex,
            LldpRemManAddrIfId = 1,
        }]);
        return IdentityTests.Twin(name, LldpMib.Module.Identity!.Value).With(lldp).With(local).With(remote).With(managed);
    }

    private static IConfigurationSection Section(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("Fathom");

    /// <summary>One device's neighbours: who is on which port, rendered as a person reads it, and how they are reached.</summary>
    [Fact]
    public async Task A_device_reports_who_is_on_each_port_and_how_to_reach_them()
    {
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", IPAddress.Parse("10.40.0.2")).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("core-1", a.EndPoint.ToString())));

        SnmpNeighbor neighbor = Assert.Single(await fathom.Environments["lab"].Targets["core-1"].NeighborsAsync());

        Assert.Equal(new SnmpPort("core-1", 1, "Gi1/0/1", "port 1"), neighbor.Local);
        Assert.Equal("BB:00:00:00:00:02", neighbor.ChassisId);
        Assert.Equal(LldpMib.LldpChassisIdSubtype.MacAddress, neighbor.ChassisIdSubtype);
        Assert.Equal("Gi1/0/24", neighbor.PortId);
        Assert.Equal("core-2", neighbor.SystemName);
        Assert.Equal([IPAddress.Parse("10.40.0.2")], neighbor.ManagementAddresses);
        Assert.Equal("core-1:Gi1/0/1 -> core-2:Gi1/0/24", neighbor.ToString());
    }

    /// <summary>A scope's links: each device's neighbours joined to the devices of the scope by the chassis id each claims; one link per cable.</summary>
    [Fact]
    public async Task A_scope_joins_neighbours_to_its_own_devices_into_links()
    {
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", null).Serve();
        await using ISnmpListener b = Switch("core-2", ChassisB, 24, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        await using ISnmpListener c = IdentityTests.Twin("printer", IfMib.Module.Identity!.Value).Serve();   // no LLDP at all
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab
            .Target("core-1", a.EndPoint.ToString())
            .Target("core-2", b.EndPoint.ToString())
            .Target("printer", c.EndPoint.ToString())));

        IReadOnlyList<SnmpLink> links = await fathom.Environments["lab"].LinksAsync();

        SnmpLink link = Assert.Single(links);                                          // both ends report it; it is one cable
        Assert.Equal("core-1", link.A.Target);
        Assert.Equal("Gi1/0/1", link.A.Id);
        Assert.Equal("core-2", link.B.Target);
        Assert.Equal("Gi1/0/24", link.B.Id);
    }

    /// <summary>
    /// <b>A dark device has no links to give, and costs the rest none.</b> The scope is read at once, so the device that
    /// does not answer is a failure among the answers, and the cable between the two that do is still one link.
    /// </summary>
    [Fact]
    public async Task A_dark_device_leaves_the_links_between_the_devices_that_answer()
    {
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", null).Serve();
        await using ISnmpListener b = Switch("core-2", ChassisB, 24, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab
            .Target("dark-1", "127.0.0.1:9", IdentityTests.Dark)
            .Target("core-1", a.EndPoint.ToString())
            .Target("core-2", b.EndPoint.ToString())));

        SnmpLink link = Assert.Single(await fathom.Environments["lab"].LinksAsync(TestContext.Current.CancellationToken));

        Assert.Equal(("core-1", "Gi1/0/1", "core-2", "Gi1/0/24"), (link.A.Target, link.A.Id, link.B.Target, link.B.Id));
    }

    /// <summary>A dark device asked for its links alone has none: the answer is an empty list, not the device's failure.</summary>
    [Fact]
    public async Task A_dark_device_asked_alone_has_no_links()
    {
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("dark-1", "127.0.0.1:9", IdentityTests.Dark)));

        Assert.Empty(await fathom.Environments["lab"].Targets["dark-1"].LinksAsync(TestContext.Current.CancellationToken));
    }

    // A switch that runs Cisco's protocol and no LLDP: who it hears on one interface, by CISCO-CDP-MIB's cache.
    private static SnmpVariableSet Cisco(string name, int port, string interfaceName, string deviceId, string devicePort, IPAddress? address)
    {
        static SnmpValue Text(string text) => SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(text));
        Oid Cell(uint column) => Oid.Parse($"1.3.6.1.4.1.9.9.23.1.2.1.1.{column}.{port}.3");
        List<Varbind> cache = [new(Cell(5), Text("Example OS")), new(Cell(6), Text(deviceId)), new(Cell(7), Text(devicePort)), new(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{port}"), Text(interfaceName))];
        if (address is not null) cache.Add(new Varbind(Cell(4), SnmpValue.OctetString(address.GetAddressBytes())));
        return IdentityTests.Twin(name, IfMib.Module.Identity!.Value).With(SnmpVariableSet.From(cache));
    }

    /// <summary><b>A Cisco network that runs CDP and no LLDP has neighbours too</b>, and its cables are links by the names the devices give themselves.</summary>
    [Fact]
    public async Task Devices_that_hear_each_other_by_CDP_alone_have_neighbours_and_links()
    {
        await using ISnmpListener a = Cisco("core-1", 1, "Gi1/0/1", "core-2.example.net", "Gi1/0/24", IPAddress.Parse("10.40.0.2")).Serve();
        await using ISnmpListener b = Cisco("core-2", 24, "Gi1/0/24", "core-1(FOC1234X0AB)", "Gi1/0/1", null).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab
            .Target("core-1", a.EndPoint.ToString()).Target("core-2", b.EndPoint.ToString())));

        SnmpNeighbor neighbor = Assert.Single(await fathom.Environments["lab"].Targets["core-1"].NeighborsAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(("cdp", "Gi1/0/1", "core-2", "Gi1/0/24"), (neighbor.Source, neighbor.Local.Id, neighbor.SystemName, neighbor.PortId));
        Assert.Equal([IPAddress.Parse("10.40.0.2")], neighbor.ManagementAddresses);

        SnmpLink link = Assert.Single(await fathom.Environments["lab"].LinksAsync(TestContext.Current.CancellationToken));
        Assert.Equal(("core-1", "Gi1/0/1", "core-2", "Gi1/0/24"), (link.A.Target, link.A.Id, link.B.Target, link.B.Id));
    }

    /// <summary>Where both protocols run they hear the same boxes: LLDP's answer is the one given, once.</summary>
    [Fact]
    public async Task A_device_that_hears_by_LLDP_is_not_asked_by_CDP()
    {
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", null)
            .With(Cisco("core-1", 1, "Gi1/0/1", "core-2", "Gi1/0/24", null)).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("core-1", a.EndPoint.ToString())));

        Assert.Equal("lldp", Assert.Single(await fathom.Environments["lab"].Targets["core-1"].NeighborsAsync(cancellationToken: TestContext.Current.CancellationToken)).Source);
    }

    [Theory]
    [InlineData("core-1.example.net", "core-1")]
    [InlineData("core-1(FOC1234X0AB)", "core-1")]
    [InlineData("10.40.0.2", "10.40.0.2")]
    [InlineData(" core-1 ", "core-1")]
    public async Task A_CDP_device_id_names_a_host(string id, string host)
    {
        await using ISnmpListener a = Cisco("core-9", 1, "Gi1/0/1", id, "Gi1/0/24", null).Serve();
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Target("core-9", a.EndPoint.ToString())));

        Assert.Equal(host, Assert.Single(await fathom.Environments["lab"].Targets["core-9"].NeighborsAsync(cancellationToken: TestContext.Current.CancellationToken)).SystemName);
    }

    /// <summary>An address is the one target it belongs to; one that two agents of a host share names neither.</summary>
    [Fact]
    public async Task An_address_is_the_target_at_it_unless_several_share_it()
    {
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("lab", lab => lab
            .Target("sw-1", "192.0.2.1").Target("vm-1", "192.0.2.9:1161").Target("vm-2", "192.0.2.9:1162")));

        IReadOnlyDictionary<IPAddress, SnmpTarget> at = await fathom.Environments.ByAddressAsync(TestContext.Current.CancellationToken);

        Assert.Equal("sw-1", at[IPAddress.Parse("::ffff:192.0.2.1")].Name);                     // as a dual-stack socket writes it
        Assert.False(at.ContainsKey(IPAddress.Parse("192.0.2.9")));
        Assert.Single(at);
    }

    /// <summary>Several objects are one poll: each tick has all of them, in order.</summary>
    [Fact]
    public async Task Several_objects_are_watched_as_one_poll()
    {
        await using ISnmpListener a = Cisco("core-1", 1, "Gi1/0/1", "core-2", "Gi1/0/24", null).Serve();
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = a.EndPoint });

        List<string> seen = await channel.Watch([SnmpV2Mib.SysName, IfMib.IfDescr], TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken)
            .Take(4).Select(sample => sample.Object.Name).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["sysName.0", "ifDescr.1", "sysName.0", "ifDescr.1"], seen);
        Assert.Throws<ArgumentOutOfRangeException>(() => channel.Watch([], TimeSpan.FromSeconds(1)));
    }

    /// <summary>A few columns are walked in place of the table, given by name or by number; one the table lacks is refused.</summary>
    [Fact]
    public async Task A_few_columns_of_a_table_are_read_without_the_rest()
    {
        await using ISnmpListener a = Cisco("core-1", 1, "Gi1/0/1", "core-2", "Gi1/0/24", null).Serve();
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = a.EndPoint });
        IReadOnlyList<MibNode> columns = SnmpTable.Columns(SnmpMib.Default, "ifTable", ["8", "ifdescr", "ifDescr"]);

        Assert.Equal(["ifOperStatus", "ifDescr"], columns.Select(column => column.Name));
        Assert.Equal([IfMib.IfDescr.Oid.Append(1)], await channel.WalkAsync(columns, TestContext.Current.CancellationToken).Where(sample => !sample.Value.IsException).Select(sample => sample.Object.Oid).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Contains("ifTable has no column 'sysName'", Assert.Throws<SnmpUnknownObjectException>(() => SnmpTable.Columns(SnmpMib.Default, "ifTable", ["sysName"])).Message, StringComparison.Ordinal);
    }

    /// <summary>A table that AUGMENTS another holds more columns of its rows (RFC 2578 §7.8), so they are read as one table's, from either.</summary>
    [Theory]
    [InlineData("ifTable", "ifDescr")]
    [InlineData("ifXTable", "ifHighSpeed")]
    public void Columns_of_a_table_that_extends_another_join_its_rows(string table, string own)
    {
        SnmpMib mib = SnmpMib.Default;
        IReadOnlyList<MibNode> columns = SnmpTable.Columns(mib, table, ["ifName", "ifOperStatus", own]);
        SnmpVariableSample Cell(string column, uint index, SnmpValue value) => new(mib.Resolve(column).Oid.Append(index), value, DateTimeOffset.UnixEpoch);
        SnmpVariableSample[] walk = [Cell("ifName", 1, SnmpValue.OctetString("Gi1"u8.ToArray())), Cell("ifName", 2, SnmpValue.OctetString("Gi2"u8.ToArray())), Cell("ifOperStatus", 1, SnmpValue.Integer(1))];

        SnmpTable joined = SnmpTable.Shape(mib, table, walk, columns);

        Assert.Equal(["1", "2"], joined.Select(row => row.Index.ToString()));
        Assert.Equal(["ifName", "ifOperStatus"], joined[0].Keys);
        Assert.Equal(["ifName"], joined[1].Keys);
        Assert.Single(SnmpTable.Shape(mib, table, walk)[0].Keys);                                 // columns nobody chose stay out
        Assert.Throws<SnmpUnknownObjectException>(() => SnmpTable.Columns(mib, table, ["dot3StatsFCSErrors"]));
    }

    [Theory]
    [InlineData("ifTable", "ifTable")]
    [InlineData("ifEntry", "ifTable")]
    [InlineData("ifDescr", null)]
    [InlineData("ifDescr.1", null)]
    [InlineData("interfaces", null)]
    [InlineData("sysName", null)]
    public void A_table_is_known_by_its_name_or_its_rows(string asked, string? table)
    {
        Assert.Equal(table is not null, SnmpTable.TryGetDefinition(SnmpMib.Default, SnmpMib.Default.Resolve(asked).Oid, out MibNode? found));
        Assert.Equal(table, found?.Name);
    }

    /// <summary>
    /// <b>Let's also check the connected neighbours.</b> A <c>Discover</c> naming a seed follows its cables:
    /// the neighbours' management addresses become the scope's discovered targets, spoken to with the
    /// block's words, and the tree composes again with them in it.
    /// </summary>
    [Fact]
    public async Task Exploring_from_a_seed_makes_its_neighbours_targets()
    {
        await using ISnmpListener b = Switch("core-2", ChassisB, 24, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", b.EndPoint.Address).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "0.0.0.0/0", "::/0" ], "Channel": { "Port": {{b.EndPoint.Port}} }, "Tags": { "found": "by-lldp" } } } } } }
            """));
        Assert.Single(root.Targets);

        int count = await root.ExploreAsync();

        Assert.Equal(2, count);
        SnmpTarget found = Assert.Single(root.Targets.Select(node => node.Target), target => target.Name != "core-1");
        Assert.Equal(b.EndPoint, found.ResolvedEndPoint);
        Assert.Equal("by-lldp", found.Tag("found"));
        Assert.True(root.Identity("lab", "core-1")!.Implements("LLDP-MIB"));            // exploring identifies as it goes
        Assert.Equal("core-2", await root["lab"].Targets[found.Name].GetAsync(SnmpV2Mib.SysName));   // and the neighbour answers through the tree
    }

    /// <summary>
    /// <b>A dark seed is one failure among the seeds.</b> Every seed is asked at once: the one that does not answer is
    /// said (1021), and the cables of the ones that do are still followed.
    /// </summary>
    [Fact]
    public async Task Exploring_past_a_dark_seed_follows_the_cables_of_the_rest()
    {
        await using ISnmpListener b = Switch("core-2", ChassisB, 24, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", b.EndPoint.Address).Serve();
        await using FathomHost fathom = FathomHost.From(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "dark-1": { "Address": "127.0.0.1:9", "Channel": { "Timeout": "00:00:00.5", "Retries": 0 } },
                             "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://*", "Networks": [ "0.0.0.0/0", "::/0" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """), services => Microsoft.Extensions.DependencyInjection.FakeLoggerServiceCollectionExtensions.AddFakeLogging(services));
        var log = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.Logging.Testing.FakeLogCollector>(fathom.Services);

        int count = await fathom.Environments.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(3, count);
        SnmpTarget found = Assert.Single(fathom.Environments.Targets.Select(node => node.Target), target => target.Name is not ("core-1" or "dark-1"));
        Assert.Equal(b.EndPoint, found.ResolvedEndPoint);
        Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1021 && record.Message.Contains("dark-1", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>A neighbour the tree already holds is not discovered again.</b> core-1's cable leads to core-2, which the
    /// config declares on its own port: exploring used to add it a second time, under the address LLDP gave
    /// and the Discover's default port — a duplicate that never answered. It is recognised by its name (the
    /// sysName LLDP reports) or by the address it would be read at.
    /// </summary>
    [Fact]
    public async Task A_neighbour_already_in_the_tree_is_recognised_and_not_added_again()
    {
        await using ISnmpListener b = Switch("core-2", ChassisB, 24, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", b.EndPoint.Address).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "core-2": { "Address": "{{b.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "0.0.0.0/0", "::/0" ] } } } } }
            """));

        int count = await root.ExploreAsync();

        Assert.Equal(2, count);
        Assert.Equal(["core-1", "core-2"], root.Targets.Select(node => node.Target.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>The same neighbour, unnamed by LLDP, is recognised by the address and port it would be read at.</summary>
    [Fact]
    public async Task A_neighbour_at_a_declared_target_s_address_is_not_added_again()
    {
        await using ISnmpListener b = Switch("core-2", ChassisB, 24, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "", b.EndPoint.Address).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "edge": { "Address": "{{b.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "0.0.0.0/0", "::/0" ], "Channel": { "Port": {{b.EndPoint.Port}} } } } } } }
            """));

        Assert.Equal(2, await root.ExploreAsync());
    }

    /// <summary>
    /// The same device under another name and another address -- declared here as <c>edge</c>, advertised by its
    /// neighbour as <c>core-2-mgmt</c> at a management address nobody declared -- is recognised by the chassis LLDP
    /// reports it by, which it claims itself, and is not discovered a second time.
    /// </summary>
    [Fact]
    public async Task A_neighbour_held_under_another_name_and_address_is_recognised_by_its_chassis()
    {
        await using ISnmpListener b = Switch("core-2", ChassisB, 24, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2-mgmt", IPAddress.Parse("10.99.99.2")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "edge": { "Address": "{{b.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "0.0.0.0/0", "::/0" ] } } } } }
            """));

        Assert.Equal(2, await root.ExploreAsync());
        Assert.Equal(["core-1", "edge"], root.Targets.Select(node => node.Target.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>Two seeds that hear the same new device at two of its addresses discover it once: one target per chassis.</summary>
    [Fact]
    public async Task Two_seeds_hearing_one_new_chassis_at_two_addresses_discover_it_once()
    {
        byte[] chassisC = [0xCC, 0x00, 0x00, 0x00, 0x00, 0x03];
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", chassisC, "Gi1/0/1", "core-3", IPAddress.Parse("10.99.99.3")).Serve();
        await using ISnmpListener b = Switch("core-2", ChassisB, 2, "Gi1/0/2", chassisC, "Gi1/0/2", "core-3", IPAddress.Parse("10.99.99.4")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "core-2": { "Address": "{{b.EndPoint}}" } },
                "Discover": { "Service": "lldp://*", "Networks": [ "0.0.0.0/0", "::/0" ] } } } } }
            """));

        Assert.Equal(3, await root.ExploreAsync());
    }

    /// <summary>
    /// <b>A neighbour in none of a source's networks is not made a target.</b> A device advertises whatever
    /// management address it likes, and an address in somebody else's space is not this scope's device --
    /// following it is how one seed becomes the whole internet. <c>Discover:Networks</c> is that bound;
    /// <c>Identify:Hops</c> is not, because hops say how far out an exploration walks and never how wide.
    /// </summary>
    [Fact]
    public async Task A_neighbour_in_none_of_the_Networks_is_not_made_a_target()
    {
        byte[] chassisC = [0xCC, 0x00, 0x00, 0x00, 0x00, 0x03];
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", chassisC, "Gi1/0/1", "core-3", IPAddress.Parse("203.0.113.9")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "10.0.0.0/8" ] } } } } }
            """));

        Assert.Equal(1, await root.ExploreAsync());
        Assert.Equal(["core-1"], root.Targets.Select(node => node.Target.Name));
    }

    /// <summary>And it says which addresses it left, so an estate that is bounded wrong is not bounded silently.</summary>
    [Fact]
    public async Task A_neighbour_left_outside_the_Networks_is_said()
    {
        byte[] chassisC = [0xCC, 0x00, 0x00, 0x00, 0x00, 0x03];
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", chassisC, "Gi1/0/1", "core-3", IPAddress.Parse("203.0.113.9")).Serve();
        await using FathomHost fathom = FathomHost.From(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "10.0.0.0/8" ] } } } } }
            """), services => Microsoft.Extensions.DependencyInjection.FakeLoggerServiceCollectionExtensions.AddFakeLogging(services));
        var log = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.Logging.Testing.FakeLogCollector>(fathom.Services);

        await fathom.Environments.ExploreAsync();

        Microsoft.Extensions.Logging.Testing.FakeLogRecord said = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1034);
        Assert.Contains("203.0.113.9", said.Message, StringComparison.Ordinal);
        Assert.Contains("lldp://core-1", said.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same neighbour, where the source asks for every address there is, is discovered: scanning everything
    /// stays possible as something a config says out loud.
    /// </summary>
    [Fact]
    public async Task A_neighbour_anywhere_is_discovered_when_the_Networks_are_every_address()
    {
        byte[] chassisC = [0xCC, 0x00, 0x00, 0x00, 0x00, 0x03];
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", chassisC, "Gi1/0/1", "core-3", IPAddress.Parse("203.0.113.9")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "0.0.0.0/0", "::/0" ] } } } } }
            """));

        Assert.Equal(2, await root.ExploreAsync());
    }

    /// <summary>
    /// <b>"Every address there is" is both families, not one.</b> Membership is per family —
    /// <see cref="System.Net.IPNetwork.Contains(System.Net.IPAddress)"/> answers <see langword="false"/> across
    /// them — so a neighbour whose only management address is IPv6 sits outside <c>0.0.0.0/0</c>, however much
    /// that prefix reads like everywhere. A config that means everywhere says both prefixes; this is why
    /// the refusal's remedy text names both.
    /// </summary>
    [Fact]
    public async Task An_IPv6_only_neighbour_is_outside_the_IPv4_prefix_and_inside_both()
    {
        byte[] chassisC = [0xCC, 0x00, 0x00, 0x00, 0x00, 0x03];
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", chassisC, "Gi1/0/1", "core-3", IPAddress.Parse("2001:db8::1")).Serve();
        await using FathomEnvironments ipv4 = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "0.0.0.0/0" ] } } } } }
            """));

        Assert.Equal(1, await ipv4.ExploreAsync());

        await using FathomEnvironments everywhere = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://core-1", "Networks": [ "0.0.0.0/0", "::/0" ] } } } } }
            """));

        Assert.Equal(2, await everywhere.ExploreAsync());
    }

    /// <summary>
    /// <b>A neighbour source that names no network is refused where it is written.</b> Every other source states
    /// its own extent -- a sweep is a prefix, the <c>Services:</c> section is a list, a hostname is one device --
    /// so only this one can be written without saying what it reaches, and a config whose reach nobody can
    /// predict should not start. The refusal names the path and how to ask for everywhere.
    /// </summary>
    [Fact]
    public void A_neighbour_source_naming_no_network_is_refused_when_the_configuration_binds()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomEnvironments.Build(Section("""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "127.0.0.1:161" } },
                "Discover": { "Service": "lldp://core-1" } } } } }
            """)));

        Assert.Contains("Discover:Networks", refused.Message, StringComparison.Ordinal);
        Assert.Contains("0.0.0.0/0", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>A device two sources hear is found by one of them, and stays.</b> The source that comes second leaves it to
    /// the first, pass after pass, and neither loses it to the other.
    /// </summary>
    [Fact]
    public async Task A_neighbour_two_sources_hear_is_found_once_and_stays()
    {
        byte[] chassisC = [0xCC, 0x00, 0x00, 0x00, 0x00, 0x03];
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", chassisC, "Gi1/0/1", "core-3", IPAddress.Parse("127.0.0.9")).Serve();
        await using ISnmpListener b = Switch("core-2", ChassisB, 2, "Gi1/0/2", chassisC, "Gi1/0/2", "core-3", IPAddress.Parse("127.0.0.9")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": { "lab": { "Timeout": "00:00:00.3", "Retries": 0,
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "core-2": { "Address": "{{b.EndPoint}}" } },
                "Scopes": {
                    "one": { "Discover": { "Service": "lldp://core-1", "Networks": [ "127.0.0.0/8" ] } },
                    "two": { "Discover": { "Service": "lldp://core-2", "Networks": [ "127.0.0.0/8" ] } } } } } } }
            """));

        for (int pass = 0; pass < 3; pass++) Assert.Equal(3, await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>Two environments may each have a seed of one name: each gets the neighbours of its own, not the other's, and one that shares a name with another environment's device is still its own.</summary>
    [Fact]
    public async Task Two_environments_with_a_seed_of_one_name_each_follow_their_own()
    {
        byte[] chassisC = [0xCC, 0x00, 0x00, 0x00, 0x00, 0x03], chassisD = [0xDD, 0x00, 0x00, 0x00, 0x00, 0x04];
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", chassisC, "Gi1/0/1", "core-3", IPAddress.Parse("10.40.0.3")).Serve();
        await using ISnmpListener b = Switch("core-1", ChassisB, 1, "Gi1/0/1", chassisD, "Gi1/0/1", "core-4", IPAddress.Parse("10.50.0.4")).Serve();
        await using FathomEnvironments root = FathomEnvironments.Build(Section($$"""
            { "Fathom": { "Environments": {
                "acme": { "Targets": { "core-1": { "Address": "{{a.EndPoint}}" }, "core-4": { "Address": "{{a.EndPoint}}" } }, "Discover": { "Service": "lldp://core-1", "Networks": [ "10.40.0.0/16" ] } },
                "globex": { "Targets": { "core-1": { "Address": "{{b.EndPoint}}" } }, "Discover": { "Service": "lldp://core-1", "Networks": [ "10.50.0.0/16" ] } } } } }
            """));

        await root.ExploreAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["10.40.0.3", "core-1", "core-4"], root["acme"].Targets.Select(node => node.Target.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["10.50.0.4", "core-1"], root["globex"].Targets.Select(node => node.Target.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>A seed that names no target explores nothing, and says so naming the seed, rather than nothing at all.</summary>
    [Fact]
    public async Task A_seed_that_names_no_target_is_a_warning_naming_it()
    {
        await using ISnmpListener a = Switch("core-1", ChassisA, 1, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", null).Serve();
        await using FathomHost fathom = FathomHost.From(Section($$"""
            { "Fathom": { "Environments": { "lab": {
                "Targets": { "core-1": { "Address": "{{a.EndPoint}}" } },
                "Discover": { "Service": "lldp://nosuch", "Networks": [ "0.0.0.0/0", "::/0" ] } } } } }
            """), services => Microsoft.Extensions.DependencyInjection.FakeLoggerServiceCollectionExtensions.AddFakeLogging(services));
        var log = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.Logging.Testing.FakeLogCollector>(fathom.Services);

        await fathom.Environments.ExploreAsync();

        Microsoft.Extensions.Logging.Testing.FakeLogRecord warning = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1029);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, warning.Level);
        Assert.Contains("lldp://nosuch", warning.Message, StringComparison.Ordinal);
        Assert.Contains("core-1", warning.Message, StringComparison.Ordinal);
    }
}
