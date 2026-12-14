// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The typed reads, across a site: one typed answer per target, by name.</b> No string names the object
/// and no <c>.0</c> names its instance — the generated handle says both — and the answer is a dictionary
/// keyed by the target, because a site is many devices and never one value folded from them.
/// </summary>
public sealed class ScopeTypedReadTests
{
    private static SnmpVariableSet Device(string name, int interfaces, bool hasLocation = true) => SnmpVariableSet.From(
    [
        new Varbind(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(name))),
        new Varbind(SnmpV2Mib.SysUpTime.Instance.ToOid(), SnmpValue.TimeTicks(360000)),
        .. hasLocation ? [new Varbind(SnmpV2Mib.SysLocation.Instance.ToOid(), SnmpValue.OctetString("rack 4"u8.ToArray()))] : Array.Empty<Varbind>(),
        .. Enumerable.Range(1, interfaces).SelectMany(i => new[]
        {
            new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.1.{i}"), SnmpValue.Integer(i)),
            new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"eth{i}"))),
            new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.8.{i}"), SnmpValue.Integer(i == 1 ? 1 : 2)),
        }),
    ], SnmpMib.Default);

    private static async Task<(FathomContext Context, ISnmpListener[] Agents)> SiteAsync()
    {
        ISnmpListener core1 = Device("core-1", interfaces: 2).Serve();
        ISnmpListener core2 = Device("core-2", interfaces: 3, hasLocation: false).Serve();
        FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab
            .Scope("dallas", dallas => dallas
                .Target("core-1", core1.EndPoint.ToString())
                .Target("core-2", core2.EndPoint.ToString()))));
        await Task.CompletedTask;
        return (context, [core1, core2]);
    }

    [Fact]
    public async Task A_scalar_read_across_a_site_is_one_typed_value_per_target()
    {
        (FathomContext context, ISnmpListener[] agents) = await SiteAsync();
        await using var _1 = agents[0];
        await using var _2 = agents[1];
        using FathomContext __ = context;

        IReadOnlyDictionary<string, string> names = await context.Environments["lab"]["dallas"].GetValueAsync(SnmpV2Mib.SysName);
        IReadOnlyDictionary<string, TimeSpan> uptimes = await context.Environments["lab"].GetValueAsync(SnmpV2Mib.SysUpTime);

        Assert.Equal("core-1", names["core-1"]);
        Assert.Equal("core-2", names["core-2"]);
        Assert.Equal(TimeSpan.FromHours(1), uptimes["core-2"]);
    }

    [Fact]
    public async Task A_target_without_the_object_is_a_missing_key_not_a_failed_read()
    {
        (FathomContext context, ISnmpListener[] agents) = await SiteAsync();
        await using var _1 = agents[0];
        await using var _2 = agents[1];
        using FathomContext __ = context;

        IReadOnlyDictionary<string, string> locations = await context.Environments["lab"]["dallas"].GetValueAsync(SnmpV2Mib.SysLocation);

        Assert.Equal("rack 4", locations["core-1"]);
        Assert.False(locations.ContainsKey("core-2"));                                         // core-2 does not implement it
    }

    [Fact]
    public async Task A_table_read_across_a_site_is_each_targets_rows()
    {
        (FathomContext context, ISnmpListener[] agents) = await SiteAsync();
        await using var _1 = agents[0];
        await using var _2 = agents[1];
        using FathomContext __ = context;

        IReadOnlyDictionary<string, IReadOnlyDictionary<int, IfMib.IfEntry>> interfaces = await context.Environments["lab"]["dallas"].TableAsync(IfMib.IfTable);

        Assert.Equal(2, interfaces["core-1"].Count);
        Assert.Equal(3, interfaces["core-2"].Count);                                            // never merged by index
        Assert.Equal(["eth1"], interfaces["core-2"].Values.Where(port => port.IfOperStatus == IfMib.IfOperStatusValue.Up).Select(port => port.IfDescr));
    }

    [Fact]
    public async Task A_single_target_keeps_its_single_typed_answer()
    {
        (FathomContext context, ISnmpListener[] agents) = await SiteAsync();
        await using var _1 = agents[0];
        await using var _2 = agents[1];
        using FathomContext __ = context;

        string name = await context.Environments.Targets["core-1"].GetValueAsync(SnmpV2Mib.SysName);
        IReadOnlyDictionary<int, IfMib.IfEntry> rows = await context.Environments["lab"]["dallas"]["core-2"].TableAsync(IfMib.IfTable);

        Assert.Equal("core-1", name);
        Assert.Equal(3, rows.Count);
    }
}
