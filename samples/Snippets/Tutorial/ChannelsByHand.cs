// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
#region tutorial-channels-by-hand-usings
using Microsoft.Extensions.DependencyInjection;
#endregion

namespace Snippets.Tutorial;

// docfx/articles/tutorial/10-channels-by-hand.md: below the context, one channel built by hand: one device, one
// object, one round trip, then the same channel minted by the container and reading by name.
internal static class ChannelsByHand
{
    public static async Task<SnmpTarget> SmallestReadAsync()
    {
        #region tutorial-channels-by-hand-smallest-read
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("127.0.0.1:17161"), Community = "public" };
        await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());

        SnmpVariableSet read = await channel.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"]);
        Console.WriteLine(read.Get<string>("1.3.6.1.2.1.1.5.0"));
        #endregion
        return target;
    }

    public static async Task ContainerAsync(SnmpTarget target, Func<ISnmpChannel, Task> steps)
    {
        #region tutorial-channels-by-hand-container
        await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
        ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();

        await using ISnmpChannel minted = factory.Create(target);
        Console.WriteLine((await minted.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"])).Get<string>("1.3.6.1.2.1.1.5.0"));
        #endregion
        await steps(minted);
    }

    public static async Task ReadAsync(ISnmpChannel minted)
    {
        #region tutorial-channels-by-hand-names
        SnmpVariableSet system = await minted.GetVariablesAsync(["sysName", "sysUpTime"]);
        Console.WriteLine($"{system.Get<string>("sysName")} up {system.Get<TimeSpan>("sysUpTime")}");
        #endregion
    }
}
