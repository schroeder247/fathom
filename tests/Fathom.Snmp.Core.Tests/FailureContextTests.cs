// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A failure says which device, which object and whether to ask again</b> (design review API-05).
/// <c>catch (SnmpException failed)</c> used to be able to say none of the three without knowing the subtype, and an
/// agent's error index counted in a request the caller never saw.
/// </summary>
public sealed class FailureContextTests
{
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid SysLocation = Oid.Parse("1.3.6.1.2.1.1.6.0");

    [Fact]
    public async Task A_device_that_does_not_answer_is_named_and_is_worth_asking_again()
    {
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget
        {
            Name = "core-1",
            EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 9),
            Timeout = TimeSpan.FromMilliseconds(50),
            Retries = 0,
        });

        SnmpException failed = await Assert.ThrowsAnyAsync<SnmpException>(async () => await channel.GetVariablesAsync([SysName]));

        Assert.Equal("core-1", failed.Target);
        Assert.True(failed.IsTransient);
    }

    [Fact]
    public async Task An_agents_error_names_the_device_and_is_not_worth_asking_again()
    {
        await using ISnmpListener device = SnmpVariableSet.From([new Varbind(SysName, SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve();
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint });

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(async () =>
            await channel.SetAsync([new Varbind(SysLocation, SnmpValue.OctetString("rack 3"))]).ToListAsync());

        Assert.Equal("core-1", refused.Target);
        Assert.False(refused.IsTransient);
    }

    [Fact]
    public void An_agents_error_names_the_object_its_index_points_at()
    {
        var refused = new SnmpErrorException(SnmpErrorStatus.NotWritable, 2, [new Varbind(SysName, SnmpValue.Null), new Varbind(SysLocation, SnmpValue.Null)]);

        Assert.Equal(SysLocation, refused.Object);
        Assert.Contains(SysLocation.ToString(), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_index_outside_the_request_names_no_object()
    {
        var refused = new SnmpErrorException(SnmpErrorStatus.GenErr, 0, [new Varbind(SysName, SnmpValue.Null)]);

        Assert.Null(refused.Object);
        Assert.Equal(0, refused.ErrorIndex);
    }

    /// <summary>The verb for "if it is there" works for a string as it does for a number: one verb, picked by the object's type.</summary>
    [Fact]
    public async Task GetOrDefaultAsync_answers_a_string_or_null_and_a_number_or_null()
    {
        await using ISnmpListener device = SnmpVariableSet.From([new Varbind(SysName, SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve();
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint });

        string? name = await channel.GetOrDefaultAsync(new Oid<string>(SysName));
        string? location = await channel.GetOrDefaultAsync(new Oid<string>(SysLocation));
        int? services = await channel.GetOrDefaultAsync(new Oid<int>(Oid.Parse("1.3.6.1.2.1.1.7.0")));

        Assert.Equal("core-1", name);
        Assert.Null(location);
        Assert.Null(services);
    }
}
