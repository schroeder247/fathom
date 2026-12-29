// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A conceptual table is a collection of rows, and a row is its columns by name.</b> The wire has no
/// rows — it has a walk of leaves whose OIDs happen to share a prefix — so the shaping is the MIB doing the
/// one job only it can do: saying which arc is the column and which arcs are the index.
/// </summary>
public class TableTests
{
    /// <summary>
    /// <b>A row's columns are in the order the agent sent them</b>, as the table's own documentation says. They were
    /// frozen into a dictionary that keeps no order, so a row whose columns the MIB does not name -- a vendor's, known
    /// by their arcs -- came back 3, 4, 5, 6, 7, 1, 2.
    /// </summary>
    [Fact]
    public void A_rows_columns_come_back_in_the_order_the_agent_sent_them()
    {
        Oid entry = SnmpMib.Default.Resolve("ifEntry").Oid;
        uint[] arcs = [.. Enumerable.Range(30, 22).Select(arc => (uint)arc)];          // columns no MIB in the corpus names
        IEnumerable<SnmpVariableSample> walk = arcs.Select(arc => new SnmpVariableSample(entry.Append(arc).Append(1), SnmpValue.Integer(arc), DateTimeOffset.UnixEpoch));

        SnmpRow row = Assert.Single(SnmpTable.Shape(SnmpMib.Default, "ifTable", walk));

        string[] sent = [.. arcs.Select(arc => arc.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        Assert.Equal(sent, row.Keys);
        Assert.Equal(sent, row.Select(cell => cell.Key));
        Assert.Equal(arcs.Select(arc => (long)arc), row.Values.Select(value => value.AsInt64()));
    }

    private static readonly SnmpMib Mib = SnmpMib.Default;

    /// <summary>
    /// <b>A row says what its OID says</b> (RFC 2578 §7.7). A switch's address table is indexed by VLAN and MAC address,
    /// both <c>not-accessible</c>, so the walk answers only the port: the row had a port and seven bare arcs, and the
    /// two things the table is read for were in the arcs. A <c>MacAddress</c> is six octets with no length before them.
    /// </summary>
    [Fact]
    public void A_row_has_the_index_objects_the_agent_cannot_answer()
    {
        SnmpRow row = Assert.Single(SnmpTable.Shape(Mib, "dot1qTpFdbTable", [Cell(Mib, "dot1qTpFdbPort", 20, 164, 94, 96, 1, 2, 3)]));

        Assert.Equal(["dot1qFdbId", "dot1qTpFdbAddress", "dot1qTpFdbPort"], row.Keys);
        Assert.Equal(20, row.Get<int>("dot1qFdbId"));
        Assert.Equal("A4:5E:60:01:02:03", Mib.Format(row["dot1qTpFdbAddress"], Mib.Find("dot1qTpFdbAddress")));
        Assert.Equal("20.164.94.96.1.2.3", row.Index.ToString());
    }

    /// <summary>
    /// A vendor's module says <c>MacAddress</c> and never how long one is: the convention does, the module's own or the
    /// corpus's. An augmenting row is indexed as the row it augments, and an index cut short says what it reached.
    /// </summary>
    [Fact]
    public void An_imported_tables_index_is_read_by_its_conventions()
    {
        const string text = """
            ACME-CLIENT-MIB DEFINITIONS ::= BEGIN
            IMPORTS OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI MacAddress, TEXTUAL-CONVENTION FROM SNMPv2-TC;
            AcmeTag ::= TEXTUAL-CONVENTION STATUS current DESCRIPTION "Two octets." SYNTAX OCTET STRING (SIZE (2))
            acmeClientTable OBJECT-TYPE SYNTAX SEQUENCE OF AcmeClientEntry MAX-ACCESS not-accessible STATUS current DESCRIPTION "Clients." ::= { enterprises 99999 1 }
            acmeClientEntry OBJECT-TYPE SYNTAX AcmeClientEntry MAX-ACCESS not-accessible STATUS current DESCRIPTION "One." INDEX { acmeClientMac, acmeClientTag } ::= { acmeClientTable 1 }
            AcmeClientEntry ::= SEQUENCE { acmeClientMac MacAddress, acmeClientTag AcmeTag, acmeClientSignal Integer32 }
            acmeClientMac OBJECT-TYPE SYNTAX MacAddress MAX-ACCESS not-accessible STATUS current DESCRIPTION "Who." ::= { acmeClientEntry 1 }
            acmeClientTag OBJECT-TYPE SYNTAX AcmeTag MAX-ACCESS not-accessible STATUS current DESCRIPTION "Tag." ::= { acmeClientEntry 2 }
            acmeClientSignal OBJECT-TYPE SYNTAX Integer32 MAX-ACCESS read-only STATUS current DESCRIPTION "Signal." ::= { acmeClientEntry 3 }
            acmeMoreTable OBJECT-TYPE SYNTAX SEQUENCE OF AcmeMoreEntry MAX-ACCESS not-accessible STATUS current DESCRIPTION "More." ::= { enterprises 99999 2 }
            acmeMoreEntry OBJECT-TYPE SYNTAX AcmeMoreEntry MAX-ACCESS not-accessible STATUS current DESCRIPTION "One." AUGMENTS { acmeClientEntry } ::= { acmeMoreTable 1 }
            AcmeMoreEntry ::= SEQUENCE { acmeMoreRate Integer32 }
            acmeMoreRate OBJECT-TYPE SYNTAX Integer32 MAX-ACCESS read-only STATUS current DESCRIPTION "Rate." ::= { acmeMoreEntry 1 }
            END
            """;
        SnmpMib mib = Mib.With(SmiImporter.Import([("ACME-CLIENT-MIB.mib", text)], Mib));

        SnmpRow client = Assert.Single(SnmpTable.Shape(mib, "acmeClientTable", [Cell(mib, "acmeClientSignal", 0, 26, 43, 1, 2, 3, 104, 105)]));
        SnmpRow more = Assert.Single(SnmpTable.Shape(mib, "acmeMoreTable", [Cell(mib, "acmeMoreRate", 0, 26, 43, 1, 2, 3, 104, 105)]));
        SnmpRow cut = Assert.Single(SnmpTable.Shape(mib, "acmeClientTable", [Cell(mib, "acmeClientSignal", 0, 26, 43, 1, 2, 3)]));

        Assert.Equal(6, mib["acmeClientMac"].FixedLength);
        Assert.Equal(2, mib["acmeClientTag"].FixedLength);
        Assert.Equal(["acmeClientMac", "acmeClientTag", "acmeClientSignal"], client.Keys);
        Assert.Equal("00:1A:2B:01:02:03", mib.Format(client["acmeClientMac"], mib.Find("acmeClientMac")));
        Assert.Equal("hi"u8, client["acmeClientTag"].AsBytes());
        Assert.Equal(["acmeClientMac", "acmeClientTag", "acmeMoreRate"], more.Keys);
        Assert.Equal(["acmeClientMac", "acmeClientSignal"], cut.Keys);
    }

    private static SnmpVariableSample Cell(SnmpMib mib, string column, params uint[] index)
        => new(index.Aggregate(mib.Resolve(column).Oid, (oid, arc) => oid.Append(arc)), SnmpValue.Integer(7), DateTimeOffset.UnixEpoch);

    /// <summary>A MAC address reads one way whichever table holds it: the older neighbour tables' columns had no DISPLAY-HINT and came out <c>0xA45E60…</c>.</summary>
    [Theory]
    [InlineData("ipNetToMediaPhysAddress")]
    [InlineData("atPhysAddress")]
    [InlineData("ifPhysAddress")]
    [InlineData("dot1dTpFdbAddress")]
    public void A_physical_address_reads_one_way(string column)
        => Assert.Equal("A4:5E:60:01:02:03", Mib.Format(SnmpValue.OctetString([0xA4, 0x5E, 0x60, 1, 2, 3]), Mib.Find(column)));

    /// <summary>An agent whose ifTable has two interfaces, walked column-major as a real agent returns it.</summary>
    private sealed class Agent : ISnmpQueryable
    {
        private static readonly (string Oid, SnmpValue Value)[] IfTable =
        [
            ("1.3.6.1.2.1.2.2.1.1.1", SnmpValue.Integer(1)),                       // ifIndex.1
            ("1.3.6.1.2.1.2.2.1.1.2", SnmpValue.Integer(2)),
            ("1.3.6.1.2.1.2.2.1.2.1", SnmpValue.OctetString("eth0"u8.ToArray())),  // ifDescr.1
            ("1.3.6.1.2.1.2.2.1.2.2", SnmpValue.OctetString("eth1"u8.ToArray())),
            ("1.3.6.1.2.1.2.2.1.8.1", SnmpValue.Integer(1)),                       // ifOperStatus.1 = up
            ("1.3.6.1.2.1.2.2.1.8.2", SnmpValue.Integer(2)),                       // down
            ("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(500)),                  // ifInOctets.1
            ("1.3.6.1.2.1.2.2.1.10.2", SnmpValue.Counter32(900)),
        ];

        public async IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach ((string oid, SnmpValue value) in IfTable)
            {
                Oid at = Oid.Parse(oid);
                if (!at.StartsWith(root.Oid)) continue;

                await Task.Yield();
                yield return new SnmpVariableSample(at, value, DateTimeOffset.UnixEpoch) { Target = "core-1" };
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken ct = default)
            => WalkAsync(objects[0], ct);
    }

    // ── shaping ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_walk_becomes_rows_keyed_by_their_index()
    {
        SnmpTable table = await new Agent().GetTableAsync("ifTable", Mib);

        Assert.Equal("ifTable", table.Name);
        Assert.Equal(2, table.Count);
        Assert.Equal([Oid.Parse("1"), Oid.Parse("2")], table.Select(r => r.Index));
    }

    /// <summary>
    /// The columns are named, which is the whole point: a caller says <c>row["ifDescr"]</c> rather than
    /// counting arcs and hoping the vendor numbered them the way the RFC did.
    /// </summary>
    [Fact]
    public async Task A_row_is_its_columns_by_name()
    {
        SnmpTable table = await new Agent().GetTableAsync("ifTable", Mib);

        SnmpRow first = table[0];

        Assert.Equal("eth0", first["ifDescr"].As<string>());
        Assert.Equal(500u, first.Get<uint>("ifInOctets"));
        Assert.True(first.TryGetValue("ifOperStatus", out SnmpValue status));
        Assert.Equal(1, status.As<int>());
        Assert.False(first.TryGetValue("ifSpeed", out _));          // the agent did not report it
    }

    /// <summary>A row is addressable by the index the agent gave it, not only by position.</summary>
    [Fact]
    public async Task A_table_is_indexed_by_its_row_index()
    {
        SnmpTable table = await new Agent().GetTableAsync("ifTable", Mib);

        Assert.Equal("eth1", table[Oid.Parse("2")]["ifDescr"].As<string>());
        Assert.True(table.TryGetRow(Oid.Parse("1"), out SnmpRow? one));
        Assert.Equal("eth0", one!["ifDescr"].As<string>());
        Assert.False(table.TryGetRow(Oid.Parse("9"), out _));
    }

    /// <summary>
    /// A table is a collection, so the query is LINQ. This is the thing an operator actually wants — and
    /// there is no query API to learn for it.
    /// </summary>
    [Fact]
    public async Task Linq_runs_over_the_rows()
    {
        SnmpTable table = await new Agent().GetTableAsync("ifTable", Mib);

        string[] down =
        [
            .. table
                .Where(row => row.Get<int>("ifOperStatus") is 2)
                .Select(row => row.Get<string>("ifDescr")),
        ];

        Assert.Equal(["eth1"], down);
    }

    /// <summary>A table nothing defines says so, rather than returning an empty one that looks like a quiet device.</summary>
    [Fact]
    public async Task An_unknown_table_is_an_error()
    {
        SnmpUnknownObjectException failed = await Assert.ThrowsAsync<SnmpUnknownObjectException>(
            async () => await new Agent().GetTableAsync("acmeNoSuchTable", Mib));

        Assert.Contains("acmeNoSuchTable", failed.Message, StringComparison.Ordinal);
    }

    /// <summary><b>L4.</b> A table is named by its descriptor or by its OID, as snmptable takes either; the rows carry its name.</summary>
    [Theory]
    [InlineData("1.3.6.1.2.1.2.2")]
    [InlineData("IF-MIB::ifTable")]
    public async Task A_table_is_found_by_its_oid_or_qualified_name(string table)
    {
        SnmpTable read = await new Agent().GetTableAsync(table, Mib);

        Assert.Equal("ifTable", read.Name);
        Assert.Equal(2, read.Count);
        Assert.Equal("eth0", read[0]["ifDescr"].As<string>());
    }

    /// <summary>
    /// <b>L4.</b> A scalar is not a table. Asked for one, the read walked it, shaped nothing and answered an
    /// empty table — a quiet success. It is refused before anything is sent, saying what the name is.
    /// </summary>
    [Theory]
    [InlineData("sysName")]
    [InlineData("ifEntry")]
    [InlineData("ifDescr")]
    public async Task A_name_that_is_not_a_table_is_refused_saying_what_it_is(string name)
    {
        SnmpUnknownObjectException failed = await Assert.ThrowsAsync<SnmpUnknownObjectException>(
            async () => await new Agent().GetTableAsync(name, Mib));

        Assert.Contains($"'{name}' is not a table", failed.Message, StringComparison.Ordinal);
    }

    // ── typed rows ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A row type binds itself, so the MIB's shape becomes the C# type and a caller gets
    /// <c>row.InOctets</c> rather than a dictionary lookup and a cast.
    /// </summary>
    private sealed record IfRow(int Index, string Description, uint InOctets, bool Up) : IMibRowBound<IfRow>
    {
        public static string Table => "ifTable";

        public static IfRow Bind(SnmpRow row) => new(
            row.Get<int>("ifIndex"),
            row.Get<string>("ifDescr"),
            row.Get<uint>("ifInOctets"),
            row.Get<int>("ifOperStatus") is 1);
    }

    [Fact]
    public async Task A_table_binds_to_a_typed_row()
    {
        IReadOnlyList<IfRow> interfaces = await new Agent().GetTableAsync<IfRow>(Mib);

        Assert.Equal(2, interfaces.Count);
        Assert.Equal("eth0", interfaces[0].Description);
        Assert.Equal(900u, interfaces[1].InOctets);
        Assert.True(interfaces[0].Up);
        Assert.False(interfaces[1].Up);
    }

    /// <summary>The row type names its own table, so the call site does not repeat it.</summary>
    [Fact]
    public async Task A_typed_read_takes_its_table_from_the_row_type()
    {
        SnmpTable table = await new Agent().GetTableAsync(IfRow.Table, Mib);

        Assert.Equal(table.Count, (await new Agent().GetTableAsync<IfRow>(Mib)).Count);
    }

    /// <summary>LINQ over typed rows is ordinary LINQ over ordinary records.</summary>
    [Fact]
    public async Task Linq_runs_over_typed_rows()
    {
        IReadOnlyList<IfRow> interfaces = await new Agent().GetTableAsync<IfRow>(Mib);

        Assert.Equal(["eth1"], interfaces.Where(i => !i.Up).Select(i => i.Description));
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task Cancellation_stops_a_walk_of_multiple_roots_between_itemsAsync()
    {
        Oid name = Oid.Parse("1.3.6.1.2.1.1.5.0");
        Oid location = Oid.Parse("1.3.6.1.2.1.1.6.0");
        await using SnmpTwin twin = SnmpTwin.From(SnmpVariableSet.From(
            [new Varbind(name, SnmpValue.OctetString("old")), new Varbind(location, SnmpValue.OctetString("west"))], SnmpMib.Default));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        MibNode[] roots = [SnmpMib.Default["sysName"], SnmpMib.Default["sysLocation"]];
        await using IAsyncEnumerator<SnmpVariableSample> reading = twin.WalkAsync(roots, stop.Token).GetAsyncEnumerator(stop.Token);
        Assert.True(await reading.MoveNextAsync());
        Assert.Equal(name, reading.Current.Object.Oid);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reading.MoveNextAsync());
    }
}

/// <summary>
/// <b>The MIB module is the source; the row type is derived from it at build time.</b> A vendor MIB becomes
/// C# by dropping its descriptor file into the project — no hand-written binding, and the column names and
/// SMI types cannot drift from the module because nobody typed them twice.
/// </summary>
public class GeneratedRowTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    private sealed class Agent : ISnmpQueryable
    {
        private static readonly (string Oid, SnmpValue Value)[] IfTable =
        [
            ("1.3.6.1.2.1.2.2.1.1.1", SnmpValue.Integer(1)),
            ("1.3.6.1.2.1.2.2.1.2.1", SnmpValue.OctetString("eth0"u8.ToArray())),
            ("1.3.6.1.2.1.2.2.1.5.1", SnmpValue.Gauge32(1_000_000_000)),
            ("1.3.6.1.2.1.2.2.1.8.1", SnmpValue.Integer(1)),
            ("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(500)),
            ("1.3.6.1.2.1.2.2.1.1.2", SnmpValue.Integer(2)),
            ("1.3.6.1.2.1.2.2.1.2.2", SnmpValue.OctetString("eth1"u8.ToArray())),
            ("1.3.6.1.2.1.2.2.1.8.2", SnmpValue.Integer(2)),
            // ifSpeed and ifInOctets are absent for interface 2 — a real agent reports what it implements.
        ];

        public async IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach ((string oid, SnmpValue value) in IfTable)
            {
                Oid at = Oid.Parse(oid);
                if (!at.StartsWith(root.Oid)) continue;

                await Task.Yield();
                yield return new SnmpVariableSample(at, value, DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken ct = default)
            => WalkAsync(objects[0], ct);
    }

    [Fact]
    public async Task A_generated_row_reads_a_real_walk()
    {
        IReadOnlyList<IfRow> interfaces = await new Agent().GetTableAsync<IfRow>(Mib);

        Assert.Equal(2, interfaces.Count);
        Assert.Equal("eth0", interfaces[0].IfDescr);
        Assert.Equal(1, interfaces[0].IfIndex);
        Assert.Equal(1_000_000_000u, interfaces[0].IfSpeed);
        Assert.Equal(new Counter32(500), interfaces[0].IfInOctets);
    }

    /// <summary>An enumerated INTEGER becomes an enum, so a status reads as a word rather than a magic number.</summary>
    [Fact]
    public async Task An_enumerated_column_becomes_an_enum()
    {
        IReadOnlyList<IfRow> interfaces = await new Agent().GetTableAsync<IfRow>(Mib);

        Assert.Equal(IfRow.IfOperStatusValue.Up, interfaces[0].IfOperStatus);
        Assert.Equal(IfRow.IfOperStatusValue.Down, interfaces[1].IfOperStatus);
    }

    /// <summary>
    /// A sparse row is normal — an agent reports the columns it implements — so a missing column is null,
    /// which no value is, rather than throwing. A table that failed on the first absent column would be
    /// unusable against real devices.
    /// </summary>
    [Fact]
    public async Task A_column_the_agent_did_not_report_is_null()
    {
        IReadOnlyList<IfRow> interfaces = await new Agent().GetTableAsync<IfRow>(Mib);

        Assert.Equal("eth1", interfaces[1].IfDescr);
        Assert.Null(interfaces[1].IfSpeed);                             // never reported
    }

    /// <summary>
    /// The row has one property per column, named after it. It used to take them as constructor parameters
    /// in the MIB's arc order, so adding a column to the module silently changed what every positional call
    /// site meant — and the test that pinned the order could only ever confirm the order, never that it was
    /// safe. Properties have no order to get wrong.
    /// </summary>
    [Fact]
    public void The_generated_row_has_one_property_per_column()
    {
        string[] properties = [.. typeof(IfRow).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.Name != "EqualityContract")
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal)];

        // The five columns, and no more *columns* -- but a row also carries its INDEX (B1), so this asserts
        // the column set is present rather than that the property set is exactly it. The exact-set form
        // ratified B1: a generator that correctly emitted the row's index would have failed this test, which
        // is how a defect came to be defended by the suite that was supposed to catch it.
        Assert.Equal(["IfDescr", "IfInOctets", "IfIndex", "IfOperStatus", "IfSpeed"],
            properties.Intersect(["IfDescr", "IfInOctets", "IfIndex", "IfOperStatus", "IfSpeed"], StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Empty(typeof(IfRow).GetConstructors().Single(c => c.GetParameters().Length != 1).GetParameters());
    }

    /// <summary>LINQ over generated rows is LINQ over ordinary records.</summary>
    [Fact]
    public async Task Linq_runs_over_generated_rows()
    {
        IReadOnlyList<IfRow> interfaces = await new Agent().GetTableAsync<IfRow>(Mib);

        Assert.Equal(
            ["eth1"],
            interfaces.Where(i => i.IfOperStatus is not IfRow.IfOperStatusValue.Up).Select(i => i.IfDescr));
    }
}
