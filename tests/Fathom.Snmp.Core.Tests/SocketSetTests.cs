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
/// <b>The socket is the address.</b> A listener bound to the unspecified address serves from one socket per
/// address the host has, so a reply leaves from the address it was asked on; and a receiver acknowledges an
/// inform from the socket it arrived on.
/// </summary>
public sealed class SocketSetTests
{
    [Fact]
    public async Task A_listener_on_the_unspecified_address_serves_from_the_loopback_address_too()
    {
        var agent = new SnmpAgent(SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("everywhere"u8.ToArray()))], SnmpMib.Default), community: "public");
        await using var listener = new UdpSnmpListener(agent, new IPEndPoint(IPAddress.Any, 0));

        Assert.NotEqual(0, listener.EndPoint.Port);
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "loop", EndPoint = new IPEndPoint(IPAddress.Loopback, listener.EndPoint.Port), Retries = 0 };
        await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());

        SnmpVariableSet read = await channel.ReadAsync(["1.3.6.1.2.1.1.5.0"]);

        Assert.Equal("everywhere", read.Get<string>("1.3.6.1.2.1.1.5.0"));
    }

    private sealed class Silent : ISnmpExchange
    {
        public List<int> RequestIds { get; } = [];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            RequestIds.Add(requestId);
            throw new SnmpUnreachableException($"'{target}' did not answer");
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A manager that never answers: the inform is sent again with the same request id, then the sender says so with false, never with an exception.</summary>
    [Fact]
    public async Task An_inform_nobody_acknowledges_is_retransmitted_and_then_reported_false()
    {
        var wire = new Silent();
        var manager = new SnmpTarget { Name = "silent", EndPoint = new IPEndPoint(IPAddress.Loopback, 1), Retries = 2 };
        var sender = new SnmpNotificationSender(wire, new BerSnmpCodec(), RandomRequestIds.Shared, manager);

        // On the concrete sender, where a default interface member did not reach (CS1061): the extension member does.
        bool acknowledged = await sender.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync();

        Assert.False(acknowledged);
        Assert.Equal(3, wire.RequestIds.Count);                                            // the ask and two retransmits
        Assert.Single(wire.RequestIds.Distinct());                                         // the same id every time
    }

    [Fact]
    public async Task An_inform_is_acknowledged_so_the_sender_knows_it_arrived()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        await using var exchange = new UdpSnmpExchange();
        // The assertion is that an acknowledgement arrives, not how fast: a budget a full-solution run on a busy
        // machine cannot miss (it failed at 2s x 2 attempts), and a green run is as quick as the loopback.
        var manager = new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint, Retries = 2, Timeout = TimeSpan.FromSeconds(10) };
        var sender = new SnmpNotificationSender(exchange, new BerSnmpCodec(), RandomRequestIds.Shared, manager);

        Task<bool> acknowledged = SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender).SendAsync();

        using var give_up = new CancellationTokenSource(Eventually.Patience);
        await foreach (SnmpNotification notification in receiver.WithCancellation(give_up.Token))
        {
            Assert.Equal(PduType.InformRequest, notification.Kind);
            break;
        }

        Assert.True(await acknowledged, "the receiver should have answered the inform");
    }
}
