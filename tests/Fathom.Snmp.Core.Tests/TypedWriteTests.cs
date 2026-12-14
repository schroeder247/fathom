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
/// <b>A write is one awaited SET, typed by its handle.</b> <see cref="ISnmpChannel.SetAsync"/> streams its Response
/// and so sends nothing until enumerated; <see cref="SnmpTypedWrites.SetValueAsync{T}(ISnmpChannel, MibScalar{T}, T, CancellationToken)"/>
/// is the write a caller means: the value goes out as the object's syntax, and what the agent now holds comes back.
/// </summary>
public sealed class TypedWriteTests
{
    private static SnmpChannel Channel(ISnmpListener served, UdpSnmpExchange exchange, string community) => new(
        new SnmpTarget { Name = "sim", EndPoint = served.EndPoint, Community = community, Timeout = TimeSpan.FromSeconds(10) },
        exchange,
        new BerSnmpCodec());

    [Fact]
    public async Task A_scalar_write_is_awaited_and_answers_what_the_agent_now_holds()
    {
        await using ISnmpListener served = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve(community: "public", writeCommunity: "private");
        await using var exchange = new UdpSnmpExchange();
        await using SnmpChannel writer = Channel(served, exchange, "private");

        string now = await writer.SetValueAsync(SnmpV2Mib.SysName, "edge-9", TestContext.Current.CancellationToken);

        Assert.Equal("edge-9", now);
        Assert.Equal("edge-9", await writer.GetValueAsync(SnmpV2Mib.SysName, TestContext.Current.CancellationToken));
    }

    /// <summary>A cell goes out as its column types it: an enumerated INTEGER as its number, not its name.</summary>
    [Fact]
    public async Task A_cell_is_written_as_its_column_types_it()
    {
        IfMib.IfEntry[] ports = [new() { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = "Gi1/0/1", IfAdminStatus = IfMib.IfAdminStatusValue.Up }];
        await using ISnmpListener served = SnmpVariableSet.From(ports).Serve(community: "public", writeCommunity: "private");
        await using var exchange = new UdpSnmpExchange();
        await using SnmpChannel writer = Channel(served, exchange, "private");

        IfMib.IfAdminStatusValue now = await writer.SetValueAsync(IfMib.IfAdminStatus, Oid.Parse("1"), IfMib.IfAdminStatusValue.Down, TestContext.Current.CancellationToken);

        Assert.Equal(IfMib.IfAdminStatusValue.Down, now);
        Assert.Equal(IfMib.IfAdminStatusValue.Down, await writer.GetValueAsync(IfMib.IfAdminStatus, Oid.Parse("1"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_write_the_agent_refuses_throws_its_error_status()
    {
        await using ISnmpListener served = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve(community: "public");
        await using var exchange = new UdpSnmpExchange();
        await using SnmpChannel reader = Channel(served, exchange, "public");

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await reader.SetValueAsync(SnmpV2Mib.SysName, "edge-9", TestContext.Current.CancellationToken));

        Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.ErrorStatus);
    }
}
