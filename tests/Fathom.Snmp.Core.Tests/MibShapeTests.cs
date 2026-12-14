// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A shape is properties; the behaviour is Fathom's.</b> What the generator emits for a row is its columns as
/// properties and the table it is the shape of. Binding from a walk, serving as varbinds and naming a row by its
/// INDEX are planned once per type from the handle's metadata — so a shape written by hand works the same, and a
/// property may be named anything a <see cref="MibNameAttribute"/> maps back to its descriptor.
/// </summary>
public sealed class MibShapeTests
{
    /// <summary>A hand-written shape over ifTable: two columns, one renamed, keyed by ifIndex.</summary>
    private sealed record Port : MibRow<Port>
    {
        private static readonly MibColumn<Port, string> Descr = new("ifDescr", Oid.Parse("1.3.6.1.2.1.2.2.1.2"), "IF-MIB", SmiType.OctetString);
        private static readonly MibColumn<Port, int> Mtu = new("ifMtu", Oid.Parse("1.3.6.1.2.1.2.2.1.4"), "IF-MIB", SmiType.Integer);

        public static MibTable<Port> Definition { get; } = new("ifTable", Oid.Parse("1.3.6.1.2.1.2.2"), "IF-MIB", Oid.Parse("1.3.6.1.2.1.2.2.1"))
        {
            Columns = [Descr, Mtu],
            Index = [new("ifIndex", SmiType.Integer)],
        };

        public int IfIndex { get; init; }

        [MibName("ifDescr")]
        public string? Label { get; init; }

        public int IfMtu { get; init; }

        public static MibRowKey<Port> Key(int ifIndex) => KeyOf(ifIndex);

        protected override bool PrintMembers(System.Text.StringBuilder builder) => PrintCells(builder);
    }

    private static Varbind Cell(string oid, SnmpValue value) => new(Oid.Parse(oid), value);

    [Fact]
    public async Task A_hand_written_shape_binds_from_a_walk_by_its_handle()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(
        [
            Cell("1.3.6.1.2.1.2.2.1.2.7", SnmpValue.OctetString("uplink"u8.ToArray())),
            Cell("1.3.6.1.2.1.2.2.1.4.7", SnmpValue.Integer(9000)),
        ], SnmpMib.Default).Serve();
        using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("sw", agent.EndPoint.ToString())));

        Port port = Assert.Single(await context.Environments.Targets["sw"].TableAsync(Port.Definition));

        Assert.Equal(7, port.IfIndex);                                                             // decoded from the arcs: §7.7
        Assert.Equal("uplink", port.Label);                                                        // [MibName] maps it to ifDescr
        Assert.Equal(9000, port.IfMtu);                                                            // by convention: IfMtu is ifMtu
    }

    [Fact]
    public void A_shape_serves_as_its_cells_and_names_its_row_by_index()
    {
        var port = new Port { Index = Oid.Parse("7"), Label = "uplink", IfMtu = 1500 };

        Assert.Equal(["1.3.6.1.2.1.2.2.1.2.7", "1.3.6.1.2.1.2.2.1.4.7"], port.ToVarbinds().Select(v => v.Oid.ToString()));
        Assert.Equal("7", Port.Key(7).ToString());
        Assert.Equal(["ifDescr", "ifMtu"], Port.Columns.Select(c => c.Name));
        Assert.Contains("Index = 7", port.ToString(), StringComparison.Ordinal);                   // printed from the plan, by descriptor
        Assert.Contains("ifDescr = uplink", port.ToString(), StringComparison.Ordinal);
    }
}
