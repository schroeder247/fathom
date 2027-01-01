// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A device's breaker survives a change that is not about it</b> (design review DI-06). A target that names a
/// <c>Resilience</c> pipeline used to get a new pipeline, and a closed breaker, on every reload of anything: the
/// reload bound new option objects and the engine told pipelines apart by them.
/// </summary>
public sealed class PipelineInForceTests
{
    private sealed class Written : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void Write(params (string Key, string Value)[] words)
        {
            Data = words.ToDictionary(word => word.Key, word => (string?)word.Value, StringComparer.OrdinalIgnoreCase);
            OnReload();
        }
    }

    // A device nobody answers for, a breaker that opens on two failures, and a named pipeline beside it.
    private static (string Key, string Value)[] Silent(string address, string deadline) =>
    [
        ("Fathom:Targets:core-1:Address", address),
        ("Fathom:Targets:core-1:Timeout", "00:00:00.050"),
        ("Fathom:Targets:core-1:Retries", "0"),
        ("Fathom:Targets:core-1:Breaker:MinimumThroughput", "2"),
        ("Fathom:Targets:core-1:Breaker:BreakDuration", "00:05:00"),
        ("Fathom:Targets:core-1:Resilience:0", "bounded"),
        ("Fathom:Resilience:bounded:Timeout:Timeout", deadline),
    ];

    private static async Task<FathomCircuit> OpenedAsync(ServiceProvider provider)
    {
        ISnmpChannel channel = provider.GetRequiredKeyedService<ISnmpChannel>("core-1");
        for (int ask = 0; ask < 6 && ((IFathomCircuit)channel).Circuit != FathomCircuit.Open; ask++)
        {
            SnmpUnreachableException failure = await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
                await channel.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"], cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(SnmpUnreachableReason.NoAnswer, failure.Reason);
        }

        return ((IFathomCircuit)channel).Circuit;
    }

    [Fact]
    public async Task A_change_elsewhere_keeps_the_breaker_and_a_change_of_the_pipelines_words_builds_a_new_one()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        string address = silent.Client.LocalEndPoint!.ToString()!;
        var file = new Written();
        file.Write(Silent(address, "00:00:10"));
        var services = new ServiceCollection();
        services.AddSnmp(new ConfigurationBuilder().Add(file).Build().GetSection("Fathom"));
        await using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Equal(FathomCircuit.Open, await OpenedAsync(provider));

        file.Write([.. Silent(address, "00:00:10"), ("Fathom:Targets:core-2:Address", "127.0.0.1:10")]);      // another device; nothing of core-1's

        Assert.Equal(FathomCircuit.Open, ((IFathomCircuit)provider.GetRequiredKeyedService<ISnmpChannel>("core-1")).Circuit);

        file.Write(Silent(address, "00:00:20"));                                                              // the pipeline it names says something else now

        Assert.Equal(FathomCircuit.Closed, ((IFathomCircuit)provider.GetRequiredKeyedService<ISnmpChannel>("core-1")).Circuit);
    }
}
