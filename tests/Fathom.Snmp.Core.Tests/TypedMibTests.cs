// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>MIBs are C# types.</b> A module is a class the build fills: a handle per scalar, table and column that
/// carries the OID, the CLR type and the definition together; a record per row and per group of scalars; an
/// enum per enumerated INTEGER. The same record reads a device and serves as one.
/// </summary>
public sealed class TypedMibTests
{
    private static FathomConfiguration Reaching(string name, System.Net.IPEndPoint endpoint)
        => new FathomConfiguration().Environment("lab", lab => lab.Target(name, endpoint.ToString()));

    /// <summary>The standard modules ship typed: no declaration, no file, no corpus load — the class is there.</summary>
    [Fact]
    public void The_standard_modules_are_types()
    {
        Assert.Equal("ifTable", IfMib.IfTable.Name);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.8"), IfMib.IfOperStatus.Oid);
        Assert.Equal(SmiType.Counter32, IfMib.IfInOctets.Syntax);
        Assert.Equal(Oid.Parse("1.3.6.1.6.3.1"), SnmpV2Mib.Module.Identity);                       // snmpMIB, what a sysORID names
        Assert.Equal(2, (int)IfMib.IfOperStatusValue.Down);
        Assert.Equal("Bytes", HostResourcesMib.HrStorageAllocationUnits.Units);                    // UNITS survives onto the handle
        Assert.Equal("255a", SnmpV2Mib.SysName.DisplayHint);
        Assert.IsType<MibColumn<IfMib.IfXEntry, bool>>(IfMib.IfPromiscuousMode);                  // TruthValue is a bool
        Assert.IsType<MibColumn<IfMib.IfEntry, PhysicalAddress>>(IfMib.IfPhysAddress);            // PhysAddress is a PhysicalAddress
        Assert.IsType<MibScalar<DateTimeOffset>>(HostResourcesMib.HrSystemDate);                   // DateAndTime is a DateTimeOffset
        Assert.IsType<MibColumn<IpMib.IpNetToPhysicalEntry, IpMib.RowStatus>>(IpMib.IpNetToPhysicalRowStatus);   // a TC's enum, shared by name
        Assert.Contains(IfMib.IfEntry.Columns, column => column.Name == "ifDescr");
        Assert.Equal("sysName.0", ((SnmpObjectReference)SnmpV2Mib.SysName).Name);                 // a scalar in a plan is its instance
        Assert.Equal("ifTable", ((SnmpObjectReference)IfMib.IfTable).Name);                       // a table in a plan is its subtree
    }

    /// <summary>
    /// <b>A table's read is the collection its module's snapshot holds</b>: the handle carries the INDEX's type,
    /// so the rows come back keyed by it — one collection type for both — and a table whose INDEX cannot key a
    /// dictionary (raw octets) stays a list, in both places alike.
    /// </summary>
    [Fact]
    public void A_keyed_table_s_handle_carries_its_index_type()
    {
        Assert.IsType<MibTable<IfMib.IfEntry, int>>(IfMib.IfTable);
        Assert.IsType<MibTable<IpMib.IpNetToPhysicalEntry, (int, IpMib.InetAddressType, SnmpInetAddress)>>(IpMib.IpNetToPhysicalTable);
        Assert.IsNotType<MibTable<LldpMib.LldpRemManAddrEntry, int>>(LldpMib.LldpRemManAddrTable);
        Assert.Equal(typeof(IReadOnlyDictionary<int, IfMib.IfEntry>), typeof(IfMib.Snapshot).GetProperty(nameof(IfMib.Snapshot.IfTable))!.PropertyType);
        Assert.Equal(typeof(IReadOnlyList<LldpMib.LldpRemManAddrEntry>), typeof(LldpMib.Snapshot).GetProperty(nameof(LldpMib.Snapshot.LldpRemManAddrTable))!.PropertyType);
    }

    /// <summary>
    /// <b>Iteration is index order, held by the collection</b>: cells arriving out of order (a merged read, a
    /// replayed stream) still key and enumerate as RFC 2578 §7.7 orders the INDEX — 2 before 10, never as text.
    /// </summary>
    [Fact]
    public void Keyed_rows_enumerate_in_index_order_whatever_order_the_cells_arrived_in()
    {
        SnmpVariableSample Cell(uint index, string description)
            => new(new SnmpObjectReference("ifDescr", IfMib.IfDescr.Oid.Append(index)), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(description)), DateTimeOffset.UnixEpoch);

        IReadOnlyDictionary<int, IfMib.IfEntry> rows = SnmpTypedObjects.Keyed(IfMib.IfTable, [Cell(10, "ten"), Cell(2, "two"), Cell(1, "one")]);

        Assert.Equal([1, 2, 10], rows.Keys);
        Assert.Equal(["one", "two", "ten"], rows.Values.Select(row => row.IfDescr));
        Assert.Equal("ten", rows[10].IfDescr);
    }

    /// <summary>
    /// <b>One cell an agent got wrong is that cell, not the table.</b> A Gauge32 answered where ifInOctets is a Counter32,
    /// or an unknown date written as RFC 2790 writes one (year zero), threw out of the bind and failed every row the
    /// walk had read. The cell keeps its type's default, as a column the agent did not report does, and the rest of the
    /// table reads.
    /// </summary>
    [Fact]
    public async Task One_unreadable_cell_does_not_fail_the_table()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), SnmpValue.Integer(7)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.7"), SnmpValue.OctetString("Gi1/0/7"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.7"), SnmpValue.Counter32(500)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.12"), SnmpValue.Integer(12)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.12"), SnmpValue.OctetString("Gi1/0/12"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.12"), SnmpValue.Gauge32(900)),            // the wrong syntax for this column
        ], SnmpMib.Default).Serve();
        await using FathomContext context = FathomContext.From(Reaching("sw-1", agent.EndPoint));

        IReadOnlyDictionary<int, IfMib.IfEntry> table = await context.Environments["lab"].Targets["sw-1"].TableAsync(IfMib.IfTable);

        Assert.Equal([7, 12], table.Keys);
        Assert.Equal(new Counter32(500), table[7].IfInOctets);
        Assert.Equal("Gi1/0/12", table[12].IfDescr);
        Assert.Equal(default, table[12].IfInOctets);
    }

    /// <summary>
    /// A DateAndTime of year zero is RFC 2790's "unknown" (hrFSLastFullBackupDate), not a date; a second of 60 is the
    /// leap second RFC 2579 allows, which DateTimeOffset has no place for and reads as the second before it.
    /// </summary>
    [Fact]
    public void A_date_of_year_zero_is_unknown_and_a_leap_second_is_read()
    {
        Assert.False(DateAndTime.TryParse([0x00, 0x00, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00], out _));
        Assert.Throws<FormatException>(() => DateAndTime.Parse([0x00, 0x00, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00]));
        Assert.True(DateAndTime.TryParse([0x07, 0xEA, 0x06, 0x1E, 0x17, 0x3B, 0x3C, 0x00], out DateTimeOffset leap));
        Assert.Equal(new DateTimeOffset(2026, 6, 30, 23, 59, 59, TimeSpan.Zero), leap);
        Assert.False(DateAndTime.TryParse([0x07, 0xEA, 0x0D, 0x01, 0x00, 0x00, 0x00, 0x00], out _));                // month 13
    }

    /// <summary>A keyed read and a snapshot of the same device agree, key for key.</summary>
    [Fact]
    public async Task A_keyed_table_read_and_the_module_snapshot_agree()
    {
        IfMib.IfEntry[] ports =
        [
            new() { Index = Oid.Parse("7"), IfIndex = 7, IfDescr = "Gi1/0/7" },
            new() { Index = Oid.Parse("12"), IfIndex = 12, IfDescr = "Gi1/0/12" },
        ];
        await using ISnmpListener agent = SnmpVariableSet.From(ports).Serve();
        await using FathomContext context = FathomContext.From(Reaching("sw-1", agent.EndPoint));
        IFathomTargetNode device = context.Environments["lab"].Targets["sw-1"];

        IReadOnlyDictionary<int, IfMib.IfEntry> table = await device.TableAsync(IfMib.IfTable);
        IfMib.Snapshot snapshot = await device.SnapshotAsync<IfMib.Snapshot>();

        Assert.Equal(snapshot.IfTable.Keys, table.Keys);
        Assert.Equal(snapshot.IfTable[12], table[12]);
        Assert.Equal(snapshot.IfTable.GetType(), table.GetType());
    }

    /// <summary>
    /// <b>The record that was bound from a device stands in for one.</b> Rows served as an agent read back as
    /// the same rows: every column through its textual convention — a MAC, an enum, a counter — and its INDEX.
    /// </summary>
    [Fact]
    public async Task Rows_served_as_an_agent_read_back_as_the_same_rows()
    {
        IfMib.IfEntry[] ports =
        [
            new() { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = "Gi1/0/1", IfSpeed = 1_000_000_000, IfPhysAddress = PhysicalAddress.Parse("AA-BB-CC-DD-EE-01"), IfAdminStatus = IfMib.IfAdminStatusValue.Up, IfOperStatus = IfMib.IfOperStatusValue.Up, IfInOctets = new Counter32(1234) },
            new() { Index = Oid.Parse("2"), IfIndex = 2, IfDescr = "Gi1/0/2", IfSpeed = 1_000_000_000, IfPhysAddress = PhysicalAddress.Parse("AA-BB-CC-DD-EE-02"), IfAdminStatus = IfMib.IfAdminStatusValue.Up, IfOperStatus = IfMib.IfOperStatusValue.Down, IfInOctets = new Counter32(0) },
        ];
        await using ISnmpListener agent = SnmpVariableSet.From(ports).Serve();
        await using FathomContext context = FathomContext.From(Reaching("sw-1", agent.EndPoint));
        IFathomTargetNode device = context.Environments["lab"].Targets["sw-1"];

        IReadOnlyDictionary<int, IfMib.IfEntry> read = await device.TableAsync(IfMib.IfTable);

        Assert.Equal(ports, read.Values);
        Assert.Equal([1, 2], read.Keys);                                                                   // keyed by ifIndex, in index order
        Assert.Equal(IfMib.IfOperStatusValue.Down, read[2].IfOperStatus);
        Assert.Equal(PhysicalAddress.Parse("AA-BB-CC-DD-EE-01"), await device.GetValueAsync(IfMib.IfPhysAddress, Oid.Parse("1")));   // one cell, typed
        Assert.Equal(ports[1], await device.RowAsync(IfMib.IfTable, Oid.Parse("2")));                                          // one row, typed
        SnmpProtocolException missing = await Assert.ThrowsAsync<SnmpProtocolException>(async () => await device.RowAsync(IfMib.IfTable, Oid.Parse("9")));
        Assert.Contains("no row indexed 9", missing.Message, StringComparison.Ordinal);
    }

    /// <summary>A group of scalars is one GET and one record; served, it is the same record again.</summary>
    [Fact]
    public async Task A_group_of_scalars_is_one_get_and_one_record()
    {
        var system = new SnmpV2Mib.SystemGroup
        {
            SysDescr = "Fathom twin",
            SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"),
            SysUpTime = TimeSpan.FromHours(1),
            SysName = "core-1",
            SysLocation = "rack 4",
            SysServices = 72,
        };
        await using ISnmpListener agent = SnmpVariableSet.From(system).Serve();
        await using FathomContext context = FathomContext.From(Reaching("core-1", agent.EndPoint));
        IFathomTargetNode device = context.Environments["lab"].Targets["core-1"];

        SnmpV2Mib.SystemGroup read = await device.GetValueAsync(SnmpV2Mib.System);

        Assert.Equal("core-1", read.SysName);
        Assert.Equal(TimeSpan.FromHours(1), read.SysUpTime);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), read.SysObjectID);
        Assert.Equal(72, read.SysServices);
        Assert.Null(read.SysContact);                                                               // not served: absent, not ""
        Assert.Equal("core-1", await device.GetValueAsync(SnmpV2Mib.SysName));                          // one scalar, typed
        Assert.Equal(TimeSpan.FromHours(1), await device.GetValueAsync(SnmpV2Mib.SysUpTime));
    }

    /// <summary>
    /// <b>A BITS object is a <see cref="FlagsAttribute">[Flags]</see> enum.</b> LLDP's capabilities are a set of named
    /// bits (RFC 2578 §7.1.4), so the generated type is one: <c>HasFlag(Router)</c> asks the question an operator has.
    /// On the wire bit 0 is the high-order bit of the first octet (RFC 3417 §8(3)): bridge(2) and router(4) are 0x28.
    /// </summary>
    [Fact]
    public async Task A_bits_object_is_a_flags_enum_on_the_wire_and_off_it()
    {
        const LldpMib.LldpSystemCapabilitiesMap Both = LldpMib.LldpSystemCapabilitiesMap.Bridge | LldpMib.LldpSystemCapabilitiesMap.Router;
        var local = new LldpMib.LldpLocalSystemDataGroup
        {
            LldpLocSysName = "core-1",
            LldpLocSysCapSupported = Both,
            LldpLocSysCapEnabled = LldpMib.LldpSystemCapabilitiesMap.Router,
        };
        SnmpVariableSet served = SnmpVariableSet.From(local);
        await using ISnmpListener agent = served.Serve();
        await using FathomContext context = FathomContext.From(Reaching("core-1", agent.EndPoint));

        LldpMib.LldpLocalSystemDataGroup read = await context.Environments["lab"].Targets["core-1"].GetValueAsync(LldpMib.LldpLocalSystemData);

        Assert.True(typeof(LldpMib.LldpSystemCapabilitiesMap).IsDefined(typeof(FlagsAttribute), inherit: false));
        Assert.Equal([0x28], served["lldpLocSysCapSupported.0"].AsBytes().ToArray());
        Assert.Equal(Both, read.LldpLocSysCapSupported);
        Assert.True(read.LldpLocSysCapEnabled.HasFlag(LldpMib.LldpSystemCapabilitiesMap.Router));
        Assert.False(read.LldpLocSysCapEnabled.HasFlag(LldpMib.LldpSystemCapabilitiesMap.Bridge));
    }

    // A wire that answers a table walk column by column, the way an agent does.
    private sealed class TableWire(SnmpTarget target) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            foreach (SnmpObjectReference o in objects)
                await foreach (SnmpVariableSample sample in WalkAsync(o, ct)) yield return sample;
        }

        public async IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            if (!IfMib.IfTable.Oid.Equals(root.Oid)) yield break;
            foreach ((MibObject column, SnmpValue one, SnmpValue two) in new (MibObject, SnmpValue, SnmpValue)[]
            {
                (IfMib.IfIndex, SnmpValue.Integer(1), SnmpValue.Integer(2)),
                (IfMib.IfDescr, SnmpValue.OctetString("Gi1/0/1"u8.ToArray()), SnmpValue.OctetString("Gi1/0/2"u8.ToArray())),
                (IfMib.IfOperStatus, SnmpValue.Integer(1), SnmpValue.Integer(2)),
            })
            {
                yield return new SnmpVariableSample(new SnmpObjectReference($"{column.Name}.1", column.Oid.Append(1)), one, DateTimeOffset.UnixEpoch) { Target = target.Name };
                yield return new SnmpVariableSample(new SnmpObjectReference($"{column.Name}.2", column.Oid.Append(2)), two, DateTimeOffset.UnixEpoch) { Target = target.Name };
            }
        }
    }

    /// <summary>
    /// Observing a table yields rows, not cells: a walk arrives column by column and the stream folds each
    /// device's cells by INDEX, yielding a row once the next tick has passed it. Stamped like every sample.
    /// </summary>
    [Fact]
    public async Task Observing_a_table_yields_typed_rows_stamped_with_where_they_came_from()
    {
        var clock = new FakeTimeProvider();
        IConfigurationSection section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Name"] = "sw-1",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Address"] = "10.0.0.1",
        }).Build().GetSection("Fathom");
        await using FathomEnvironments lab = FathomConfiguration.Build(section, channels: t => new TableWire(t), clock: clock);

        var rows = new List<SnmpRowSample<IfMib.IfEntry>>();
        using var stop = new CancellationTokenSource();
        Task reading = Task.Run(async () =>
        {
            await foreach (SnmpRowSample<IfMib.IfEntry> row in lab.Observe(IfMib.IfTable, TimeSpan.FromSeconds(10), stop.Token))
            {
                lock (rows) rows.Add(row);
                if (rows.Count >= 2) break;
            }
        });

        // Each tick walks the table; the rows of one tick are yielded once the next tick's walk has passed them. The
        // clock moves a tick at a time for as long as the reader needs, not a fixed six ticks a slow machine falls behind.
        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(10), () => reading.IsCompleted), $"rows read: {rows.Count}");
        await reading;
        stop.Cancel();

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(("lab", "dc-a", "sw-1"), (row.Environment, row.Scope, row.Target)));
        Assert.Equal(["Gi1/0/1", "Gi1/0/2"], rows.Select(r => r.Row.IfDescr).Order());
        Assert.Equal(IfMib.IfOperStatusValue.Down, rows.Single(r => r.Row.IfIndex == 2).Row.IfOperStatus);
    }
}
