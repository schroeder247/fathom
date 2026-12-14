// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The inbound tier: a receiver IS the stream.</b> No <c>Open</c>, no <c>Start</c>, no subscription
/// object — <c>await foreach</c> over it, and query it with LINQ like anything else that arrives over time.
/// </summary>
public class NotificationTests
{
    /// <summary>
    /// <b>The default <c>sysUpTime</c> is the process's age, and it never runs backwards.</b> It is anchored once to
    /// the operating system's start time and counted on the monotonic clock after that, so a wall clock stepped
    /// back between two notifications cannot make the second look like it came from a restarted sender.
    /// </summary>
    [Fact]
    public void The_default_uptime_is_the_process_age_and_only_grows()
    {
        TimeSpan first = SnmpNotifications.ProcessUptime;
        TimeSpan second = SnmpNotifications.ProcessUptime;

        Assert.True(first > TimeSpan.Zero, $"a running process has been up for some time, not {first}");
        Assert.True(second >= first, $"uptime went from {first} back to {second}");
        Assert.True(first < TimeSpan.FromDays(1), $"{first} is no test process's age");
    }

    /// <summary>
    /// <b>The preamble order is the trap's meaning.</b> RFC 3416 §4.2.6 fixes the first two varbinds of every
    /// v2c/v3 notification: <c>sysUpTime.0</c>, then <c>snmpTrapOID.0</c>. Every management station reads the
    /// <i>second</i> binding to learn which trap this is, so swapping them does not make a malformed
    /// notification — it makes a well-formed notification about the wrong thing, on every trap the SDK sends.
    /// </summary>
    /// <remarks>
    /// Found undefended by mutation: exchanging the two lines that build the preamble broke no test. The
    /// existing tests read the payload back through Fathom's own receiver, which finds each binding by OID
    /// rather than by position, so the order never mattered to them. Defect id H23 (September 2026 review).
    /// </remarks>
    [Fact]
    public void A_notification_leads_with_sysUpTime_then_its_identity()
    {
        Oid linkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");

        SnmpMessage wire = SnmpNotifications.Trap(linkDown)
            .WithUptime(TimeSpan.FromMinutes(3))
            .Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.9"), SnmpValue.Integer(9))
            .Build()
            .ToMessage(SnmpVersion.V2c, "public", requestId: 1);

        Assert.Equal(SnmpNotifications.SysUpTime0, wire.Pdu.Varbinds[0].Oid);
        Assert.Equal(SnmpNotifications.SnmpTrapOid0, wire.Pdu.Varbinds[1].Oid);
        Assert.Equal(linkDown, wire.Pdu.Varbinds[1].Value.As<Oid>());       // and it names the trap
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.1.9"), wire.Pdu.Varbinds[2].Oid);   // payload after, in order
    }

    private static readonly BerSnmpCodec Codec = new();

    private static async Task SendTrapAsync(IPEndPoint to, string trapOid, params Varbind[] payload)
    {
        var message = new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Community = "public",
            Pdu = new Pdu
            {
                Type = PduType.TrapV2,
                RequestId = 1,
                Varbinds =
                [
                    new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(12345)),
                    new Varbind(SnmpNotifications.SnmpTrapOid0, SnmpValue.ObjectIdentifier(Oid.Parse(trapOid))),
                    .. payload,
                ],
            },
        };

        var buffer = new ArrayBufferWriter<byte>();
        Codec.Encode(message, buffer);

        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        await socket.SendToAsync(buffer.WrittenMemory, to);
    }

    private static async Task<SnmpNotification> FirstAsync(
        ISnmpNotificationReceiver receiver, Func<Task> send, TimeSpan? within = null)
    {
        using var give_up = new CancellationTokenSource(within ?? TimeSpan.FromSeconds(5));
        await send();

        await foreach (SnmpNotification notification in receiver.WithCancellation(give_up.Token))
            return notification;

        throw new InvalidOperationException("the receiver yielded nothing");
    }

    [Fact]
    public async Task A_trap_arrives_decoded_and_addressed()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        SnmpNotification trap = await FirstAsync(receiver, () => SendTrapAsync(
            receiver.EndPoint,
            "1.3.6.1.6.3.1.1.5.3",                                          // linkDown
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), SnmpValue.Integer(7))));

        Assert.Equal(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), trap.TrapOid);
        Assert.Equal(PduType.TrapV2, trap.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(123450), trap.Uptime);
        Assert.Equal(IPAddress.Loopback, trap.Source?.Address);

        // The preamble is the notification's identity, not its payload -- so what is left is what the
        // device actually reported.
        Varbind carried = Assert.Single(trap.Varbinds);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.1.7"), carried.Oid);
    }

    /// <summary>
    /// The clock stops at the socket. A burst that waited in the buffer keeps the times it arrived at,
    /// because a stamp applied at the reader would compress it into whatever shape the consumer's pace had.
    /// </summary>
    [Fact]
    public async Task A_notification_is_stamped_when_it_arrives_not_when_it_is_read()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        await using var receiver = new UdpSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Loopback, 0), timeProvider: clock);

        await SendTrapAsync(receiver.EndPoint, "1.3.6.1.6.3.1.1.5.3");

        // Let it arrive and be buffered, then move the clock a long way before anybody reads.
        for (int i = 0; i < 200 && receiver.DroppedCount == 0; i++)
        {
            await Task.Delay(10);
            if (i > 2) break;
        }

        clock.Advance(TimeSpan.FromHours(1));

        using var give_up = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (SnmpNotification trap in receiver.WithCancellation(give_up.Token))
        {
            Assert.Equal(DateTimeOffset.UnixEpoch, trap.ReceivedAt);      // not an hour later
            return;
        }

        Assert.Fail("no trap arrived");
    }

    /// <summary>A receiver is a stream, so a query over it is LINQ — there is no rule engine.</summary>
    [Fact]
    public async Task Linq_filters_the_inbound_stream()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        using var give_up = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await SendTrapAsync(receiver.EndPoint, "1.3.6.1.6.3.1.1.5.1");     // coldStart, filtered out
        await SendTrapAsync(receiver.EndPoint, "1.3.6.1.6.3.1.1.5.3");     // linkDown, wanted

        Oid linkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
        await foreach (SnmpNotification trap in receiver
            .Where(t => t.TrapOid.Equals(linkDown))
            .WithCancellation(give_up.Token))
        {
            Assert.Equal(linkDown, trap.TrapOid);
            return;
        }

        Assert.Fail("the filtered stream yielded nothing");
    }

    /// <summary>
    /// One stream out per consumer. The only thing this type could do to serve a second reader is duplicate
    /// every notification, which is the broadcast the architecture does not do — so it says so instead of
    /// silently splitting the traps between them.
    /// </summary>
    [Fact]
    public async Task A_second_reader_is_refused_rather_than_served_half_the_traps()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        await using IAsyncEnumerator<SnmpNotification> first = receiver.GetAsyncEnumerator();

        InvalidOperationException refused =
            Assert.Throws<InvalidOperationException>(() => receiver.GetAsyncEnumerator());

        Assert.Contains("one stream out per consumer", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A reader that has left frees the receiver for the next one.</summary>
    [Fact]
    public async Task A_reader_that_leaves_releases_the_stream()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        await using (IAsyncEnumerator<SnmpNotification> first = receiver.GetAsyncEnumerator())
        {
            // taken, and given back on dispose
        }

        await using IAsyncEnumerator<SnmpNotification> second = receiver.GetAsyncEnumerator();
        Assert.NotNull(second);
    }

    /// <summary>
    /// A malformed datagram is one sender's problem. Ending the listener over it would let anyone who can
    /// reach the port silence every trap in the environment.
    /// </summary>
    [Fact]
    public async Task Garbage_on_the_port_does_not_stop_the_listener()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            await socket.SendToAsync(new byte[] { 0xff, 0x00, 0x13, 0x37 }, receiver.EndPoint);

        SnmpNotification trap = await FirstAsync(
            receiver, () => SendTrapAsync(receiver.EndPoint, "1.3.6.1.6.3.1.1.5.3"));

        Assert.Equal(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), trap.TrapOid);
    }

    /// <summary>A v1 trap is translated to the v2c shape (RFC 3584 §3.1), so a consumer sees one model.</summary>
    [Fact]
    public async Task A_v1_trap_arrives_in_the_v2c_shape()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        SnmpNotification trap = await FirstAsync(receiver, async () =>
        {
            var message = new SnmpMessage
            {
                Version = SnmpVersion.V1,
                Community = "public",
                // The v1 Trap-PDU's header fields (enterprise, generic, specific, time-stamp) exist only
                // at the wire; the model speaks the v2 shape and the codec translates on the way out.
                Pdu = new Pdu
                {
                    Type = PduType.TrapV2,
                    Varbinds =
                    [
                        new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(4242)),
                        new Varbind(SnmpNotifications.SnmpTrapOid0,
                            SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.6.3.1.1.5.3"))),
                        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.3"), SnmpValue.Integer(3)),
                    ],
                },
            };

            var buffer = new ArrayBufferWriter<byte>();
            Codec.Encode(message, buffer);
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            await socket.SendToAsync(buffer.WrittenMemory, receiver.EndPoint);
        });

        Assert.Equal(SnmpVersion.V1, trap.Version);
        Assert.Equal(TimeSpan.FromMilliseconds(42420), trap.Uptime);
        Assert.Equal(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), trap.TrapOid);   // the generic trap, as its v2c OID
    }

    /// <summary>
    /// <b>The community a v1 trap arrived with is shown nowhere in clear</b> (M12). It is
    /// <see cref="SnmpNotification.Community"/>, marked secret; the RFC 3584 <c>snmpTrapCommunity.0</c> varbind
    /// in the payload is still there, but redacted, so a view, an exporter or a log line rendering the payload
    /// does not print the credential the device is configured with.
    /// </summary>
    [Fact]
    public async Task A_v1_traps_community_is_carried_as_the_secret_and_never_as_a_varbind()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        SnmpNotification trap = await FirstAsync(receiver, async () =>
        {
            var message = new SnmpMessage
            {
                Version = SnmpVersion.V1,
                Community = "s3cret-community",
                Pdu = new Pdu
                {
                    Type = PduType.TrapV2,
                    Varbinds =
                    [
                        new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(1)),
                        new Varbind(SnmpNotifications.SnmpTrapOid0, SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.6.3.1.1.5.3"))),
                    ],
                },
            };

            var buffer = new ArrayBufferWriter<byte>();
            Codec.Encode(message, buffer);
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            await socket.SendToAsync(buffer.WrittenMemory, receiver.EndPoint);
        });

        Assert.Equal("s3cret-community", trap.Community);                                          // the secret, where it is marked
        Assert.Contains(trap, v => v.Oid.Equals(Oid.Parse("1.3.6.1.6.3.18.1.4.0")));             // the RFC 3584 shape stays
        Assert.DoesNotContain(trap, v => v.Value.ToString().Contains("s3cret", StringComparison.Ordinal));
        Assert.DoesNotContain("s3cret", System.Text.Json.JsonSerializer.Serialize(trap.Varbinds.Select(v => new { Oid = v.Oid.ToString(), Value = v.Value.ToString() })), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", trap.ToString(), StringComparison.Ordinal);
    }
}

/// <summary>
/// The inbound and outbound tiers as a deployment composes them: receivers by name because several ports is
/// a real environment, senders minted per destination.
/// </summary>
public class NotificationCompositionTests
{
    [Fact]
    public async Task A_receiver_declared_in_configuration_is_opened_by_name()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
            [
                new("Fathom:Receivers:public:Bind", "127.0.0.1:0"),
                new("Fathom:Receivers:public:Buffer", "256"),
                new("Fathom:Receivers:public:WhenFull", "DropOldest"),
            ]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            ISnmpNotificationReceiver receiver =
                services.GetRequiredService<ISnmpNotificationReceiverFactory>().Create("public");

            Assert.Equal(IPAddress.Loopback, receiver.EndPoint.Address);
            Assert.NotEqual(0, receiver.EndPoint.Port);                 // actually bound
        }
    }

    /// <summary>
    /// A receiver owns a socket, so one name is one listener — asking twice must not bind twice, which
    /// would either fail or, worse, succeed and split the traps between two readers.
    /// </summary>
    [Fact]
    public async Task One_name_is_one_bound_listener()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(snmp => snmp.Receiver("public", r => r.Bind = "127.0.0.1:0"))
            .BuildValidated();

        await using (services)
        {
            var factory = services.GetRequiredService<ISnmpNotificationReceiverFactory>();

            Assert.Same(factory.Create("public"), factory.Create("public"));
        }
    }

    /// <summary>
    /// A receiver its reader closed is opened again by the next <c>Create</c>. The guide reads traps with
    /// <c>await using var traps = Receivers.Create("traps")</c>, so the reader after the first one used to be handed
    /// the closed receiver, whose stream had already ended.
    /// </summary>
    [Fact]
    public async Task A_receiver_its_reader_closed_is_opened_again()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(snmp => snmp.Receiver("public", r => r.Bind = "127.0.0.1:0"))
            .BuildValidated();

        await using (services)
        {
            var factory = services.GetRequiredService<ISnmpNotificationReceiverFactory>();
            await using (ISnmpNotificationReceiver first = factory.Create("public")) { }

            ISnmpNotificationReceiver second = factory.Create("public");
            await using var exchange = new UdpSnmpExchange();
            await new SnmpNotificationSenderFactory(exchange, new BerSnmpCodec(), RandomRequestIds.Shared)
                .Create(new SnmpTarget { Name = "manager", EndPoint = second.EndPoint, Community = "public" })
                .SendAsync(SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).Build());

            using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await foreach (SnmpNotification trap in second.WithCancellation(giveUp.Token))
            {
                Assert.Equal(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), trap.TrapOid);
                Assert.Same(second, factory.Create("public"));                 // and it is the one open now
                return;
            }

            Assert.Fail("the trap never arrived at the receiver opened again");
        }
    }

    [Fact]
    public async Task An_unknown_receiver_name_says_which_names_exist()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(snmp => snmp.Receiver("public", r => r.Bind = "127.0.0.1:0"))
            .BuildValidated();

        await using (services)
        {
            var factory = services.GetRequiredService<ISnmpNotificationReceiverFactory>();

            InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() => factory.Create("mgmt"));

            Assert.Contains("mgmt", failed.Message, StringComparison.Ordinal);
            Assert.Contains("public", failed.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A trap sent through the SDK arrives through the SDK — both halves, over real UDP.</summary>
    [Fact]
    public async Task A_trap_sent_by_the_sender_arrives_at_the_receiver()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();

        ISnmpNotificationSender sender = new SnmpNotificationSenderFactory(
            exchange, new BerSnmpCodec(), RandomRequestIds.Shared)
            .Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint, Community = "public" });

        await sender.SendAsync(SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3"))
            .Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.9"), SnmpValue.Integer(9))
            .Build());

        using var give_up = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (SnmpNotification trap in receiver.WithCancellation(give_up.Token))
        {
            Assert.Equal(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), trap.TrapOid);
            Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.1.9"), Assert.Single(trap.Varbinds).Oid);
            return;
        }

        Assert.Fail("the trap never arrived");
    }
}
