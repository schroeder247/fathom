// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What the SDK traces</b>, listened to the framework's way: an <see cref="ActivityListener"/> on the one
/// source, a span per tick with a span per datagram beneath it.
/// </summary>
public sealed class TracingTests
{
    [Fact]
    public async Task A_poll_tick_is_a_span_and_each_exchange_beneath_it_is_a_child_span()
    {
        List<Activity> stopped = [];
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == FathomTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);

        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("traced"u8.ToArray()))], SnmpMib.Default).Serve();
        await using var exchange = new UdpSnmpExchange();
        var target = new SnmpTarget { Name = "traced-1", EndPoint = device.EndPoint, Retries = 0 };
        await using var channel = new SnmpChannel(target, exchange, new BerSnmpCodec());
        var clock = new FakeTimeProvider();
        await using var node = new FathomTargetNode(target, channel, clock: clock);
        await using FathomMonitor monitor = node.Observe(new FathomPollPlan(["1.3.6.1.2.1.1.5.0"], TimeSpan.FromSeconds(5)));

        clock.Advance(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 300; i++)
        {
            lock (stopped) if (stopped.Any(a => a.OperationName == "snmp.poll" && Equals(a.GetTagItem("fathom.node"), "traced-1"))) break;
            await Task.Delay(10);
        }

        // Other tests poll too, and the listener hears every source in the process: this test's spans are the
        // ones tagged with its node, and the datagrams beneath that tick.
        Activity poll, datagram;
        lock (stopped)
        {
            poll = Assert.Single(stopped, a => a.OperationName == "snmp.poll" && Equals(a.GetTagItem("fathom.node"), "traced-1"));
            datagram = Assert.Single(stopped, a => a.OperationName == "snmp.exchange" && a.ParentSpanId == poll.SpanId);
        }

        Assert.Equal("traced-1", poll.GetTagItem("fathom.node"));
        Assert.Equal(poll.SpanId, datagram.ParentSpanId);                                 // the datagram is the tick's
        Assert.Equal(ActivityKind.Client, datagram.Kind);
        Assert.Equal(device.EndPoint.Port, datagram.GetTagItem("server.port"));
        Assert.NotNull(datagram.GetTagItem("snmp.request_id"));
    }

    [Fact]
    public async Task A_target_that_does_not_answer_ends_its_span_in_error()
    {
        List<Activity> stopped = [];
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == FathomTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(listener);

        // A request id no other test uses: the listener hears every span in the process, and tests run in
        // parallel, so a fixed small id once matched another test's exchange as well as this one's.
        int id = System.Security.Cryptography.RandomNumberGenerator.GetInt32(1_000_000, int.MaxValue);
        await using var exchange = new UdpSnmpExchange();
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
            await exchange.ExchangeAsync(new byte[] { 0x30, 0x00 }, id, new IPEndPoint(IPAddress.Loopback, 1), TimeSpan.FromMilliseconds(50)));

        Activity datagram;
        lock (stopped) datagram = Assert.Single(stopped, a => a.OperationName == "snmp.exchange" && Equals(a.GetTagItem("snmp.request_id"), id));
        Assert.Equal(ActivityStatusCode.Error, datagram.Status);
    }
}
