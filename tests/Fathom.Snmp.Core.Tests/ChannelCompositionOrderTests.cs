// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Who a request meets first, and who may dispose what</b> (design review DI-04, DI-05). Decorators wrap
/// first-registered-outermost with the defaults outside a device's own, the order a reader of the registration sees;
/// and a channel injected by name is the container's, so disposing it ends nothing for anyone.
/// </summary>
public sealed class ChannelCompositionOrderTests
{
    private sealed class Seen(ISnmpChannel inner, string name, List<string> order) : SnmpChannelDecorator(inner)
    {
        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            order.Add(name);
            return base.GetAsync(objects, cancellationToken);
        }
    }

    private static ISnmpListener Device()
        => SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve();

    [Fact]
    public async Task The_first_registered_is_outermost_and_the_defaults_are_outside_a_devices_own()
    {
        await using ISnmpListener device = Device();
        List<string> order = [];
        var services = new ServiceCollection();
        services.AddSnmp()
            .ConfigureChannelDefaults(channel => new Seen(channel, "default-1", order))
            .ConfigureChannelDefaults(channel => new Seen(channel, "default-2", order));
        services.AddSnmpTarget("core-1", device.EndPoint.ToString())
            .AddDecorator(channel => new Seen(channel, "own-1", order))
            .AddDecorator(channel => new Seen(channel, "own-2", order));
        await using ServiceProvider provider = services.BuildServiceProvider();

        await using ISnmpChannel channel = provider.GetRequiredService<ISnmpChannelFactory>().Create("core-1");
        await channel.GetVariablesAsync(["sysName.0"]);

        Assert.Equal(["default-1", "default-2", "own-1", "own-2"], order);
    }

    [Fact]
    public async Task Disposing_an_injected_channel_ends_nothing_for_anyone_who_holds_the_name()
    {
        await using ISnmpListener device = Device();
        var services = new ServiceCollection();
        services.AddSnmp();
        services.AddSnmpTarget("core-1", device.EndPoint.ToString());
        await using ServiceProvider provider = services.BuildServiceProvider();

        await using (ISnmpChannel mine = provider.GetRequiredKeyedService<ISnmpChannel>("core-1"))
            Assert.Equal("core-1", (await mine.GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0"));

        ISnmpChannel again = provider.GetRequiredKeyedService<ISnmpChannel>("core-1");               // the same singleton, still the device
        Assert.Equal("core-1", (await again.GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0"));
    }

    private sealed class Released(ISnmpChannel inner, List<string> released) : SnmpChannelDecorator(inner)
    {
        public override ValueTask DisposeAsync()
        {
            lock (released) released.Add("released");
            return base.DisposeAsync();
        }
    }

    /// <summary>What the container minted for a name is released by the container, at its end.</summary>
    [Fact]
    public async Task The_container_releases_what_it_minted_for_a_name_at_its_end()
    {
        await using ISnmpListener device = Device();
        List<string> released = [];
        var services = new ServiceCollection();
        services.AddSnmp();
        services.AddSnmpTarget("core-1", device.EndPoint.ToString()).AddDecorator(channel => new Released(channel, released));
        ServiceProvider provider = services.BuildServiceProvider();

        await provider.GetRequiredKeyedService<ISnmpChannel>("core-1").DisposeAsync();
        Assert.Empty(released);

        await provider.DisposeAsync();
        Assert.Single(released);
    }
}
