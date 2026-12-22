// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What each part says about threads, held to it.</b> The remarks on <see cref="ISnmpChannel"/>,
/// <see cref="SnmpEngine"/> and <see cref="ISnmpChannelFactory"/> say they are safe to share; these are those sentences
/// as tests (design review group 5).
/// </summary>
public sealed class ConcurrencyContractTests
{
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");

    private static ISnmpListener Device()
        => SnmpVariableSet.From([new Varbind(SysName, SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve();

    [Fact]
    public async Task One_channel_answers_many_callers_at_once_each_with_its_own_answer()
    {
        await using ISnmpListener device = Device();
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint });

        string[] names = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(async () =>
            (await channel.GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0"))));

        Assert.All(names, name => Assert.Equal("core-1", name));
    }

    [Fact]
    public async Task One_engine_mints_channels_from_many_threads_and_they_share_the_targets_breaker()
    {
        await using ISnmpListener device = Device();
        await using var engine = new SnmpEngine();
        var target = new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint };
        var words = new FathomTargetResilience { Breaker = new FathomBreaker(0.5, 2, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)) };

        ISnmpChannel[] channels = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => engine.CreateChannel(target, words))));
        string[] names = await Task.WhenAll(channels.Select(async channel => (await channel.GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0")));

        Assert.All(names, name => Assert.Equal("core-1", name));
        Assert.All(channels, channel => Assert.Equal(FathomCircuit.Closed, ((IFathomCircuit)channel).Circuit));
    }

    [Fact]
    public async Task One_factory_mints_by_name_from_many_threads()
    {
        await using ISnmpListener device = Device();
        var services = new ServiceCollection();
        services.AddSnmpTarget("core-1", device.EndPoint.ToString());
        await using ServiceProvider provider = services.BuildServiceProvider();
        ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();

        string[] names = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(async () =>
        {
            await using ISnmpChannel channel = factory.Create("core-1");
            return (await channel.GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0");
        })));

        Assert.All(names, name => Assert.Equal("core-1", name));
    }

    /// <summary>Writers on several threads never mix and none is lost: each write is validated whole and in force when it returns.</summary>
    [Fact]
    public async Task A_context_takes_writes_from_many_threads_one_at_a_time_and_loses_none()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-0", "192.0.2.1")));

        await Task.WhenAll(Enumerable.Range(1, 32).Select(device => Task.Run(() =>
            context.Set($"Environments:lab:Targets:core-{device}:Address", $"192.0.2.{device + 1}"))));

        Assert.Equal(33, context.Options.Environments["lab"].Targets.Count);
    }
}
