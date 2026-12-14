// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Fathom.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The edges of a notification: its preamble, its uptime, and the receiver it lands in.</b> RFC 3416 §4.2.6
/// fixes where the preamble is — the first two bindings — so a <c>sysUpTime.0</c> anywhere else is payload; a
/// sent notification says how long its sender has been up; a receiver whose words change is the receiver the
/// words now describe; and closing a reader is always safe.
/// </summary>
public sealed class NotificationEdgeTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly IPEndPoint From = new(IPAddress.Loopback, 50000);

    [Fact]
    public void A_built_notification_says_how_long_the_process_has_been_up_when_no_uptime_is_given()
    {
        TimeSpan up = DateTime.Now - Process.GetCurrentProcess().StartTime;

        SnmpNotification built = SnmpNotifications.Trap(LinkDown).Build();

        Assert.InRange(built.Uptime, up - TimeSpan.FromSeconds(5), up + TimeSpan.FromSeconds(5));
        Assert.True(built.Uptime > TimeSpan.Zero);
    }

    [Fact]
    public void An_uptime_given_is_the_uptime_sent_even_zero()
        => Assert.Equal(TimeSpan.Zero, SnmpNotifications.Trap(LinkDown).WithUptime(TimeSpan.Zero).Build().Uptime);

    /// <summary>
    /// A notification that reports a device's uptime as data (a <c>sysUpTime.0</c> after the preamble) keeps it:
    /// only the FIRST binding is the preamble's, and stripping the payload's one lost what the sender said.
    /// </summary>
    [Fact]
    public void Only_the_first_sysUpTime_is_the_preamble_and_a_payload_one_stays_in_the_payload()
    {
        var message = new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Community = "public",
            Pdu = new Pdu
            {
                Type = PduType.TrapV2,
                Varbinds =
                [
                    new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(100)),
                    new Varbind(SnmpNotifications.SnmpTrapOid0, SnmpValue.ObjectIdentifier(LinkDown)),
                    new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(4200)),
                    new Varbind(SnmpNotifications.SnmpTrapOid0, SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.99999.0.1"))),
                ],
            },
        };

        SnmpNotification received = SnmpNotification.From(message, From);

        Assert.Equal(TimeSpan.FromSeconds(1), received.Uptime);
        Assert.Equal(LinkDown, received.TrapOid);
        Assert.Equal([SnmpNotifications.SysUpTime0, SnmpNotifications.SnmpTrapOid0], received.Varbinds.Select(v => v.Oid));
        Assert.Equal(4200UL, received.Varbinds[0].Value.AsUInt64());
    }

    // Two UDP ports the system has free now, read while both are held so they differ. Each release line's test host runs
    // this test at the same moment, so a fixed port is taken by whichever binds it first.
    private static (int First, int Second) TwoFreePorts()
    {
        using var first = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        using var second = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        first.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        second.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return (((IPEndPoint)first.LocalEndPoint!).Port, ((IPEndPoint)second.LocalEndPoint!).Port);
    }

    /// <summary>
    /// A receiver's words changed in place (<c>Set-FathomContext -Receivers</c> with a new Bind): the name now
    /// describes another socket, so the factory closes the old one and opens the new — not hands back the
    /// listener on the port the configuration no longer says.
    /// </summary>
    [Fact]
    public async Task A_receiver_whose_bind_changed_is_reopened_on_the_new_bind()
    {
        (int first, int second) = TwoFreePorts();
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Fathom:Receivers:public:Bind", $"127.0.0.1:{first}")])
            .Build();
        ServiceProvider services = new ServiceCollection().AddFathom(configuration.GetSection("Fathom")).BuildValidated();
        await using (services)
        {
            var factory = services.GetRequiredService<ISnmpNotificationReceiverFactory>();
            ISnmpNotificationReceiver before = factory.Create("public");
            Assert.Equal(first, before.EndPoint.Port);

            configuration["Fathom:Receivers:public:Bind"] = $"127.0.0.1:{second}";
            configuration.Reload();
            ISnmpNotificationReceiver after = factory.Create("public");

            Assert.NotSame(before, after);
            Assert.Equal(second, after.EndPoint.Port);
            Assert.Same(after, factory.Create("public"));                       // the new words, one listener again
            await using var rebound = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, first));   // the old port was let go
        }
    }

    /// <summary>
    /// A reader that gave up waiting (a timeout around <c>MoveNextAsync</c>) and closes the cursor: closing is
    /// always safe. It threw <see cref="NotSupportedException"/> — the compiler's iterator refuses to dispose
    /// while a move is in flight — which turned every timeout into a crash.
    /// </summary>
    [Fact]
    public async Task Disposing_a_reader_while_a_move_is_pending_is_safe_and_frees_the_receiver()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        IAsyncEnumerator<SnmpNotification> cursor = receiver.GetAsyncEnumerator();

        Task<bool> pending = cursor.MoveNextAsync().AsTask();
        await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromMilliseconds(200)));   // nothing arrives: the wait times out

        await cursor.DisposeAsync();

        await using IAsyncEnumerator<SnmpNotification> next = receiver.GetAsyncEnumerator();   // the claim was given back
    }

    /// <summary>
    /// An uptime is what TimeTicks carries: 32 bits of hundredths of a second, about 497 days. A longer one wrapped, and
    /// arrived as a much shorter one, without a word; it is refused where it is given.
    /// </summary>
    [Fact]
    public void An_uptime_longer_than_time_ticks_carry_is_refused()
    {
        Assert.Equal(497, (int)SnmpNotifications.LongestUptime.TotalDays);
        Assert.Throws<ArgumentOutOfRangeException>(() => SnmpNotifications.Trap(SnmpNotifications.SnmpTrapOid0).WithUptime(TimeSpan.FromDays(500)));
        Assert.Throws<ArgumentOutOfRangeException>(() => SnmpNotifications.Trap(SnmpNotifications.SnmpTrapOid0).WithUptime(TimeSpan.FromSeconds(-1)));
        Assert.Equal(SnmpNotifications.LongestUptime, SnmpNotifications.Trap(SnmpNotifications.SnmpTrapOid0).WithUptime(SnmpNotifications.LongestUptime).Build().Uptime);
    }

    /// <summary>
    /// A target the configuration declares, sent a notification, is a manager: on 162 where its address names no port,
    /// as an address given alone is, and on the port it names otherwise. Its address had meant an agent's 161, where a
    /// trap reaches no receiver and the sender says it was sent.
    /// </summary>
    [Fact]
    public async Task A_declared_target_sent_a_notification_is_a_manager_on_162_unless_its_address_says()
    {
        await using FathomContext context = FathomContext.From(new Dictionary<string, object?>
        {
            ["Environments"] = new Dictionary<string, object?>
            {
                ["ops"] = new Dictionary<string, object?>
                {
                    ["Targets"] = new List<object?>
                    {
                        new Dictionary<string, object?> { ["Name"] = "nms-1", ["Address"] = "127.0.0.1" },
                        new Dictionary<string, object?> { ["Name"] = "nms-2", ["Address"] = "127.0.0.1:1162" },
                    },
                },
            },
        });

        Assert.Equal(161, context.Environments.Targets["nms-1"].Target.ResolvedEndPoint.Port);              // as an agent
        Assert.Equal(162, SnmpNotifications.Manager(context.Environments.Targets["nms-1"]).ResolvedEndPoint.Port);
        Assert.Equal(1162, SnmpNotifications.Manager(context.Environments.Targets["nms-2"]).ResolvedEndPoint.Port);
    }
}
