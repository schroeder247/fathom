// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.NetworkInformation;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary><b>Which port is it on?</b> An address through a router's ARP table to a MAC, and the MAC through the switches' bridge tables to the one port that leads to no other switch.</summary>
public sealed class SnmpMachinesTests
{
    private static readonly PhysicalAddress Machine = PhysicalAddress.Parse("A4-5E-60-01-00-0C");
    private const string MachineArcs = "164.94.96.1.0.12";
    private static readonly IPAddress Address = IPAddress.Parse("10.0.1.12");
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static Varbind Number(string oid, long value) => new(Oid.Parse(oid), SnmpValue.Integer(value));

    private static Varbind Text(string oid, string value) => new(Oid.Parse(oid), SnmpValue.OctetString(value));

    private static Varbind Bytes(string oid, params byte[] value) => new(Oid.Parse(oid), SnmpValue.OctetString(value));

    // A switch whose bridge port n is interface 100 + n, Gi1/0/n.
    private static List<Varbind> Switch(string name, byte chassis) =>
    [
        Text("1.3.6.1.2.1.1.5.0", name),
        Number("1.0.8802.1.1.2.1.3.1.0", 4),
        Bytes("1.0.8802.1.1.2.1.3.2.0", 0, 0x1B, 0x54, 0, chassis, 0),
        .. Enumerable.Range(1, 24).SelectMany(port => (Varbind[])
        [
            Number($"1.3.6.1.2.1.17.1.4.1.2.{port}", 100 + port),
            Text($"1.3.6.1.2.1.2.2.1.2.{100 + port}", $"GigabitEthernet1/0/{port}"),
            Text($"1.3.6.1.2.1.31.1.1.1.1.{100 + port}", $"Gi1/0/{port}"),
            Text($"1.3.6.1.2.1.31.1.1.1.18.{100 + port}", $"desk {port}"),
        ]),
    ];

    private static Varbind Learned(int port, string mac = MachineArcs) => Number($"1.3.6.1.2.1.17.4.3.1.2.{mac}", port);

    // LLDP on a port, by the name it gives that port.
    private static Varbind[] Hears(int port, byte chassis, string name) =>
    [
        Number($"1.0.8802.1.1.2.1.3.7.1.2.{port}", 5),
        Text($"1.0.8802.1.1.2.1.3.7.1.3.{port}", $"Gi1/0/{port}"),
        Number($"1.0.8802.1.1.2.1.4.1.1.4.0.{port}.1", 4),
        Bytes($"1.0.8802.1.1.2.1.4.1.1.5.0.{port}.1", 0, 0x1B, 0x54, 0, chassis, 0),
        Text($"1.0.8802.1.1.2.1.4.1.1.9.0.{port}.1", name),
    ];

    private static ISnmpListener Serve(IEnumerable<Varbind> said) => SnmpVariableSet.From(said).Serve();

    private static FathomHost Campus(params (string Name, ISnmpListener Device)[] devices)
        => FathomHost.From(new FathomConfig().Environment("campus", campus =>
        {
            foreach ((string name, ISnmpListener device) in devices) campus.Target(name, device.EndPoint.ToString());
        }));

    [Fact]
    public async Task A_machine_is_on_the_port_that_leads_to_no_other_switch_that_has_it()
    {
        await using ISnmpListener core = Serve([.. Switch("core-1", 1), Learned(24), .. Hears(24, 2, "sw-1.example.net")]);
        await using ISnmpListener edge = Serve([.. Switch("sw-1", 2), Learned(7), .. Hears(1, 1, "core-1")]);
        await using ISnmpListener other = Serve([.. Switch("sw-2", 3)]);
        await using FathomHost fathom = Campus(("core-1", core), ("sw-1", edge), ("sw-2", other));

        SnmpMachineSearch found = await fathom.Environments["campus"].LocateAsync(Machine, cancellationToken: Stop);

        Assert.Empty(found.Failures);
        Assert.Equal([("sw-1", "Gi1/0/7", true), ("core-1", "Gi1/0/24", false)], found.Seen.Select(seen => (seen.Target, seen.Port, seen.IsHere)));
        Assert.Equal(("desk 7", 107), (found.Seen[0].Alias, found.Seen[0].Index));
        Assert.Equal("sw-1.example.net", found.Seen[1].Neighbor);
        Assert.Equal("A4:5E:60:01:00:0C at sw-1:Gi1/0/7", found.Seen[0].ToString());
    }

    /// <summary>A switch nobody manages, or a phone, hears LLDP too: the machine is behind it, and this is the port to walk to.</summary>
    [Fact]
    public async Task A_neighbour_that_does_not_have_it_is_named_and_does_not_hide_the_port()
    {
        await using ISnmpListener edge = Serve([.. Switch("sw-1", 2), Learned(7), .. Hears(7, 9, "phone-7")]);
        await using FathomHost fathom = Campus(("sw-1", edge));

        SnmpMachine seen = Assert.Single((await fathom.Environments["campus"].LocateAsync(Machine, cancellationToken: Stop)).Seen);

        Assert.Equal(("Gi1/0/7", "phone-7", true), (seen.Port, seen.Neighbor, seen.IsHere));
    }

    /// <summary>Without LLDP nothing says which port is an uplink, but an uplink has everybody's MAC and a desk has its own.</summary>
    [Fact]
    public async Task Without_lldp_the_port_with_the_fewest_machines_is_the_nearest()
    {
        static IEnumerable<Varbind> Quiet(string name, byte chassis) => Switch(name, chassis).Where(said => !said.Oid.StartsWith(Oid.Parse("1.0.8802")));
        await using ISnmpListener core = Serve([.. Quiet("core-1", 1), Learned(24), Learned(24, "2.0.0.0.0.1"), Learned(24, "2.0.0.0.0.2")]);
        await using ISnmpListener edge = Serve([.. Quiet("sw-1", 2), Learned(7), Learned(8, "2.0.0.0.0.1"), Learned(8, "2.0.0.0.0.2")]);
        await using FathomHost fathom = Campus(("core-1", core), ("sw-1", edge));

        Assert.Equal([("sw-1", true), ("core-1", false)], (await fathom.Environments["campus"].LocateAsync(Machine, cancellationToken: Stop)).Seen.Select(seen => (seen.Target, seen.IsHere)));
    }

    [Theory]
    [InlineData("1.3.6.1.2.1.4.22.1.2.3.10.0.1.12", "1.3.6.1.2.1.4.20.1.2.10.0.1.1")]              // ipNetToMedia, on an interface with an address
    [InlineData("1.3.6.1.2.1.4.35.1.4.3.1.4.10.0.1.12", "1.3.6.1.2.1.4.20.1.2.10.0.1.1")]           // ipNetToPhysical
    [InlineData("1.3.6.1.2.1.4.22.1.2.3.10.0.1.12", null)]                                          // on an interface with none, found by reading the table
    [InlineData("1.3.6.1.2.1.4.35.1.4.3.1.4.10.0.1.12", null)]
    public async Task An_address_is_a_mac_in_a_routers_arp_table_first(string arp, string? interfaceOf)
    {
        await using ISnmpListener router = Serve([Text("1.3.6.1.2.1.1.5.0", "router-1"), Bytes(arp, 0xA4, 0x5E, 0x60, 1, 0, 0x0C), .. interfaceOf is null ? (Varbind[])[] : [Number(interfaceOf, 3)]]);
        await using ISnmpListener edge = Serve([.. Switch("sw-1", 2), Learned(7)]);
        await using FathomHost fathom = Campus(("router-1", router), ("sw-1", edge));

        SnmpMachineSearch found = await fathom.Environments["campus"].LocateAsync(Address, cancellationToken: Stop);

        Assert.Equal("router-1", found.Known[Machine]);
        SnmpMachine seen = Assert.Single(found.Seen);
        Assert.Equal(("sw-1", "Gi1/0/7", Address), (seen.Target, seen.Port, seen.Address));
    }

    /// <summary>A router that keeps only its IPv6 neighbours in the newer table has its IPv4 ones in the older; and an IPv6 address may end in the arcs of another.</summary>
    [Fact]
    public async Task The_older_table_is_read_when_the_newer_holds_other_neighbours()
    {
        await using ISnmpListener router = Serve(
        [
            Bytes("1.3.6.1.2.1.4.35.1.4.3.2.16.32.1.13.184.0.0.0.0.0.0.0.0.10.0.1.12", 2, 0, 0, 0, 0, 9),
            Bytes("1.3.6.1.2.1.4.22.1.2.3.10.0.1.12", 0xA4, 0x5E, 0x60, 1, 0, 0x0C),
        ]);
        await using FathomHost fathom = Campus(("router-1", router));

        Assert.Equal(Machine, Assert.Single((await fathom.Environments["campus"].LocateAsync(Address, cancellationToken: Stop)).Known).Key);
    }

    [Fact]
    public async Task An_ipv6_address_is_found_the_same_way()
    {
        await using ISnmpListener router = Serve(
        [
            Number("1.3.6.1.2.1.4.34.1.3.2.16.32.1.13.184.0.0.0.0.0.0.0.0.0.0.0.1", 3),
            Bytes("1.3.6.1.2.1.4.35.1.4.3.2.16.32.1.13.184.0.0.0.0.0.0.0.0.0.0.0.18", 0xA4, 0x5E, 0x60, 1, 0, 0x0C),
        ]);
        await using FathomHost fathom = Campus(("router-1", router));

        SnmpMachineSearch found = await fathom.Environments["campus"].LocateAsync(IPAddress.Parse("2001:db8::12"), cancellationToken: Stop);

        Assert.Equal(Machine, Assert.Single(found.Known).Key);
        Assert.Empty(found.Seen);
    }

    /// <summary>Q-BRIDGE-MIB indexes its table by filtering database, which is not the VLAN's number on every switch.</summary>
    [Fact]
    public async Task A_vlan_aware_switch_says_the_vlan()
    {
        await using ISnmpListener edge = Serve([.. Switch("sw-1", 2), Number("1.3.6.1.2.1.17.7.1.4.2.1.3.0.10", 1), Number("1.3.6.1.2.1.17.7.1.4.2.1.3.0.20", 2), Number($"1.3.6.1.2.1.17.7.1.2.2.1.2.2.{MachineArcs}", 7)]);
        await using FathomHost fathom = Campus(("sw-1", edge));

        SnmpMachine seen = Assert.Single((await fathom.Environments["campus"].LocateAsync(Machine, cancellationToken: Stop)).Seen);

        Assert.Equal(("Gi1/0/7", 20), (seen.Port, seen.Vlan));
    }

    private sealed class ByCommunity(IReadOnlyDictionary<string, ISnmpAgent> agents) : ISnmpAgent
    {
        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => agents.TryGetValue(request.Community ?? string.Empty, out ISnmpAgent? agent) ? agent.HandleAsync(request, context, cancellationToken) : ValueTask.FromResult<SnmpMessage?>(null);
    }

    /// <summary>Cisco IOS answers BRIDGE-MIB for one VLAN at a time, under community@vlan.</summary>
    [Fact]
    public async Task A_cisco_switch_is_asked_in_each_of_its_vlans()
    {
        List<Varbind> plain = [.. Switch("sw-1", 2).Where(said => !said.Oid.StartsWith(Oid.Parse("1.3.6.1.2.1.17"))), Number("1.3.6.1.4.1.9.9.46.1.3.1.1.2.1.1", 1), Number("1.3.6.1.4.1.9.9.46.1.3.1.1.2.1.20", 1), Number("1.3.6.1.4.1.9.9.46.1.3.1.1.2.1.1002", 1)];
        await using ISnmpListener edge = new ByCommunity(new Dictionary<string, ISnmpAgent>
        {
            ["public"] = new SnmpAgent(SnmpVariableSet.From(plain)),
            ["public@1"] = new SnmpAgent(SnmpVariableSet.From([Number("1.3.6.1.2.1.17.1.4.1.2.1", 101)])),
            ["public@20"] = new SnmpAgent(SnmpVariableSet.From([Number("1.3.6.1.2.1.17.1.4.1.2.7", 107), Learned(7)])),
        }).Serve();
        await using FathomHost fathom = Campus(("sw-1", edge));

        SnmpMachine seen = Assert.Single((await fathom.Environments["campus"].LocateAsync(Machine, fathom.Channels, Stop)).Seen);

        Assert.Equal(("Gi1/0/7", 20), (seen.Port, seen.Vlan));
    }

    [Fact]
    public async Task A_dark_switch_is_named_and_the_rest_still_answer()
    {
        await using ISnmpListener edge = Serve([.. Switch("sw-1", 2), Learned(7)]);
        await using FathomHost fathom = FathomHost.From(new FathomConfig().Environment("campus", campus => campus
            .Target("dark-1", "127.0.0.1:9", IdentityTests.Dark)
            .Target("sw-1", edge.EndPoint.ToString())));

        SnmpMachineSearch found = await fathom.Environments["campus"].LocateAsync(Machine, cancellationToken: Stop);

        Assert.Equal("dark-1", Assert.Single(found.Failures).Key);
        Assert.Equal("sw-1", Assert.Single(found.Seen).Target);
    }

    [Theory]
    [InlineData("a4:5e:60:01:00:0c", true)]
    [InlineData("A4-5E-60-01-00-0C", true)]
    [InlineData("a45e.6001.000c", true)]
    [InlineData("a45e6001000c", true)]
    [InlineData("10.0.1.12", false)]
    [InlineData("2001:db8::12", false)]
    public void A_machine_is_named_as_people_write_it(string text, bool isMac)
    {
        Assert.True(SnmpMachines.TryParse(text, out PhysicalAddress? mac, out IPAddress? address));
        Assert.Equal((isMac, !isMac), (mac is not null, address is not null));
        if (isMac) Assert.Equal(Machine, mac);
    }

    [Theory]
    [InlineData("core-1")]
    [InlineData("10.1")]
    [InlineData("1234")]
    [InlineData("")]
    public void What_is_neither_is_refused(string text) => Assert.False(SnmpMachines.TryParse(text, out _, out _));
}
