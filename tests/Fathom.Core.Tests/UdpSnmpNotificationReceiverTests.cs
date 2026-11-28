// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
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
/// Defects H5 and M2 in <c>docs/REVIEW-0.1.0-alpha.2.md</c>. H5: <c>TryWrite</c> returns <see langword="true"/>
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

    private static async Task<bool> Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        return condition();
    }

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
            .AddSnmp(new ConfigurationBuilder().AddInMemoryCollection(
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
            new IPEndPoint(IPAddress.Loopback, 0), policy: SnmpStreamPolicy.Wait(2));

        Assert.True(await SendBurstAsync(receiver.EndPoint), "the inform was not acknowledged while the buffer was full");

        List<int> read = await DrainAsync(receiver, enough: Traps + 1, quiet: TimeSpan.FromSeconds(2));

        Assert.Equal(Enumerable.Range(0, Traps + 1), read);
        Assert.Equal(0, receiver.DroppedCount);
    }
}
