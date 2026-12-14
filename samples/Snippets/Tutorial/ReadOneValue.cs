// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/01-read-one-value.md: one device, one object, one round trip.
internal static class ReadOneValue
{
    public static async Task<SnmpTarget> SmallestReadAsync()
    {
        #region tutorial-read-one-value-smallest-read
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("127.0.0.1:17161"), Community = "public" };
        await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());

        SnmpVariableSet read = await channel.ReadAsync(["1.3.6.1.2.1.1.5.0"]);
        Console.WriteLine(read.Get<string>("1.3.6.1.2.1.1.5.0"));
        #endregion
        return target;
    }

    public static async Task ContainerAsync(SnmpTarget target)
    {
        #region tutorial-read-one-value-container
        await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
        ISnmpChannelFactory factory = provider.GetRequiredService<ISnmpChannelFactory>();

        await using ISnmpChannel channel = factory.Create(target);
        Console.WriteLine((await channel.ReadAsync(["1.3.6.1.2.1.1.5.0"])).Get<string>("1.3.6.1.2.1.1.5.0"));
        #endregion
    }
}
