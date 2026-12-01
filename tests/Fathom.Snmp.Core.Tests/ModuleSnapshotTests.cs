// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A MIB module, compiled into an object.</b> The generator turns each module into a <c>Snapshot</c>: every
/// scalar a property, every table a dictionary keyed by the typed INDEX its definition declares — including a
/// table that AUGMENTS another, and one indexed by another table's column. One explicit read fills it; from
/// there it is plain C#.
/// </summary>
public sealed class ModuleSnapshotTests
{
    private static Varbind Cell(Oid column, string index, SnmpValue value) => new(column.Concat(Oid.Parse(index)), value);

    private static SnmpVariableSet Switch(string name, int ports) => SnmpVariableSet.From(
    [
        new Varbind(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(name))),
        new Varbind(IfMib.IfNumber.Instance.ToOid(), SnmpValue.Integer(ports)),
        .. Enumerable.Range(1, ports).SelectMany(i => new[]
        {
            Cell(IfMib.IfIndex.Oid, $"{i}", SnmpValue.Integer(i)),
            Cell(IfMib.IfDescr.Oid, $"{i}", SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"eth{i}"))),
            Cell(IfMib.IfOperStatus.Oid, $"{i}", SnmpValue.Integer(i == 1 ? 1 : 2)),
            Cell(IfMib.IfName.Oid, $"{i}", SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"Gi0/{i}"))),   // ifXTable AUGMENTS ifEntry
        }),
        // ipNetToPhysicalTable: INDEX { ipNetToPhysicalIfIndex, ipNetToPhysicalNetAddressType, ipNetToPhysicalNetAddress }
        Cell(IpMib.IpNetToPhysicalPhysAddress.Oid, "1.1.4.10.0.0.9", SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E])),
    ], SnmpMib.Default);

    private static FathomConfiguration Site(params (string Name, IPEndPoint At)[] targets) => new FathomConfiguration()
        .Environment("lab", lab => lab.Scope("dallas", site =>
        {
            foreach ((string name, IPEndPoint at) in targets) site.Target(name, at.ToString());
        }));

    [Fact]
    public async Task A_module_reads_into_one_object_of_typed_scalars_and_keyed_tables()
    {
        await using ISnmpListener agent = Switch("core-1", ports: 2).Serve();
        using FathomContext context = FathomContext.From(Site(("core-1", agent.EndPoint)));

        IfMib.Snapshot ifMib = await context.Environments["lab"]["dallas"]["core-1"].SnapshotAsync<IfMib.Snapshot>();

        Assert.Equal(2, ifMib.IfNumber);
        Assert.Equal("eth2", ifMib.IfTable[2].IfDescr);                                            // keyed by ifIndex, an int
        Assert.Equal(IfMib.IfOperStatusValue.Up, ifMib.IfTable[1].IfOperStatus);
        Assert.Equal("Gi0/2", ifMib.IfXTable[2].IfName);                                           // AUGMENTS ifEntry: the same key
    }

    [Fact]
    public async Task A_multi_part_index_is_a_typed_tuple_key()
    {
        await using ISnmpListener agent = Switch("core-1", ports: 1).Serve();
        using FathomContext context = FathomContext.From(Site(("core-1", agent.EndPoint)));

        IpMib.Snapshot ipMib = await context.Environments.Targets["core-1"].SnapshotAsync<IpMib.Snapshot>();

        IpMib.IpNetToPhysicalEntry arp = ipMib.IpNetToPhysicalTable[(1, IpMib.InetAddressType.Ipv4, IPAddress.Parse("10.0.0.9"))];
        Assert.Equal(System.Net.NetworkInformation.PhysicalAddress.Parse("00-1A-2B-3C-4D-5E"), arp.IpNetToPhysicalPhysAddress);
    }

    [Fact]
    public async Task A_site_reads_one_module_object_per_target()
    {
        await using ISnmpListener core1 = Switch("core-1", ports: 2).Serve();
        await using ISnmpListener core2 = Switch("core-2", ports: 4).Serve();
        using FathomContext context = FathomContext.From(Site(("core-1", core1.EndPoint), ("core-2", core2.EndPoint)));

        IReadOnlyDictionary<string, IfMib.Snapshot> modules = await context.Environments["lab"]["dallas"].SnapshotAsync<IfMib.Snapshot>();

        Assert.Equal(2, modules["core-1"].IfTable.Count);
        Assert.Equal(4, modules["core-2"].IfTable.Count);                                          // never merged across devices
        Assert.Equal("eth4", modules["core-2"].IfTable[4].IfDescr);
    }

    [Fact]
    public void An_augmenting_row_takes_the_augmented_rows_key()
    {
        Assert.Equal("3", IfMib.IfXEntry.Key(ifIndex: 3).ToString());
        Assert.Equal("3.6.0.26.43.60.77.94", IfMib.IfRcvAddressEntry.Key(3, System.Net.NetworkInformation.PhysicalAddress.Parse("00-1A-2B-3C-4D-5E")).ToString());
    }
}
