// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Core.Tests.Compiled;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Nothing is not zero.</b> What an agent did not report is <see langword="null"/> on a typed shape, what it reported as
/// another type is <see langword="null"/> and named by <c>Unreadable</c>, and octets are octets: what is read can be
/// written back, or served, and is the same on the wire (second beta test, NEW-001, DEV-002 to DEV-005).
/// </summary>
public sealed class MissingValueTests
{
    private static readonly byte[] Token = [0xDE, 0xAD, 0xBE, 0xEF];

    private static Varbind Cell(MibObject column, SnmpValue value) => new(column.Oid.Append(1), value);

    private static async Task<T> ReadAsync<T>(IEnumerable<Varbind> held, Func<SnmpChannel, ValueTask<T>> read)
    {
        await using ISnmpListener served = SnmpVariableSet.From([.. held]).Serve(community: "public", writeCommunity: "private");
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "sim", EndPoint = served.EndPoint, Community = "private", Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec());
        return await read(channel);
    }

    private static async Task<AcmeOutletMib.AcmeOutletEntry> OutletAsync(params Varbind[] held)
        => (await ReadAsync(held, channel => channel.GetAsync(AcmeOutletMib.AcmeOutletTable, TestContext.Current.CancellationToken)))[1];

    [Fact]
    public async Task A_column_the_agent_did_not_report_is_null_and_a_reported_zero_is_zero()
    {
        AcmeOutletMib.AcmeOutletEntry silent = await OutletAsync(Cell(AcmeOutletMib.AcmeOutletLabel, SnmpValue.OctetString("rack")));
        AcmeOutletMib.AcmeOutletEntry off = await OutletAsync(Cell(AcmeOutletMib.AcmeOutletState, SnmpValue.Integer(0)));

        Assert.Null(silent.AcmeOutletState);
        Assert.Null(silent.AcmeOutletCurrent);
        Assert.Null(silent.AcmeOutletSwitched);
        Assert.Null(silent.AcmeOutletToken);
        Assert.Empty(silent.Unreadable);
        Assert.Equal(AcmeOutletMib.AcmeOutletStateValue.Off, off.AcmeOutletState);
        Assert.Equal(1, silent.AcmeOutletNumber);                                                  // the INDEX is every row's
    }

    [Fact]
    public async Task A_scalar_of_a_group_or_a_snapshot_the_agent_did_not_answer_is_null()
    {
        Varbind[] held = [new(SnmpV2Mib.SysName.Oid.Append(0), SnmpValue.OctetString("core-1"))];

        SnmpV2Mib.SystemGroup system = await ReadAsync(held, channel => channel.GetAsync(SnmpV2Mib.System, TestContext.Current.CancellationToken));
        SnmpV2Mib.Snapshot snapshot = await ReadAsync(held, channel => channel.GetAsync<SnmpV2Mib.Snapshot>(TestContext.Current.CancellationToken));

        Assert.Equal("core-1", system.SysName);
        Assert.Null(system.SysUpTime);
        Assert.Null(system.SysObjectID);
        Assert.Null(system.SysServices);
        Assert.Null(snapshot.SysUpTime);
    }

    [Fact]
    public async Task A_cell_answered_as_another_type_is_null_and_said_so()
    {
        AcmeOutletMib.AcmeOutletEntry outlet = await OutletAsync(
            Cell(AcmeOutletMib.AcmeOutletSwitched, SnmpValue.Integer(77)),
            Cell(AcmeOutletMib.AcmeOutletCurrent, SnmpValue.OctetString("oops")),
            Cell(AcmeOutletMib.AcmeOutletState, SnmpValue.Integer(1)));
        AcmeOutletMib.AcmeOutletEntry worded = await OutletAsync(Cell(AcmeOutletMib.AcmeOutletState, SnmpValue.OctetString("on")));

        Assert.Null(worded.AcmeOutletState);                                                       // not the enum its letters pack into
        Assert.Equal(["acmeOutletState"], worded.Unreadable.Keys);
        Assert.Null(outlet.AcmeOutletSwitched);
        Assert.Null(outlet.AcmeOutletCurrent);
        Assert.Equal(AcmeOutletMib.AcmeOutletStateValue.On, outlet.AcmeOutletState);                // the cells beside it stand
        Assert.Equal(["acmeOutletCurrent", "acmeOutletSwitched"], outlet.Unreadable.Keys.Order());
        Assert.Equal(SnmpValue.Integer(77), outlet.Unreadable["acmeOutletSwitched"]);
    }

    [Fact]
    public void An_object_a_notification_sent_as_another_type_is_null_and_said_so()
    {
        IfMib.LinkDownNotification down = IfMib.LinkDownNotification.Bind(
            [new(IfMib.IfIndex.Oid.Append(3), SnmpValue.Integer(3)), new(IfMib.IfOperStatus.Oid.Append(3), SnmpValue.OctetString("down"))]);

        Assert.Equal(3, down.IfIndex);
        Assert.Null(down.IfOperStatus);
        Assert.Null(down.IfAdminStatus);
        Assert.Equal(["ifOperStatus"], down.Unreadable.Keys);
    }

    [Fact]
    public void A_shape_serves_what_it_holds_and_invents_nothing()
    {
        var outlet = new AcmeOutletMib.AcmeOutletEntry { Index = Oid.Parse("7"), AcmeOutletLabel = "rack" };

        Varbind[] served = [.. outlet.ToVarbinds()];

        // The INDEX column is what the row's arcs say, though only Index was set; no other column is served as 0.
        Assert.Equal([new(AcmeOutletMib.AcmeOutletNumber.Oid.Append(7), SnmpValue.Integer(7)), new(AcmeOutletMib.AcmeOutletLabel.Oid.Append(7), SnmpValue.OctetString("rack"))], served);
        Assert.Single(new SnmpV2Mib.SystemGroup { SysName = "core-1" }.ToVarbinds());
    }

    [Fact]
    public void Octets_are_bytes_unless_the_module_says_they_are_text()
    {
        Assert.IsType<MibColumn<AcmeOutletMib.AcmeOutletEntry, byte[]>>(AcmeOutletMib.AcmeOutletToken);      // DISPLAY-HINT "1x:"
        Assert.IsType<MibColumn<AcmeOutletMib.AcmeOutletEntry, byte[]>>(AcmeOutletMib.AcmeOutletMask);       // nothing says text
        Assert.IsType<MibColumn<AcmeOutletMib.AcmeOutletEntry, string>>(AcmeOutletMib.AcmeOutletLabel);      // DISPLAY-HINT "32t"
        Assert.IsType<MibColumn<AcmeOutletMib.AcmeOutletEntry, string>>(AcmeOutletMib.AcmeOutletNote);       // over DisplayString
        Assert.IsType<MibColumn<HostResourcesMib.HrPrinterEntry, byte[]>>(HostResourcesMib.HrPrinterDetectedErrorState);
        Assert.IsType<MibColumn<HostResourcesMib.HrSWRunEntry, string>>(HostResourcesMib.HrSWRunName);       // InternationalDisplayString
    }

    [Fact]
    public void A_modules_own_conventions_keep_their_display_hints()
    {
        Assert.Equal("1x:", AcmeOutletMib.AcmeOutletToken.DisplayHint);
        Assert.Equal("d-2", AcmeOutletMib.AcmeOutletCurrent.DisplayHint);
        Assert.Equal("32t", AcmeOutletMib.AcmeOutletLabel.DisplayHint);
    }

    [Fact]
    public async Task Octets_read_are_written_back_and_served_as_the_same_octets()
    {
        CancellationToken stop = TestContext.Current.CancellationToken;
        Varbind[] held = [Cell(AcmeOutletMib.AcmeOutletToken, SnmpValue.OctetString(Token)), Cell(AcmeOutletMib.AcmeOutletMask, SnmpValue.OctetString([0x40]))];
        MibRowKey<AcmeOutletMib.AcmeOutletEntry> first = AcmeOutletMib.AcmeOutletEntry.Key(1);

        byte[] wrote = await ReadAsync(held, async channel =>
        {
            byte[] token = await channel.GetAsync(AcmeOutletMib.AcmeOutletToken, first, stop);
            await channel.SetAsync(AcmeOutletMib.AcmeOutletToken, first, token, stop);
            return (await channel.GetVariablesAsync([AcmeOutletMib.AcmeOutletToken.Oid.Append(1)], cancellationToken: stop)).Single().Value.AsBytes().ToArray();
        });
        AcmeOutletMib.AcmeOutletEntry outlet = await OutletAsync(held);
        SnmpVariableSet served = SnmpVariableSet.From([outlet]);

        Assert.Equal(Token, wrote);
        Assert.Equal(Token, served[AcmeOutletMib.AcmeOutletToken.Oid.Append(1)].AsBytes().ToArray());
        Assert.Equal([0x40], served[AcmeOutletMib.AcmeOutletMask.Oid.Append(1)].AsBytes().ToArray());
        Assert.Contains("acmeOutletToken = 0xDEADBEEF", outlet.ToString(), StringComparison.Ordinal);
    }
}
