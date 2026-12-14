// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A request's timeout runs on the clock it is given.</b> The exchange waited for a reply with
/// <c>WaitAsync(timeout, token)</c>, on the real clock whatever clock the container held, so a test of what a silent
/// device does had to wait the timeout out in real time. The clock rule (CONVENTIONS §0a) is now the compiler's
/// (RS0030), which is how this one was found.
/// </summary>
public sealed class ExchangeClockTests
{
    [Fact]
    public async Task A_silent_devices_timeout_passes_on_the_injected_clock()
    {
        var clock = new FakeTimeProvider();
        using var silent = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));                    // bound, never read: a device that says nothing
        await using var exchange = new UdpSnmpExchange(clock: clock);
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "silent", EndPoint = silent.LocalEndPoint!, Timeout = TimeSpan.FromMinutes(5), Retries = 0 },
            exchange, new BerSnmpCodec(), clock: clock);

        Task read = channel.ReadAsync([SnmpMib.Default.Reference("sysName.0")], SnmpMib.Default).AsTask();
        // Five minutes of the fake clock, in steps, until the read gives up: the timer is armed once the request is sent.
        for (int step = 0; step < 200 && !read.IsCompleted; step++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        await Assert.ThrowsAsync<SnmpUnreachableException>(() => read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }
}
