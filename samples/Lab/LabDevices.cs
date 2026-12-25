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
/// and holds one entry in its ARP cache. The values are fixed, so a read prints the same thing every time.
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
            ChassisA, "Gi1/0/1", "core-1", null).Serve(core2, Community, writeCommunity: Community);   // a lab: the read community writes too
        ISnmpListener first = Switch("core-1", ChassisA, "dc-a, rack 4",
            [("Gi1/0/1", IfMib.IfOperStatusValue.Up, 5_242_880u), ("Gi1/0/2", IfMib.IfOperStatusValue.Down, 0u)],
            ChassisB, "Gi1/0/24", "core-2", second.EndPoint.Address).Serve(core1, Community, writeCommunity: Community);   // a lab: the read community writes too
        return (first, second);
    }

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
            SysServices = 0,
            SysORLastChange = TimeSpan.Zero,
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
            IfLastChange = TimeSpan.Zero,
            IfInOctets = new Counter32(p.InOctets),
            IfOutOctets = new Counter32(p.InOctets / 2),
            // An idle lab: the counters are answered, and nothing has been counted.
            IfInUcastPkts = new Counter32(0),
            IfInNUcastPkts = new Counter32(0),
            IfInDiscards = new Counter32(0),
            IfInErrors = new Counter32(0),
            IfInUnknownProtos = new Counter32(0),
            IfOutUcastPkts = new Counter32(0),
            IfOutNUcastPkts = new Counter32(0),
            IfOutDiscards = new Counter32(0),
            IfOutErrors = new Counter32(0),
            IfOutQLen = 0,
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

        // The bridge table: that same machine is on core-2's second port, and core-1 has it on the uplink that leads there.
        int behind = name == "core-2" ? 2 : 1;
        SnmpVariableSet bridge = SnmpVariableSet.From([.. ports.Select((_, i) => new BridgeMib.Dot1dBasePortEntry { Index = [(uint)(i + 1)], Dot1dBasePort = i + 1, Dot1dBasePortIfIndex = i + 1 })])
            .With(SnmpVariableSet.From([new BridgeMib.Dot1dTpFdbEntry { Index = Oid.Parse("0.26.43.0.0.9"), Dot1dTpFdbAddress = PhysicalAddress.Parse("00-1A-2B-00-00-09"), Dot1dTpFdbPort = behind, Dot1dTpFdbStatus = BridgeMib.Dot1dTpFdbStatusValue.Learned }]));

        return system.With(interfaces).With(lldp).With(managed).With(arp).With(bridge);
    }
}
