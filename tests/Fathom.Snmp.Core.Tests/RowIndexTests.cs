// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net.NetworkInformation;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A row without its index is not a row.</b> SMIv2 puts a table's identifying values in the row's OID,
/// not in its columns, and marks those columns <c>not-accessible</c> precisely because the OID already
/// carries them (RFC 2578 §7.7). An agent therefore never answers them, so a row bound only from the columns
/// it received has <c>null</c> where its identity should be.
/// <para>
/// The corpus already carries 449 INDEX clauses, 41 AUGMENTS and 24 IMPLIED. Nothing reads them: the runtime
/// loader stops at field 9, and the generator parses INDEX into <c>Entry.Index</c> and never reads it back.
/// 114 of the 449 shipped tables — a quarter — have an INDEX naming at least one <c>not-accessible</c>
/// column, including <c>ipAddressTable</c> and the LLDP remote-system family topology discovery walks.
/// </para>
/// <para>
/// <see cref="TypedMibTests"/> reads <c>ifTable</c>, whose index column <c>ifIndex</c> is <c>read-only</c> —
/// one of the 29% where the agent answers the index as an ordinary column and the defect is invisible. These
/// tests use tables where it is not. Defect ids are from the September 2026 review.
/// </para>
/// </summary>
public class RowIndexTests
{
    private static FathomConfig Reaching(string name, System.Net.IPEndPoint endpoint)
        => new FathomConfig().Environment("lab", lab => lab.Target(name, endpoint.ToString()));

    /// <summary>
    /// One <c>ipAddressTable</c> row for 10.0.0.1. Its INDEX is <c>{ ipAddressAddrType, ipAddressAddr }</c>,
    /// both <c>not-accessible</c>, so the instance suffix is <c>1.4.10.0.0.1</c> — type <c>ipv4(1)</c>, then
    /// a length-prefixed four-octet address. Only the accessible columns are served, because only those are
    /// what a real agent answers.
    /// </summary>
    private static SnmpVariableSet OneAddress() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.1.4.10.0.0.1"), SnmpValue.Integer(3)),   // ipAddressIfIndex
        new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.4.1.4.10.0.0.1"), SnmpValue.Integer(1)),   // ipAddressType = unicast
        new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.6.1.4.10.0.0.1"), SnmpValue.Integer(2)),   // ipAddressOrigin = manual
    ], SnmpMib.Default);

    // ── B1: the index is decoded from the row's OID ────────────────────────────────────────────────

    /// <summary>
    /// <b>B1.</b> The row knows which address it is about. This is the whole point of the table, and it is
    /// the field a caller will key on, join on and display.
    /// </summary>
    [Fact]
    public async Task A_row_carries_the_index_the_agent_never_sent()
    {
        await using ISnmpListener agent = OneAddress().Serve();
        await using FathomHost fathom = FathomHost.From(Reaching("core-1", agent.EndPoint));

        IReadOnlyDictionary<(IpMib.InetAddressType, SnmpInetAddress), IpMib.IpAddressEntry> rows =
            await fathom.Environments["lab"].Targets["core-1"].GetAsync(IpMib.IpAddressTable);

        IpMib.IpAddressEntry row = Assert.Single(rows).Value;
        Assert.Same(row, rows[(IpMib.InetAddressType.Ipv4, System.Net.IPAddress.Parse("10.0.0.1"))]);   // keyed by the INDEX, typed
        Assert.Equal(3, row.IpAddressIfIndex);                                  // an accessible column: already works
        Assert.Equal(IpMib.InetAddressType.Ipv4, row.IpAddressAddrType);        // first index component
        Assert.Equal(System.Net.IPAddress.Parse("10.0.0.1"), row.IpAddressAddr);  // the INDEX, decoded -- and typed as what InetAddress means
    }

    /// <summary>
    /// <b>B1.</b> Two rows must be distinguishable by their index alone. With the index columns unbound, every
    /// row in the table carries the same <c>null</c> there — so a caller grouping or keying on the address
    /// collapses the whole table into one bucket.
    /// </summary>
    [Fact]
    public async Task Two_rows_are_distinguishable_by_their_index()
    {
        SnmpVariableSet two = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.1.4.10.0.0.1"), SnmpValue.Integer(3)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.4.1.4.10.0.0.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.1.4.10.0.0.2"), SnmpValue.Integer(4)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.4.1.4.10.0.0.2"), SnmpValue.Integer(1)),
        ], SnmpMib.Default);

        await using ISnmpListener agent = two.Serve();
        await using FathomHost fathom = FathomHost.From(Reaching("core-1", agent.EndPoint));

        IReadOnlyDictionary<(IpMib.InetAddressType, SnmpInetAddress), IpMib.IpAddressEntry> rows =
            await fathom.Environments["lab"].Targets["core-1"].GetAsync(IpMib.IpAddressTable);

        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows.Values.Select(r => r.IpAddressAddr).Distinct().Count());
    }

    /// <summary>
    /// <b>An InetAddress is its octets, whatever its type (RFC 4001 §3).</b> Read as an IPAddress, the zoned ones and
    /// the name were all <see langword="null"/>, and the five rows below were two keys. Each is its own key, and reads
    /// as what its type says: an address, an address in a zone, or a name.
    /// </summary>
    [Fact]
    public async Task Zoned_addresses_and_names_are_rows_of_their_own()
    {
        SnmpVariableSet five = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.1.4.10.0.0.1"), SnmpValue.Integer(1)),                         // ipv4 10.0.0.1
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.3.8.10.0.0.1.0.0.0.3"), SnmpValue.Integer(2)),                 // ipv4z 10.0.0.1%3
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.3.8.10.0.0.1.0.0.0.5"), SnmpValue.Integer(3)),                 // ipv4z 10.0.0.1%5
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.4.20.254.128.0.0.0.0.0.0.0.0.0.0.0.0.0.1.0.0.0.4"), SnmpValue.Integer(4)), // ipv6z fe80::1%4
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.34.1.3.16.6.114.111.117.116.101.114"), SnmpValue.Integer(5)),         // dns router
        ], SnmpMib.Default);

        await using ISnmpListener agent = five.Serve();
        await using FathomHost fathom = FathomHost.From(Reaching("core-1", agent.EndPoint));

        IReadOnlyDictionary<(IpMib.InetAddressType, SnmpInetAddress), IpMib.IpAddressEntry> rows =
            await fathom.Environments["lab"].Targets["core-1"].GetAsync(IpMib.IpAddressTable);

        Assert.Equal(5, rows.Count);
        Assert.Equal(1, rows[(IpMib.InetAddressType.Ipv4, System.Net.IPAddress.Parse("10.0.0.1"))].IpAddressIfIndex);
        IpMib.IpAddressEntry zoned = rows[(IpMib.InetAddressType.Ipv4z, SnmpInetAddress.Parse("10.0.0.1%5"))];
        Assert.Equal(3, zoned.IpAddressIfIndex);
        Assert.Equal((System.Net.IPAddress.Parse("10.0.0.1"), 5u), (zoned.IpAddressAddr.Address, zoned.IpAddressAddr.Zone));
        IpMib.IpAddressEntry linkLocal = rows[(IpMib.InetAddressType.Ipv6z, System.Net.IPAddress.Parse("fe80::1%4"))];
        Assert.Equal(4, linkLocal.IpAddressIfIndex);
        Assert.Equal(4, linkLocal.IpAddressAddr.Address!.ScopeId);
        Assert.Equal("router", rows[(IpMib.InetAddressType.Dns, SnmpInetAddress.Parse("router"))].IpAddressAddr.Host);
        Assert.Equal(["10.0.0.1", "10.0.0.1%3", "10.0.0.1%5", "fe80::1%4", "router"], rows.Keys.Select(key => key.Item2.ToString()));
    }

    /// <summary>
    /// <b>B1 — the model must be able to say what a table is indexed by.</b> The shipped corpus already
    /// carries the INDEX clause for every table that has one, and <see cref="MibNode"/> has nowhere to put
    /// it, so the runtime loader drops it at field 9.
    /// <para>
    /// That the assertion below cannot be written against the model <i>is</i> the finding. An index is not a
    /// detail of table shaping — it is what identifies a row, so it belongs on the node beside
    /// <see cref="MibNode.Access"/> and <see cref="MibNode.Syntax"/>. Until it does, no amount of work in the
    /// generator or the reader can put a row's identity where a caller can reach it.
    /// </para>
    /// </summary>
    [Fact]
    public void The_model_holds_the_index_clause_the_corpus_ships()
    {
        System.Reflection.Assembly core = typeof(SnmpMib).Assembly;
        string name = core.GetManifestResourceNames().Single(n => n.EndsWith("mib-index.tsv", StringComparison.Ordinal));
        using Stream stream = core.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);

        int rows = 0, indexed = 0;
        while (reader.ReadLine() is { } line)
        {
            string[] fields = line.Split('\t');
            if (fields.Length < 12 || fields[3] != "row") continue;
            rows++;
            if (fields[10].Length > 0) indexed++;
        }

        Assert.True(rows > 400, $"the corpus ships {rows} table rows");
        Assert.Equal(rows, indexed);        // every shipped row declares its INDEX, and nothing reads it

        // The corpus says it; the model must be able to hold it. MibNode carries Name, Oid, Module, Kind,
        // Syntax, Access, DisplayHint, Units, Description and Enumeration -- and no index, so the value
        // counted above cannot reach a caller by any route. Asserting its ABSENCE here would ratify the
        // defect the way TableTests.cs:255 does; this asserts the shape the fix must create.
        Assert.Contains(typeof(MibNode).GetProperties(), p => p.Name == "Index");
    }

    // ── the other direction: a row named by its INDEX values, typed from the clause ────────────────

    /// <summary>
    /// <b>A key is the INDEX clause, typed.</b> The generator reads each table's INDEX and writes a <c>Key</c>
    /// whose parameters are its columns, named and typed as the MIB declares them; the arcs follow RFC 2578
    /// §7.7 — one for an integer, a length then the octets for a variable string, the octets alone for a
    /// fixed-size one.
    /// </summary>
    [Fact]
    public void A_key_encodes_its_index_values_as_the_rfc_places_them()
    {
        Assert.Equal("3", IfMib.IfEntry.Key(ifIndex: 3).ToString());
        Assert.Equal("1.4.10.0.0.1", IpMib.IpAddressEntry.Key(IpMib.InetAddressType.Ipv4, System.Net.IPAddress.Parse("10.0.0.1")).ToString());
        Assert.Equal("3.1.4.10.0.0.1", IpMib.IpNetToPhysicalEntry.Key(3, IpMib.InetAddressType.Ipv4, System.Net.IPAddress.Parse("10.0.0.1")).ToString());
        Assert.Equal(
            "0.26.43.60.77.94",                                                                 // MacAddress is SIZE (6): no length arc
            BridgeMib.Dot1dTpFdbEntry.Key(System.Net.NetworkInformation.PhysicalAddress.Parse("00-1A-2B-3C-4D-5E")).ToString());
    }

    /// <summary>A key and the decoder agree: what one writes, the other reads back, for every shape §7.7 has.</summary>
    [Fact]
    public void Join_and_split_are_inverses()
    {
        SnmpValue?[] values =
        [
            SnmpValue.Integer(7),
            SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E]),
            SnmpValue.OctetString("ab"u8.ToArray()),
            SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6")),
        ];
        Oid index = MibValues.JoinIndex(values, implied: true, fixedLengths: [0, 6, 0, 0]);
        SnmpValue?[] back = MibValues.SplitIndex(index, [SmiType.Integer, SmiType.OctetString, SmiType.OctetString, SmiType.ObjectIdentifier], implied: true, fixedLengths: [0, 6, 0, 0]);

        Assert.Equal("7.0.26.43.60.77.94.2.97.98.1.3.6", index.ToString());                    // fixed: bare; variable: prefixed; IMPLIED last: bare
        Assert.Equal(values, back);
        Assert.Throws<ArgumentException>(() => MibValues.JoinIndex([SnmpValue.OctetString([1, 2])], fixedLengths: [6]));
    }

    /// <summary>A row and a cell are read by key: no arcs, no strings — the MIB's own names and types.</summary>
    [Fact]
    public async Task A_row_and_a_cell_are_read_by_their_key()
    {
        await using ISnmpListener agent = OneAddress().Serve();
        await using FathomHost fathom = FathomHost.From(Reaching("core-1", agent.EndPoint));
        IFathomTargetNode core1 = fathom.Environments["lab"].Targets["core-1"];
        MibRowKey<IpMib.IpAddressEntry> address = IpMib.IpAddressEntry.Key(IpMib.InetAddressType.Ipv4, System.Net.IPAddress.Parse("10.0.0.1"));

        IpMib.IpAddressEntry row = await core1.GetAsync(address);
        int ifIndex = await core1.GetAsync(IpMib.IpAddressIfIndex, address);

        Assert.Equal(3, row.IpAddressIfIndex);
        Assert.Equal(System.Net.IPAddress.Parse("10.0.0.1"), row.IpAddressAddr);
        Assert.Equal(3, ifIndex);
    }

    /// <summary>
    /// A fixed-size string in an INDEX is its octets alone, and the decoder now reads it that way: a MAC
    /// learned on a bridge port reads back as that MAC, where the length-first reading took its first octet
    /// for a length.
    /// </summary>
    [Fact]
    public async Task A_fixed_size_index_decodes_without_a_length_arc()
    {
        var mac = System.Net.NetworkInformation.PhysicalAddress.Parse("00-1A-2B-3C-4D-5E");
        Oid key = BridgeMib.Dot1dTpFdbEntry.Key(mac).Index;
        await using ISnmpListener agent = SnmpVariableSet.From(
        [
            new Varbind(BridgeMib.Dot1dTpFdbPort.Oid.Concat(key), SnmpValue.Integer(12)),
        ], SnmpMib.Default).Serve();
        await using FathomHost fathom = FathomHost.From(Reaching("sw-1", agent.EndPoint));

        IReadOnlyDictionary<PhysicalAddress, BridgeMib.Dot1dTpFdbEntry> rows = await fathom.Environments["lab"].Targets["sw-1"].GetAsync(BridgeMib.Dot1dTpFdbTable);

        BridgeMib.Dot1dTpFdbEntry learned = rows[mac];
        Assert.Equal(mac, learned.Dot1dTpFdbAddress);
        Assert.Equal(12, learned.Dot1dTpFdbPort);
    }

    /// <summary>
    /// <b>An index an agent got wrong is a row with nothing to say, never a failure of the read.</b> A length arc
    /// beyond the arcs that follow it (2147483647 overflowed the bound and asked for a two-gigabyte array), an octet
    /// above 255 (truncated into a different string), and an IpAddress of fewer than four arcs (read as an INTEGER)
    /// each leave that entry and the ones after it null (RFC 2578 §7.7).
    /// </summary>
    [Theory]
    [InlineData(new uint[] { 2147483647, 65 }, SmiType.OctetString)]
    [InlineData(new uint[] { 4294967295, 65 }, SmiType.OctetString)]
    [InlineData(new uint[] { 3, 65, 300, 66 }, SmiType.OctetString)]
    [InlineData(new uint[] { 2147483647, 1, 3 }, SmiType.ObjectIdentifier)]
    [InlineData(new uint[] { 10, 0, 0, 256 }, SmiType.IpAddress)]
    [InlineData(new uint[] { 10, 0, 0 }, SmiType.IpAddress)]
    public void A_malformed_index_yields_nulls_and_never_throws(uint[] arcs, SmiType kind)
    {
        SnmpValue?[] values = MibValues.SplitIndex(Oid.Create(arcs), [kind, SmiType.Integer]);

        Assert.Equal([null, null], values);
    }

    /// <summary>The well-formed shapes beside them still read, so the refusal is of the malformed and nothing else.</summary>
    [Fact]
    public void A_well_formed_index_of_each_shape_still_reads()
    {
        Assert.Equal("AB", MibValues.SplitIndex(Oid.Create([2, 65, 66, 7]), [SmiType.OctetString, SmiType.Integer])[0]!.Value.As<string>());
        Assert.Equal(new System.Net.IPAddress([10, 0, 0, 255]), MibValues.SplitIndex(Oid.Create([10, 0, 0, 255, 7]), [SmiType.IpAddress, SmiType.Integer])[0]!.Value.As<System.Net.IPAddress>());
        Assert.Equal(Oid.Create([1, 3]), MibValues.SplitIndex(Oid.Create([2, 1, 3, 7]), [SmiType.ObjectIdentifier, SmiType.Integer])[0]!.Value.AsOid());
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public void A_fixed_index_and_a_final_implied_index_have_no_length_prefix()
    {
        SnmpValue?[] values = [SnmpValue.OctetString("abc"), SnmpValue.OctetString("ef")];
        Oid key = MibValues.JoinIndex(values, implied: true, fixedLengths: [3, 0]);
        Assert.Equal(Oid.Parse("97.98.99.101.102"), key);
        Assert.Equal(values, MibValues.SplitIndex(key, [SmiType.OctetString, SmiType.OctetString], implied: true, fixedLengths: [3, 0]));
    }

    [Fact]
    public void An_index_preserves_unsigned_syntax_and_rejects_unconsumed_or_out_of_range_arcs()
    {
        SnmpValue?[] values = [SnmpValue.Gauge32(uint.MaxValue), SnmpValue.TimeTicks(17), SnmpValue.Counter32(8)];
        Oid index = MibValues.JoinIndex(values);
        Assert.Equal(values, MibValues.SplitIndex(index, [SmiType.Gauge32, SmiType.TimeTicks, SmiType.Counter32]));
        Assert.Null(Assert.Single(MibValues.SplitIndex(index, [SmiType.Gauge32])));
        Assert.Null(Assert.Single(MibValues.SplitIndex(new Oid([uint.MaxValue]), [SmiType.Integer])));
        Assert.Throws<ArgumentException>(() => MibValues.JoinIndex([SnmpValue.Integer(uint.MaxValue)]));
        Assert.Throws<ArgumentException>(() => MibValues.JoinIndex([SnmpValue.OctetString([])], implied: true));
        Assert.Throws<ArgumentException>(() => MibValues.JoinIndex([SnmpValue.Counter64(8)]));
    }

    [Fact]
    public void An_organizational_identifier_stays_binary_in_a_generated_key()
    {
        SnmpValue oui = SnmpValue.OctetString([128, 0, 255]);
        Assert.Equal("0.1.2.128.0.255.3.4", LldpMib.LldpRemOrgDefInfoEntry.Key(TimeSpan.Zero, 1, 2, oui, 3, 4).ToString());
    }

    [Fact]
    public void An_smiv1_network_address_index_includes_the_address_family()
    {
        MibNode address = SnmpMib.Default["RFC1213-MIB::atNetAddress"];
        Assert.Equal(SmiType.IpAddress, address.Syntax);
        Assert.Equal(5, address.FixedLength);
        SnmpValue ip = SnmpValue.IpAddress(new byte[] { 192, 0, 2, 1 });
        Oid key = MibValues.JoinIndex([ip], fixedLengths: [address.FixedLength]);
        Assert.Equal("1.192.0.2.1", key.ToString());
        Assert.Equal(ip, Assert.Single(MibValues.SplitIndex(key, [SmiType.IpAddress], fixedLengths: [5])));
        Assert.Null(Assert.Single(MibValues.SplitIndex(new Oid([2, 192, 0, 2, 1]), [SmiType.IpAddress], fixedLengths: [5])));
    }
}
