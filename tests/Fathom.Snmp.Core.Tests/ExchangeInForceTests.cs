// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The sockets follow the config.</b> <c>Exchange</c> says how the one shared socket set is made: how many sockets,
/// what they bind, how large their buffers are. It used to be read once, when the set was opened, so a change of it
/// waited for a restart while everything around it was followed. Now a change opens a set made from the new words,
/// requests go out on it from then on, and the old set closes once what it was waiting for has answered. A set that
/// cannot be opened (an address this host does not have) leaves the one in use in use, and says so.
/// </summary>
public sealed class ExchangeInForceTests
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

    private static (string Key, string Value)[] Device(ISnmpListener agent, params (string Key, string Value)[] more) =>
        [("Fathom:Targets:core-1:Address", agent.EndPoint.ToString()), ("Fathom:Targets:core-1:Community", "public"), .. more];

    private static (ServiceProvider Provider, FakeLogCollector Log) Composed(Written file)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddFakeLogging());
        services.AddSnmp(new ConfigurationBuilder().Add(file).Build().GetSection("Fathom"));
        ServiceProvider provider = services.BuildServiceProvider();
        return (provider, provider.GetFakeLogCollector());
    }

    [Fact]
    public async Task A_change_of_the_exchange_words_opens_a_new_socket_set_and_reads_go_on()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve(community: "public");
        var file = new Written();
        file.Write(Device(agent, ("Fathom:Exchange:Sockets", "1")));
        (ServiceProvider provider, FakeLogCollector log) = Composed(file);
        await using ServiceProvider _ = provider;
        ISnmpChannel channel = provider.GetRequiredKeyedService<ISnmpChannel>("core-1");
        Assert.Equal("core-1", await channel.GetAsync(SnmpV2Mib.SysName));

        file.Write(Device(agent, ("Fathom:Exchange:Sockets", "3")));

        FakeLogRecord followed = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1057);
        Assert.Contains(followed.StructuredState!, word => word is { Key: "Sockets", Value: "3" });
        Assert.Equal("core-1", await channel.GetAsync(SnmpV2Mib.SysName));           // the channel made before the change, on the new set
    }

    [Fact]
    public async Task A_change_elsewhere_opens_nothing()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve(community: "public");
        var file = new Written();
        file.Write(Device(agent, ("Fathom:Exchange:Sockets", "1")));
        (ServiceProvider provider, FakeLogCollector log) = Composed(file);
        await using ServiceProvider _ = provider;
        Assert.Equal("core-1", await provider.GetRequiredKeyedService<ISnmpChannel>("core-1").GetAsync(SnmpV2Mib.SysName));

        file.Write(Device(agent, ("Fathom:Exchange:Sockets", "1"), ("Fathom:Targets:core-2:Address", "127.0.0.1:9")));

        Assert.DoesNotContain(log.GetSnapshot(), record => record.Id.Id is 1057 or 1058);
    }

    [Fact]
    public async Task A_socket_set_that_cannot_be_opened_leaves_the_one_in_use_in_use_and_says_so()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve(community: "public");
        var file = new Written();
        file.Write(Device(agent));
        (ServiceProvider provider, FakeLogCollector log) = Composed(file);
        await using ServiceProvider _ = provider;
        ISnmpChannel channel = provider.GetRequiredKeyedService<ISnmpChannel>("core-1");
        Assert.Equal("core-1", await channel.GetAsync(SnmpV2Mib.SysName));

        file.Write(Device(agent, ("Fathom:Exchange:Bind", "192.0.2.77")));              // TEST-NET-1: no host has it

        FakeLogRecord refused = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1058);
        Assert.Equal(LogLevel.Warning, refused.Level);
        Assert.Equal("core-1", await channel.GetAsync(SnmpV2Mib.SysName));
    }

    [Fact]
    public async Task An_environments_own_socket_set_follows_its_words_too()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve(community: "public");
        (string Key, string Value)[] Lab(params (string Key, string Value)[] more) =>
            [("Fathom:Environments:lab:Targets:core-1:Address", agent.EndPoint.ToString()), ("Fathom:Environments:lab:Community", "public"), .. more];
        var file = new Written();
        file.Write(Lab());
        (ServiceProvider provider, FakeLogCollector log) = Composed(file);
        await using ServiceProvider _ = provider;
        ISnmpChannel channel = provider.GetRequiredKeyedService<ISnmpChannel>("core-1");
        Assert.Equal("core-1", await channel.GetAsync(SnmpV2Mib.SysName));           // on the host's set: the environment names none

        file.Write(Lab(("Fathom:Environments:lab:Exchange:Sockets", "3")));

        FakeLogRecord followed = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1057);
        Assert.Contains(followed.StructuredState!, word => word is { Key: "Exchange", Value: "lab" });
        Assert.Equal("core-1", await channel.GetAsync(SnmpV2Mib.SysName));           // the same channel, now on the environment's own
    }
}
