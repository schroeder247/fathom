// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Names, networks and the wire's pace.</b> A host name in the configuration resolves through the same
/// discovery a service does; a network in CIDR notation is a service of every address in it; a community
/// can be the source network's; and a target's <c>Rate</c> spaces the exchanges to it.
/// </summary>
public sealed class NetworkTests
{
    [Fact]
    public void A_network_is_every_host_address_in_it()
    {
        Assert.True(SnmpNetworkEndpoints.TryParse("10.0.0.0/29", out IPNetwork network));
        IPAddress[] hosts = [.. SnmpNetworkEndpoints.Hosts(network)];

        Assert.Equal(6, hosts.Length);                                                     // .1 to .6: the network and broadcast addresses left out
        Assert.Equal(IPAddress.Parse("10.0.0.1"), hosts[0]);
        Assert.Equal(IPAddress.Parse("10.0.0.6"), hosts[^1]);
        Assert.Equal(2, SnmpNetworkEndpoints.Hosts(IPNetwork.Parse("10.0.0.0/31")).Count());
        Assert.False(SnmpNetworkEndpoints.TryParse("switches", out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => SnmpNetworkEndpoints.Hosts(IPNetwork.Parse("10.0.0.0/8")).ToArray());
    }

    [Fact]
    public async Task A_scope_that_names_a_network_has_a_target_per_address()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:sweep:Discover:Service"] = "192.0.2.0/30",
            ["Fathom:Environments:lab:Scopes:sweep:Discover:Community"] = "public",
        });
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        Assert.Equal(2, environment.Targets.Count);
        Assert.Contains(environment.Targets, target => target.Name == "192.0.2.1");
        Assert.Contains(environment.Targets, target => target.Name == "192.0.2.2");
        await host.StopAsync();
    }

    [Fact]
    public async Task A_host_name_in_the_configuration_resolves_through_discovery()
    {
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("by-name"u8.ToArray()))], SnmpMib.Default).Serve();
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Targets:0:Name"] = "named",
            ["Fathom:Environments:lab:Targets:0:Address"] = $"localhost:{device.EndPoint.Port}",
        });
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpTarget target = Assert.Single(environment.Targets.Select(node => node.Target));
        Assert.IsType<DnsEndPoint>(target.EndPoint);                                       // the name is kept
        Assert.NotNull(target.Resolved);                                                   // and resolved before the tree composed
        Assert.Contains("localhost", FathomDiscovery.Services(host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<FathomConfiguration>>().Value));
        SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>().Create(target).ReadAsync(["sysName.0"]);
        Assert.Equal("by-name", read.Get<string>("sysName.0"));
        await host.StopAsync();
    }

    [Fact]
    public async Task A_community_can_be_the_source_networks()
    {
        var agent = new SnmpAgent(SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("guarded"u8.ToArray()))], SnmpMib.Default), community: "far-away");
        var guarded = new SnmpNetworkCommunities(agent, new Dictionary<string, string> { ["127.0.0.0/8"] = "loopback-only", ["0.0.0.0/0"] = "anyone" });
        await using var listener = new UdpSnmpListener(guarded, new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();

        // The read that answers takes a deadline a busy runner cannot miss, and one retransmit: a loopback datagram on a
        // loaded Windows runner once went unanswered for 5s. Only the read that proves silence needs a short one.
        var right = new SnmpTarget { Name = "right", EndPoint = listener.EndPoint, Community = "loopback-only", Retries = 1, Timeout = TimeSpan.FromSeconds(10) };
        await using var accepted = new SnmpChannel(right, exchange, new BerSnmpCodec());
        Assert.Equal("guarded", (await accepted.ReadAsync(["1.3.6.1.2.1.1.5.0"])).Get<string>("1.3.6.1.2.1.1.5.0"));

        var wrong = new SnmpTarget { Name = "wrong", EndPoint = listener.EndPoint, Community = "anyone", Retries = 0, Timeout = TimeSpan.FromMilliseconds(500) };
        await using var refused = new SnmpChannel(wrong, exchange, new BerSnmpCodec());
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await refused.ReadAsync(["1.3.6.1.2.1.1.5.0"]));   // silence: the wider network's community does not fit the narrower's
    }

    private sealed class Instant : ISnmpExchange
    {
        public int Exchanges;

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Exchanges);
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[] { 0x30, 0x00 });
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_targets_rate_spaces_the_exchanges_to_it()
    {
        var wire = new Instant();
        var target = new SnmpTarget { Name = "paced", EndPoint = new IPEndPoint(IPAddress.Loopback, 161), Retries = 0, Rate = 5 };
        using var limits = new FathomRateLimits();
        var exchange = new ResilientSnmpExchange(wire, FathomResilience.For(new Polly.ResiliencePipelineBuilder(), target, limits: limits));

        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => exchange.ExchangeAsync(new byte[] { 1 }, i, target.ResolvedEndPoint, TimeSpan.FromSeconds(1)).AsTask()));
        TimeSpan took = System.Diagnostics.Stopwatch.GetElapsedTime(started);

        Assert.Equal(10, wire.Exchanges);
        Assert.True(took >= TimeSpan.FromMilliseconds(800), $"ten exchanges at five a second should take about a second, not {took}");
    }

    [Fact]
    public void The_rate_word_cascades_like_the_others()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab.WithRate(20)
            .Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1").Target("core-2", "10.0.0.2", t => t.WithChannel(c => c.Rate = 2))));

        SnmpTarget[] targets = [.. FathomConfiguration.Targets(configuration)];

        Assert.Equal(20, targets[0].Rate);
        Assert.Equal(2, targets[1].Rate);
    }
}
