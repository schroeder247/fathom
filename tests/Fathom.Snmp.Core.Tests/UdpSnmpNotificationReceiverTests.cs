// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Fathom.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What a full buffer does, counted exactly, under every mode a configuration can name.</b> A lossy policy is a
/// legitimate choice; a silently lossy one is indistinguishable from a quiet network. And a lossless one must
/// not cost the inform sender its acknowledgement while the reader is slow.
/// </summary>
/// <remarks>
/// Defects H5 and M2 in <c>design/REVIEW-0.1.0-alpha.2.md</c>. H5: <c>TryWrite</c> returns <see langword="true"/>
/// under every drop mode — the channel discards internally — so counting its <see langword="false"/> counted
/// nothing, and nine of eleven notifications vanished with <c>DroppedCount</c> at zero. M2: under
/// <c>Wait</c> the receive loop blocked on the full buffer, so an inform behind it was never acknowledged
/// and its sender timed out, though the code said it acknowledged on arrival.
/// </remarks>
public sealed class UdpSnmpNotificationReceiverTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid Sequence = Oid.Parse("1.3.6.1.4.1.99999.1");

    private const int Traps = 10;

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    /// <summary>
    /// Ten traps then one inform, numbered by their payload. The inform comes last and its acknowledgement is
    /// awaited, so when it returns the receiver has taken every datagram before it off the socket.
    /// </summary>
    private static async Task<bool> SendBurstAsync(IPEndPoint to)
    {
        await using var exchange = new UdpSnmpExchange();
        ISnmpNotificationSender sender = new SnmpNotificationSenderFactory(exchange, new BerSnmpCodec(), RandomRequestIds.Shared)
            .Create(new SnmpTarget
            {
                Name = "manager",
                EndPoint = to,
                Community = "public",
                Timeout = TimeSpan.FromSeconds(2),
                Retries = 0,
            });

        for (int i = 0; i < Traps; i++)
            await SnmpNotifications.Trap(LinkDown).Add(Sequence, SnmpValue.Integer(i)).SendAsync(sender);

        return await SnmpNotifications.Inform(LinkDown).Add(Sequence, SnmpValue.Integer(Traps)).SendAsync(sender);
    }

    /// <summary>Read what the receiver holds until it has nothing more within the quiet period, or <paramref name="enough"/> arrived.</summary>
    private static async Task<List<int>> DrainAsync(ISnmpNotificationReceiver receiver, int enough, TimeSpan quiet)
    {
        var read = new List<int>();
        using var quietFor = new CancellationTokenSource(quiet);
        try
        {
            await foreach (SnmpNotification notification in receiver.WithCancellation(quietFor.Token))
            {
                read.Add(Assert.Single(notification.Varbinds).Value.As<int>());
                if (read.Count == enough) break;
                quietFor.CancelAfter(quiet);                                  // each arrival restarts the quiet period
            }
        }
        catch (OperationCanceledException)
        {
            // quiet: the receiver had nothing more
        }
        return read;
    }

    /// <summary>
    /// <b>Every drop mode counts and says every drop.</b> Buffer 2, eleven notifications, no reader: nine are
    /// discarded, <c>DroppedCount</c> says nine, event 1505 is written nine times, and the two kept are the ones
    /// the mode promises — the newest two when the oldest give way, the first two when the arriving give way.
    /// Driven through the configuration, because that is where an operator names the mode.
    /// </summary>
    [Theory]
    [InlineData("DropOldest", new[] { 9, 10 })]
    [InlineData("DropNewest", new[] { 0, 1 })]
    [InlineData("DropWrite", new[] { 0, 1 })]
    public async Task A_lossy_receiver_counts_and_logs_every_notification_it_drops(string whenFull, int[] kept)
    {
        ServiceProvider services = new ServiceCollection()
            .AddLogging(logging => logging.AddFakeLogging())
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
            [
                new("Fathom:Receivers:public:Bind", "127.0.0.1:0"),
                new("Fathom:Receivers:public:Buffer", "2"),
                new("Fathom:Receivers:public:WhenFull", whenFull),
            ]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            FakeLogCollector log = services.GetRequiredService<FakeLogCollector>();
            ISnmpNotificationReceiver receiver = services.GetRequiredService<ISnmpNotificationReceiverFactory>().Create("public");

            Assert.True(await SendBurstAsync(receiver.EndPoint));            // a lossy buffer still acknowledges
            Assert.True(await Until(() => receiver.DroppedCount >= Traps + 1 - 2), $"DroppedCount is {receiver.DroppedCount}");

            List<int> read = await DrainAsync(receiver, enough: Traps + 1, quiet: TimeSpan.FromMilliseconds(500));

            Assert.Equal(kept, read);
            Assert.Equal(Traps + 1 - 2, receiver.DroppedCount);
            Assert.Equal(Traps + 1 - 2, log.GetSnapshot().Count(r => r.Id.Id == 1505 && r.Level == LogLevel.Warning));
        }
    }

    /// <summary>
    /// <b>A lossless receiver acknowledges an inform it cannot yet buffer.</b> The sender's question is "did it
    /// arrive", and it did; a slow reader is no reason to make it retransmit. Nothing is dropped, and the reader
    /// gets all eleven in the order they were sent.
    /// </summary>
    [Fact]
    public async Task A_waiting_receiver_acknowledges_an_inform_while_its_buffer_is_full()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Loopback, 0), policy: FathomStreamPolicy.Wait(2));

        Assert.True(await SendBurstAsync(receiver.EndPoint), "the inform was not acknowledged while the buffer was full");

        List<int> read = await DrainAsync(receiver, enough: Traps + 1, quiet: TimeSpan.FromSeconds(2));

        Assert.Equal(Enumerable.Range(0, Traps + 1), read);
        Assert.Equal(0, receiver.DroppedCount);
    }

    // ── one datagram is one sender's problem ───────────────────────────────────────────────────────

    private static (FakeLogCollector Log, ILogger Logger) Logging()
    {
        var provider = new FakeLoggerProvider();
        return (provider.Collector, new LoggerFactory([provider]).CreateLogger("Fathom"));
    }

    /// <summary>A v2c trap as its bytes, with whatever a sender bound to <c>sysUpTime.0</c>.</summary>
    private static byte[] Trap(SnmpValue uptime, int sequence, string community = "public")
    {
        var buffer = new ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = community,
                Pdu = new Pdu
                {
                    Type = PduType.TrapV2,
                    RequestId = sequence,
                    Varbinds =
                    [
                        new Varbind(SnmpNotifications.SysUpTime0, uptime),
                        new Varbind(SnmpNotifications.SnmpTrapOid0, SnmpValue.ObjectIdentifier(LinkDown)),
                        new Varbind(Sequence, SnmpValue.Integer(sequence)),
                    ],
                },
            },
            buffer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The first notification the receiver hands on; a stream that ends first has lost its receive loop.</summary>
    /// <summary>
    /// <b>Only a notification is a notification</b> (design review DOS-07). A GET, a SET or a Response sent to the
    /// trap port is no trap or inform (RFC 3413 §3.3), and the receiver once handed it to every reader as one: a
    /// stranger's datagram in the stream an alerting rule reads. It is dropped and said (1502), and the trap behind
    /// it still arrives.
    /// </summary>
    [Theory]
    [InlineData(PduType.GetRequest)]
    [InlineData(PduType.SetRequest)]
    [InlineData(PduType.Response)]
    [InlineData(PduType.GetBulkRequest)]
    public async Task A_pdu_that_is_not_a_notification_is_dropped(PduType type)
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), logger: logger);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        var stranger = new ArrayBufferWriter<byte>();
        new BerSnmpCodec().Encode(
            new SnmpMessage
            {
                Version = SnmpVersion.V2c,
                Community = "public",
                Pdu = new Pdu { Type = type, RequestId = 1, Varbinds = [new Varbind(Sequence, SnmpValue.Integer(666))] },
            },
            stranger);

        await socket.SendToAsync(stranger.WrittenMemory, SocketFlags.None, receiver.EndPoint);
        await socket.SendToAsync(Trap(SnmpValue.TimeTicks(100), sequence: 7), SocketFlags.None, receiver.EndPoint);
        SnmpNotification first = await FirstAsync(receiver);

        Assert.Equal(7, Assert.Single(first.Varbinds).Value.As<int>());
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1502 && r.Message.Contains("is not a notification", StringComparison.Ordinal));
    }

    private static async Task<SnmpNotification> FirstAsync(ISnmpNotificationReceiver receiver)
    {
        using var patience = new CancellationTokenSource(Eventually.Patience);
        await foreach (SnmpNotification notification in receiver.WithCancellation(patience.Token))
            return notification;
        throw new InvalidOperationException("the receiver's stream ended: its receive loop is gone");
    }

    /// <summary>
    /// <b>The uptime is TimeTicks, or the notification is malformed</b> (RFC 3416 §4.2.6: the first binding is
    /// <c>sysUpTime.0</c>, whose syntax SNMPv2-MIB gives). One trap binding it to INTEGER −1, or to a
    /// Counter64 past any duration, raised an arithmetic overflow no decode filter named: the receive loop
    /// ended, and every trap in the environment after it went unheard for the life of the process. It is
    /// refused as the malformed notification it is, said (event 1502), and the trap behind it arrives.
    /// </summary>
    [Theory]
    [InlineData("INTEGER -1")]
    [InlineData("Counter64 2^64-1")]
    [InlineData("OCTET STRING")]
    public async Task A_trap_whose_uptime_is_not_TimeTicks_is_refused_and_the_next_trap_arrives(string bound)
    {
        SnmpValue uptime = bound switch
        {
            "INTEGER -1" => SnmpValue.Integer(-1),
            "Counter64 2^64-1" => SnmpValue.Counter64(ulong.MaxValue),
            _ => SnmpValue.OctetString("an hour"u8.ToArray()),
        };
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0), logger: logger);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        await socket.SendToAsync(Trap(uptime, sequence: 666), SocketFlags.None, receiver.EndPoint);
        await socket.SendToAsync(Trap(SnmpValue.TimeTicks(4242), sequence: 7), SocketFlags.None, receiver.EndPoint);
        SnmpNotification first = await FirstAsync(receiver);

        Assert.Equal(7, Assert.Single(first.Varbinds).Value.As<int>());
        Assert.Equal(TimeSpan.FromSeconds(42.42), first.Uptime);
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1502 && r.Message.Contains("sysUpTime.0", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>No datagram ends the receiver</b>, whatever handling it raised. The decode filter names what a
    /// malformed datagram is known to raise; this is the fault it does not name — here a codec that throws
    /// something else — and it costs that one datagram (event 1045, the exception attached), never the loop.
    /// </summary>
    [Fact]
    public async Task A_datagram_whose_handling_faults_is_dropped_and_the_next_trap_arrives()
    {
        (FakeLogCollector log, ILogger logger) = Logging();
        await using var receiver = new UdpSnmpNotificationReceiver(
            new IPEndPoint(IPAddress.Loopback, 0), codec: new Faulting(new BerSnmpCodec(), community: "faults"), logger: logger);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        await socket.SendToAsync(Trap(SnmpValue.TimeTicks(1), sequence: 666, community: "faults"), SocketFlags.None, receiver.EndPoint);
        await socket.SendToAsync(Trap(SnmpValue.TimeTicks(1), sequence: 7), SocketFlags.None, receiver.EndPoint);
        SnmpNotification first = await FirstAsync(receiver);

        Assert.Equal(7, Assert.Single(first.Varbinds).Value.As<int>());
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1045 && r.Exception is InvalidOperationException);
    }

    /// <summary>A codec that faults, outside every exception a decoder is known to raise, on a message carrying one community.</summary>
    private sealed class Faulting(ISnmpCodec inner, string community) : ISnmpCodec
    {
        public void Encode(SnmpMessage message, IBufferWriter<byte> writer) => inner.Encode(message, writer);

        public SnmpMessage Parse(ReadOnlyMemory<byte> datagram)
        {
            SnmpMessage message = inner.Parse(datagram);
            return message.Community == community ? throw new InvalidOperationException("a fault no decode filter names") : message;
        }

        public bool TryPeekRequestId(ReadOnlyMemory<byte> datagram, out int requestId) => inner.TryPeekRequestId(datagram, out requestId);

        public bool TryPeekVersion(ReadOnlyMemory<byte> datagram, out SnmpVersion version) => inner.TryPeekVersion(datagram, out version);
    }
}
