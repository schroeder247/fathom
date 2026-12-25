// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Snmp.Tests;

/// <summary><b>Who answers a sweep</b>, and what a config would call them.</summary>
public sealed class SnmpSweepTests
{
    private static ISnmpListener Called(string name) => SnmpVariableSet.From(
        [new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(100)), new Varbind(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString(name))]).Serve();

    private static SnmpTarget At(ISnmpListener device) => new()
    {
        Name = $"127.0.0.1:{device.EndPoint.Port}",
        EndPoint = device.EndPoint,
        Community = "public",
        Timeout = TimeSpan.FromSeconds(5),
    };

    [Fact]
    public async Task A_device_is_called_by_its_host_name_and_by_its_address_when_that_is_taken_or_is_none()
    {
        await using ISnmpListener core = Called("core-1.example.net");
        await using ISnmpListener twin = Called("CORE-1.example.org");
        await using ISnmpListener known = Called("edge-1");
        await using ISnmpListener odd = Called("a/b");
        await using ISnmpListener nameless = Called("");
        await using ServiceProvider services = new ServiceCollection().AddSnmp().Services.BuildServiceProvider();
        var factory = services.GetRequiredService<ISnmpChannelFactory>();
        SnmpTarget[] targets = [At(core), At(twin), At(known), At(odd), At(nameless)];

        IReadOnlyList<SnmpFoundDevice> found = await SnmpSweep.SweepAsync(targets, factory, ["edge-1"], TestContext.Current.CancellationToken);

        Assert.Equal(["core-1", targets[1].Name, targets[2].Name, targets[3].Name, targets[4].Name], found.Select(device => device.Name));
        Assert.Equal(targets.Select(target => target.Name), found.Select(device => device.Address));
        Assert.Equal("core-1.example.net", found[0].SysName);
    }

    [Fact]
    public async Task An_address_nobody_answers_at_is_left_out()
    {
        await using ISnmpListener core = Called("core-1");
        ISnmpListener gone = Called("gone");
        SnmpTarget silent = At(gone) with { Timeout = TimeSpan.FromMilliseconds(200), Retries = 0 };
        await gone.DisposeAsync();
        await using ServiceProvider services = new ServiceCollection().AddSnmp().Services.BuildServiceProvider();
        var factory = services.GetRequiredService<ISnmpChannelFactory>();

        Assert.Equal("core-1", Assert.Single(await SnmpSweep.SweepAsync([silent, At(core)], factory, cancellationToken: TestContext.Current.CancellationToken)).Name);
    }

    [Theory]
    [InlineData("10.0.0.0/30", true, "10.0.0.1,10.0.0.2")]
    [InlineData("10.0.0.2/30", true, "10.0.0.1,10.0.0.2")]
    [InlineData("10.0.0.1", false, "10.0.0.1")]
    [InlineData("core-1:1161", false, "core-1:1161")]
    public void A_network_is_its_hosts_and_an_address_is_itself(string word, bool isNetwork, string expected)
    {
        Assert.Equal(expected.Split(','), SnmpSweep.Addresses(word, out bool network));
        Assert.Equal(isNetwork, network);
    }

    [Theory]
    [InlineData("10.0.0.0/99")]
    [InlineData("2001:db8::/64")]
    public void What_is_neither_a_network_nor_an_address_is_refused(string word)
        => Assert.Contains("not an address or an IPv4 network", Assert.Throws<FormatException>(() => SnmpSweep.Addresses(word, out _)).Message, StringComparison.Ordinal);
}
