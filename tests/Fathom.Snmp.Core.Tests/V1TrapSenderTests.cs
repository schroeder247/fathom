// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A trap sent at version 1 is an RFC 1157 Trap-PDU, and its header is the sender's to fill.</b> The
/// notification is built in the one shape the SDK models; what RFC 3584 §3.2 asks of the entity that
/// originates it — its own address in agent-addr, and a refusal where version 1 cannot carry the payload —
/// happens where it is sent.
/// </summary>
public sealed class V1TrapSenderTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid SnmpTrapAddress0 = Oid.Parse("1.3.6.1.6.3.18.1.3.0");

    private static SnmpNotificationSender To(IPEndPoint manager, ISnmpExchange exchange) => new(
        exchange, new BerSnmpCodec(), RandomRequestIds.Shared,
        new SnmpTarget { Name = "manager", EndPoint = manager, Version = SnmpVersion.V1 });

    private static async Task<SnmpNotification> FirstAsync(UdpSnmpNotificationReceiver receiver)
    {
        using var patience = new CancellationTokenSource(Eventually.Patience);
        await foreach (SnmpNotification trap in receiver.WithCancellation(patience.Token)) return trap;
        throw new InvalidOperationException("the receiver ended before a trap arrived");
    }

    /// <summary>
    /// RFC 3584 §3.2 (2): translated where it originates, a trap's agent-addr "SHALL be set to the IP address
    /// of the SNMP entity in which the notification originator resides". Sent to a manager on the loopback
    /// address, that is the loopback address — the address the datagram itself leaves from — and the receiver
    /// reads it back as <c>snmpTrapAddress.0</c>.
    /// </summary>
    [Fact]
    public async Task A_v1_trap_names_the_address_it_is_sent_from()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();

        await SnmpNotifications.Trap(LinkDown, To(receiver.EndPoint, exchange)).SendAsync();
        SnmpNotification trap = await FirstAsync(receiver);

        Assert.Equal(SnmpVersion.V1, trap.Version);
        Assert.Equal(SnmpValue.IpAddress(IPAddress.Loopback), Assert.Single(trap, binding => binding.Oid.Equals(SnmpTrapAddress0)).Value);
    }

    /// <summary>
    /// A trap being passed on already says where it began, and keeps saying it: the forwarder's own address
    /// is not written over the origin's.
    /// </summary>
    [Fact]
    public async Task A_v1_trap_that_names_where_it_began_keeps_that_address()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();
        SnmpValue origin = SnmpValue.IpAddress(IPAddress.Parse("192.0.2.7"));

        await SnmpNotifications.Trap(LinkDown, To(receiver.EndPoint, exchange)).Add(SnmpTrapAddress0, origin).SendAsync();
        SnmpNotification trap = await FirstAsync(receiver);

        Assert.Equal(origin, Assert.Single(trap, binding => binding.Oid.Equals(SnmpTrapAddress0)).Value);
    }

    /// <summary>A substrate that counts what leaves by it, so "nothing was sent" is a fact rather than an absence.</summary>
    private sealed class Counting : ISnmpExchange
    {
        public int Sent { get; private set; }

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
            => throw new SnmpUnreachableException($"'{target}' did not answer");

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
        {
            Sent++;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// RFC 3584 §3.2 (6): a notification carrying a Counter64 "cannot be sent using SNMPv1". Its sender is
    /// told so, in the SDK's own family of failures and before anything leaves — not handed a <c>true</c> for a
    /// datagram no version 1 manager can decode.
    /// </summary>
    [Fact]
    public async Task A_counter64_notification_is_refused_to_its_sender_and_nothing_is_sent()
    {
        var wire = new Counting();
        SnmpNotificationSender sender = To(new IPEndPoint(IPAddress.Loopback, 162), wire);

        SnmpProtocolException refused = await Assert.ThrowsAsync<SnmpProtocolException>(() =>
            SnmpNotifications.Trap(LinkDown, sender).Add(Oid.Parse("1.3.6.1.2.1.31.1.1.1.6.3"), SnmpValue.Counter64(5_000_000_000)).SendAsync());

        Assert.Contains("Counter64", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, wire.Sent);
    }
}
