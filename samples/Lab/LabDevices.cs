// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom.Samples.Lab;

/// <summary>
/// <b>The lab every PowerShell example runs against.</b> Two switches, <c>core-1</c> and <c>core-2</c>, cabled
/// to each other: each answers SNMPv2-MIB, IF-MIB, LLDP-MIB and IP-MIB, says over LLDP who is on its uplink,
/// and holds one entry in its ARP cache. They route too: OSPF and IS-IS to each other over the cable, and iBGP
/// between their loopbacks (OSPF-MIB, ISIS-MIB, BGP4-MIB), with core-1 holding two upstream BGP sessions, one up
/// and one not. The values are fixed, so a read prints the same thing every time.
/// </summary>
/// <remarks>
/// <c>dotnet run --project samples/Lab</c> serves them on <c>127.0.0.1:1161</c> and <c>127.0.0.1:1162</c> for a
/// reader; the documentation tests serve the very same devices from this file on ports of their own.
/// </remarks>
public static class LabDevices
{
    /// <summary>The community both switches answer; any other is met with silence, as SNMP requires.</summary>
    /// <remarks>
    /// It is also the community they accept writes from, which no real device should do: this is a lab, and
    /// the documentation's <c>Set-SnmpValue</c> examples write to it. An agent grants SET only to the write
    /// community it is given, so the lab gives this one explicitly (see <see cref="Serve"/>).
    /// </remarks>
    public const string Community = "public";

    private static readonly byte[] ChassisA = [0x00, 0x1A, 0x2B, 0x00, 0x00, 0x01];
    private static readonly byte[] ChassisB = [0x00, 0x1A, 0x2B, 0x00, 0x00, 0x02];

    /// <summary>Serve both switches. A port of zero is any free one.</summary>
    /// <param name="core1">Where core-1 listens.</param>
    /// <param name="core2">Where core-2 listens.</param>
    public static (ISnmpListener Core1, ISnmpListener Core2) Serve(IPEndPoint core1, IPEndPoint core2)
    {
        ISnmpListener second = Switch("core-2", ChassisB, "dc-a, rack 5",
            [("Gi1/0/24", IfMib.IfOperStatusValue.Up, 7_340_032u), ("Gi1/0/23", IfMib.IfOperStatusValue.Up, 1_048_576u)],
            ChassisA, "Gi1/0/1", "core-1", null)
            .With(Router("10.255.0.2", "10.40.0.1", "10.255.0.1", [("10.255.0.1", "10.255.0.1", Bgp4Mib.BgpPeerStateValue.Established, 64512)]))
            .Serve(core2, Community, writeCommunity: Community);   // a lab: the read community writes too
        ISnmpListener first = Switch("core-1", ChassisA, "dc-a, rack 4",
            [("Gi1/0/1", IfMib.IfOperStatusValue.Up, 5_242_880u), ("Gi1/0/2", IfMib.IfOperStatusValue.Down, 0u)],
            ChassisB, "Gi1/0/24", "core-2", second.EndPoint.Address)
            .With(Router("10.255.0.1", "10.40.0.2", "10.255.0.2",
            [
                ("10.255.0.2", "10.255.0.2", Bgp4Mib.BgpPeerStateValue.Established, 64512),       // iBGP to core-2's loopback
                ("192.0.2.1", "192.0.2.1", Bgp4Mib.BgpPeerStateValue.Established, 64500),         // an upstream
                ("198.51.100.1", "0.0.0.0", Bgp4Mib.BgpPeerStateValue.Active, 64501),             // a second upstream, not up
            ]))
            .Serve(core1, Community, writeCommunity: Community);   // a lab: the read community writes too
        return (first, second);
    }

    // One switch as a router, as OSPF-MIB, BGP4-MIB and ISIS-MIB describe it: its router id (the IS-IS system id made from
    // it the usual way, 10.255.0.1 as 0102.5500.0001), the other switch as its OSPF neighbour and IS-IS adjacency across
    // the cable, and its BGP sessions, all in AS 64512.
    private static SnmpVariableSet Router(string routerId, string neighborAddress, string neighborId, (string Address, string Identifier, Bgp4Mib.BgpPeerStateValue State, int RemoteAs)[] peers)
    {
        SnmpVariableSet own = SnmpVariableSet.From(
        [
            new Varbind(OspfMib.OspfRouterId.Instance.ToOid(), SnmpValue.IpAddress(IPAddress.Parse(routerId))),
            new Varbind(Bgp4Mib.BgpLocalAs.Instance.ToOid(), SnmpValue.Integer(64512)),
            new Varbind(Bgp4Mib.BgpIdentifier.Instance.ToOid(), SnmpValue.IpAddress(IPAddress.Parse(routerId))),
            new Varbind(IsisMib.IsisSysID.Instance.ToOid(), SnmpValue.OctetString(SystemId(routerId))),
        ]);

        SnmpVariableSet ospf = SnmpVariableSet.From(
        [
            new OspfMib.OspfNbrEntry { Index = Oid.Parse($"{neighborAddress}.0"), OspfNbrIpAddr = IPAddress.Parse(neighborAddress), OspfNbrRtrId = IPAddress.Parse(neighborId), OspfNbrPriority = 1, OspfNbrState = OspfMib.OspfNbrStateValue.Full },
        ]);

        SnmpVariableSet bgp = SnmpVariableSet.From(peers.Select(peer => new Bgp4Mib.BgpPeerEntry
        {
            Index = Oid.Parse(peer.Address),
            BgpPeerIdentifier = IPAddress.Parse(peer.Identifier),
            BgpPeerState = peer.State,
            BgpPeerAdminStatus = Bgp4Mib.BgpPeerAdminStatusValue.Start,
            BgpPeerRemoteAddr = IPAddress.Parse(peer.Address),
            BgpPeerRemoteAs = peer.RemoteAs,
        }).ToArray());

        // The system id is six octets that are not text, so the adjacency is written as its two cells rather than a typed row.
        SnmpVariableSet isis = SnmpVariableSet.From(
        [
            new Varbind(IsisMib.IsisISAdjState.Oid.Concat(Oid.Parse("1.1")), SnmpValue.Integer((long)IsisMib.IsisISAdjStateValue.Up)),
            new Varbind(IsisMib.IsisISAdjNeighSysID.Oid.Concat(Oid.Parse("1.1")), SnmpValue.OctetString(SystemId(neighborId))),
        ]).With(SnmpVariableSet.From(
        [
            new IsisMib.IsisISAdjIPAddrEntry { Index = Oid.Parse("1.1.1"), IsisISAdjIPAddrType = IsisMib.InetAddressType.Ipv4, IsisISAdjIPAddrAddress = IPAddress.Parse(neighborAddress) },
        ]));

        return own.With(ospf).With(bgp).With(isis);
    }

    // 10.255.0.1 -> 0102.5500.0001: each octet as three decimal digits, the twelve digits read as six bytes of hex.
    private static byte[] SystemId(string routerId)
        => Convert.FromHexString(string.Concat(IPAddress.Parse(routerId).GetAddressBytes().Select(b => b.ToString("D3", System.Globalization.CultureInfo.InvariantCulture))));

    // One switch as SNMPv2-MIB, IF-MIB, LLDP-MIB and IP-MIB describe it. Port 1 is the uplink to the other switch.
    private static SnmpVariableSet Switch(
        string name, byte[] chassis, string location,
        (string Descr, IfMib.IfOperStatusValue Status, uint InOctets)[] ports,
        byte[] remoteChassis, string remotePortId, string remoteName, IPAddress? remoteAddress)
    {
        SnmpVariableSet system = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup
        {
            SysName = name,
            SysDescr = "Fathom lab switch",
            SysContact = "noc@example.net",
            SysLocation = location,
            SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"),
            SysUpTime = new TimeSpan(3, 4, 5, 6),
        }).With(SnmpVariableSet.From(
        [
            new SnmpV2Mib.SysOREntry { Index = Oid.Parse("1"), SysORID = IfMib.Module.Identity!.Value, SysORDescr = "IF-MIB", SysORUpTime = TimeSpan.Zero },
            new SnmpV2Mib.SysOREntry { Index = Oid.Parse("2"), SysORID = LldpMib.Module.Identity!.Value, SysORDescr = "LLDP-MIB", SysORUpTime = TimeSpan.Zero },
            new SnmpV2Mib.SysOREntry { Index = Oid.Parse("3"), SysORID = IpMib.Module.Identity!.Value, SysORDescr = "IP-MIB", SysORUpTime = TimeSpan.Zero },
        ]));

        SnmpVariableSet interfaces = SnmpVariableSet.From(ports.Select((p, i) => new IfMib.IfEntry
        {
            Index = Oid.Parse((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            IfIndex = i + 1,
            IfDescr = p.Descr,
            IfType = IfMib.IANAifType.EthernetCsmacd,
            IfMtu = 1500,
            IfSpeed = 1_000_000_000u,
            IfAdminStatus = IfMib.IfAdminStatusValue.Up,
            IfOperStatus = p.Status,
            IfInOctets = new Counter32(p.InOctets),
            IfOutOctets = new Counter32(p.InOctets / 2),
        }).ToArray());

        SnmpVariableSet lldp = SnmpVariableSet.From(
        [
            new Varbind(LldpMib.LldpLocChassisIdSubtype.Instance.ToOid(), SnmpValue.Integer((long)LldpMib.LldpChassisIdSubtype.MacAddress)),
            new Varbind(LldpMib.LldpLocChassisId.Instance.ToOid(), SnmpValue.OctetString(chassis)),
        ]).With(SnmpVariableSet.From(
        [
            new LldpMib.LldpLocPortEntry { Index = Oid.Parse("1"), LldpLocPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName, LldpLocPortId = Encoding.ASCII.GetBytes(ports[0].Descr), LldpLocPortDesc = "uplink" },
        ])).With(SnmpVariableSet.From(
        [
            new LldpMib.LldpRemEntry { Index = Oid.Parse("0.1.1"), LldpRemChassisIdSubtype = LldpMib.LldpChassisIdSubtype.MacAddress, LldpRemChassisId = remoteChassis, LldpRemPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName, LldpRemPortId = Encoding.ASCII.GetBytes(remotePortId), LldpRemSysName = remoteName },
        ]));

        SnmpVariableSet managed = remoteAddress is null
            ? SnmpVariableSet.Empty()
            : SnmpVariableSet.From([new LldpMib.LldpRemManAddrEntry { Index = Oid.Parse($"0.1.1.1.4.{remoteAddress}"), LldpRemManAddrIfSubtype = LldpMib.LldpManAddrIfSubtype.IfIndex, LldpRemManAddrIfId = 1 }]);

        // The neighbour cache: 10.40.0.9 at 00-1A-2B-00-00-09 on interface 1.
        SnmpVariableSet arp = SnmpVariableSet.From(
        [
            new IpMib.IpNetToPhysicalEntry { Index = Oid.Parse("1.1.4.10.40.0.9"), IpNetToPhysicalPhysAddress = PhysicalAddress.Parse("00-1A-2B-00-00-09"), IpNetToPhysicalType = IpMib.IpNetToPhysicalTypeValue.Dynamic, IpNetToPhysicalState = IpMib.IpNetToPhysicalStateValue.Reachable },
        ]);

        return system.With(interfaces).With(lldp).With(managed).With(arp);
    }
}
