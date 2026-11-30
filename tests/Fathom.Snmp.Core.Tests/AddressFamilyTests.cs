// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Both families, one substrate.</b> The exchange's sockets are dual-mode, so an IPv6 agent and an IPv4
/// agent are read through the same socket set; and a configuration with two identical rows collapses them and
/// still reconciles.
/// </summary>
public sealed class AddressFamilyTests
{
    [Fact]
    public async Task An_ipv6_agent_is_read_through_the_same_substrate_as_an_ipv4_one()
    {
        Assert.SkipWhen(!Socket.OSSupportsIPv6, "this host has no IPv6");
        SnmpVariableSet served = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("six"u8.ToArray()))], SnmpMib.Default);
        ISnmpListener six;
        try { six = served.Serve(new IPEndPoint(IPAddress.IPv6Loopback, 0)); }
        catch (SocketException) { Assert.Skip("this host has no IPv6 loopback"); return; }
        await using (six)
        {
            await using ISnmpListener four = served.Serve(new IPEndPoint(IPAddress.Loopback, 0));
            await using var exchange = new UdpSnmpExchange();
            var codec = new BerSnmpCodec();

            await using var overSix = new SnmpChannel(new SnmpTarget { Name = "six", EndPoint = six.EndPoint, Retries = 0 }, exchange, codec);
            await using var overFour = new SnmpChannel(new SnmpTarget { Name = "four", EndPoint = four.EndPoint, Retries = 0 }, exchange, codec);

            Assert.Equal("six", (await overSix.ReadAsync(["1.3.6.1.2.1.1.5.0"])).Get<string>("1.3.6.1.2.1.1.5.0"));
            Assert.Equal("six", (await overFour.ReadAsync(["1.3.6.1.2.1.1.5.0"])).Get<string>("1.3.6.1.2.1.1.5.0"));
        }
    }

    /// <summary>
    /// Two rows saying the same thing are one device, and a change still reconciles around it.
    /// </summary>
    /// <remarks>
    /// This asserted two nodes until the composition was made to honour what <see cref="SnmpTarget"/> already
    /// documented about itself — <i>"declared twice in code, or once in code and once in a file, it is one
    /// target and the environment holds it once"</i>. Two nodes meant two channels and the same box polled
    /// twice, reporting identical samples with identical provenance: indistinguishable, and useless.
    /// </remarks>
    [Fact]
    public async Task Two_rows_that_say_the_same_thing_are_one_device_and_still_reconcile()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Address"] = "10.0.0.1",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:1:Address"] = "10.0.0.1",
        });
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        Assert.Single(environment.Targets);                                                // the twins are one device

        builder.Configuration["Fathom:Environments:lab:Scopes:dc-a:Targets:2:Address"] = "10.0.0.2";
        ((IConfigurationRoot)builder.Configuration).Reload();

        Assert.Equal(2, environment.Targets.Count);                                        // it was kept, the third arrived
        await host.StopAsync();
    }
}
