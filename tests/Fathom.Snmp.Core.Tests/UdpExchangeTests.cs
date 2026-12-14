// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The substrate: one socket set, many conversations.</b> Everything asserted here is a property that
/// only shows under concurrency, and every one of them has a failure mode that looks like working software
/// — a reply delivered to the wrong waiter reads as a plausible value from the wrong target.
/// </summary>
public sealed class UdpExchangeTests : IAsyncLifetime
{
    private static readonly BerSnmpCodec Codec = new();
    private Responder _agent = null!;

    public ValueTask InitializeAsync() { _agent = new Responder(); return ValueTask.CompletedTask; }
    public ValueTask DisposeAsync() { _agent.Dispose(); return ValueTask.CompletedTask; }

    /// <summary>A UDP agent on loopback that echoes each request's id, with a drop rule and an answer a test can hold back.</summary>
    private sealed class Responder : IDisposable
    {
        private readonly Socket _socket;
        private readonly CancellationTokenSource _stop = new();

        public int Received;
        public Func<int, bool> Answer { get; set; } = _ => true;

        /// <summary>What an answer waits for: nothing, unless a test holds the agent to an event of its own.</summary>
        public Task Until { get; set; } = Task.CompletedTask;

        /// <summary>An agent on the IPv4 loopback address, or on another address of this host.</summary>
        public Responder(IPAddress? address = null)
        {
            address ??= IPAddress.Loopback;
            _socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            _socket.Bind(new IPEndPoint(address, 0));
            EndPoint = (IPEndPoint)_socket.LocalEndPoint!;
            _ = Task.Run(ServeAsync);
        }

        public IPEndPoint EndPoint { get; }

        private async Task ServeAsync()
        {
            var buffer = new byte[65535];
            while (!_stop.IsCancellationRequested)
            {
                SocketReceiveFromResult from;
                try { from = await _socket.ReceiveFromAsync(buffer, new IPEndPoint(EndPoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0), _stop.Token); }
                catch (OperationCanceledException) { return; }
                catch (SocketException) { return; }

                Interlocked.Increment(ref Received);
                SnmpMessage question = Codec.Parse(buffer.AsMemory(0, from.ReceivedBytes).ToArray());
                if (!Answer(question.Pdu.RequestId)) continue;

                await Until.WaitAsync(_stop.Token);

                var reply = new ArrayBufferWriter<byte>();
                Codec.Encode(question with { Pdu = question.Pdu with { Type = PduType.Response } }, reply);
                try { await _socket.SendToAsync(reply.WrittenMemory, from.RemoteEndPoint, _stop.Token); }
                catch (OperationCanceledException) { return; }
            }
        }

        public void Dispose() { _stop.Cancel(); _socket.Dispose(); _stop.Dispose(); }
    }

    private static ReadOnlyMemory<byte> Request(int id)
    {
        var buffer = new ArrayBufferWriter<byte>();
        Codec.Encode(new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Community = "public",
            Pdu = new Pdu
            {
                Type = PduType.GetRequest,
                RequestId = id,
                Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)],
            },
        }, buffer);
        return buffer.WrittenMemory;
    }

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_request_gets_its_reply()
    {
        await using var exchange = new UdpSnmpExchange();

        ReadOnlyMemory<byte> reply = await exchange.ExchangeAsync(Request(1234), 1234, _agent.EndPoint, Patience);

        Assert.Equal(1234, Codec.Parse(reply).Pdu.RequestId);
    }

    /// <summary>
    /// <b>The one that matters.</b> Many conversations over one socket set, each answer landing with the
    /// question that asked it. A demultiplexing fault here is invisible in a single-request test and reads,
    /// in production, as a correct value attributed to the wrong target.
    /// </summary>
    [Fact]
    public async Task Concurrent_requests_each_get_their_own_reply()
    {
        await using var exchange = new UdpSnmpExchange();

        int[] ids = [.. Enumerable.Range(1, 64)];
        int[] answered = await Task.WhenAll(ids.Select(async id =>
            Codec.Parse(await exchange.ExchangeAsync(Request(id), id, _agent.EndPoint, Patience)).Pdu.RequestId));

        Assert.Equal(ids, answered);
    }

    [Fact]
    public async Task A_target_that_never_answers_times_out()
    {
        _agent.Answer = _ => false;
        await using var exchange = new UdpSnmpExchange();

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
            await exchange.ExchangeAsync(Request(7), 7, _agent.EndPoint, TimeSpan.FromMilliseconds(200)));
    }

    /// <summary>A reply nobody is waiting for is dropped, not mistaken for one that is.</summary>
    [Fact]
    public async Task An_unmatched_reply_is_ignored()
    {
        await using var exchange = new UdpSnmpExchange();

        // The agent answers the id it was sent, so asking under a different id leaves our waiter unfulfilled.
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
            await exchange.ExchangeAsync(Request(11), 22, _agent.EndPoint, TimeSpan.FromMilliseconds(300)));
    }

    /// <summary>
    /// The correlation table must not leak. A slot held after its exchange ended is invisible for a week and
    /// then is an outage, so it is asserted rather than assumed.
    /// </summary>
    [Fact]
    public async Task Nothing_is_left_pending_once_the_exchanges_are_done()
    {
        await using var exchange = new UdpSnmpExchange();

        await Task.WhenAll(Enumerable.Range(1, 32).Select(id =>
            exchange.ExchangeAsync(Request(id), id, _agent.EndPoint, Patience).AsTask()));

        _agent.Answer = _ => false;
        try { await exchange.ExchangeAsync(Request(99), 99, _agent.EndPoint, TimeSpan.FromMilliseconds(150)); }
        catch (SnmpUnreachableException) { /* the point: even a failure releases its slot */ }

        Assert.Equal(0, exchange.Pending);
    }

    /// <summary>
    /// <b>M4.</b> A datagram larger than UDP can carry is refused by the host before anything is sent — and
    /// refused as an <see cref="SnmpMessageSizeException"/>, never the raw <c>SocketException</c> ("Message
    /// too long") that escaped every SNMP filter and ended a PowerShell run. Its slot is released too.
    /// </summary>
    [Fact]
    public async Task A_datagram_larger_than_udp_can_carry_is_refused_as_too_large_and_releases_its_slot()
    {
        await using var exchange = new UdpSnmpExchange();
        byte[] oversized = new byte[70_000];        // past 65,507, the most an IPv4 UDP datagram can carry

        SnmpMessageSizeException refused = await Assert.ThrowsAsync<SnmpMessageSizeException>(async () =>
            await exchange.ExchangeAsync(oversized, 5, _agent.EndPoint, Patience));

        Assert.Equal(70_000, refused.Size);
        Assert.IsType<SocketException>(refused.InnerException);
        Assert.Equal(0, exchange.Pending);
        Assert.Equal(0, Volatile.Read(ref _agent.Received));
    }

    /// <summary>
    /// The bound refuses in Fathom's vocabulary. Eleven filters across the SDK read
    /// <c>is TimeoutException or SnmpException</c> to mean "not answering"; the limiter's own
    /// RateLimiterRejectedException is neither and would escape every one of them.
    /// </summary>
    /// <remarks>
    /// The agent holds its answer until the newcomer has been refused, rather than for a span of time. It used to hold
    /// for three seconds under a five-second timeout, a margin of two; on a loaded Windows runner the run took nine, and
    /// the answer due at three was read after the timeout had fired. The holder has its permit once its request has
    /// reached the agent, which is the event waited for, where a 200 ms sleep used to stand.
    /// </remarks>
    [Fact]
    public async Task An_exhausted_in_flight_bound_refuses_in_the_snmp_family()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _agent.Until = answer.Task;
        await using var exchange = new UdpSnmpExchange(new SnmpExchangeOptions { InFlight = 1, Queue = 0 });

        Task<ReadOnlyMemory<byte>> holder = exchange.ExchangeAsync(Request(1), 1, _agent.EndPoint, Patience).AsTask();
        Assert.True(await Eventually.TrueAsync(() => Volatile.Read(ref _agent.Received) == 1), "the first request never reached the agent");

        SnmpOverloadedException refused = await Assert.ThrowsAsync<SnmpOverloadedException>(async () =>
            await exchange.ExchangeAsync(Request(2), 2, _agent.EndPoint, Patience));

        Assert.IsAssignableFrom<SnmpException>(refused);
        Assert.Equal("inFlight", refused.Limit);

        // And the exchange that held the only permit still completes: the bound refuses the newcomer, it
        // does not punish whoever was already being served.
        answer.SetResult();
        Assert.Equal(1, Codec.Parse(await holder).Pdu.RequestId);
    }

    // ── unreachable, said with the target and the reason ───────────────────────────────────────────

    /// <summary>
    /// A timeout names who went quiet and says that is what happened, so a caller prints the target and
    /// branches on <see cref="SnmpUnreachableException.Reason"/> instead of on which members are null.
    /// </summary>
    [Fact]
    public async Task A_timeout_names_the_target_and_says_no_answer()
    {
        _agent.Answer = _ => false;
        await using var exchange = new UdpSnmpExchange();

        SnmpUnreachableException silent = await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
            await exchange.ExchangeAsync(Request(7), 7, _agent.EndPoint, TimeSpan.FromMilliseconds(200)));

        Assert.Equal(_agent.EndPoint, silent.EndPoint);
        Assert.Equal(SnmpUnreachableReason.NoAnswer, silent.Reason);
    }

    /// <summary>
    /// A datagram this host will not send — no route to the network, the interface down, the address one it may
    /// not send to — is the target being unreachable, in the family every caller filters on, with the socket's
    /// own refusal inside it. Raw, the <c>SocketException</c> was outside every filter: it ended a run across
    /// many targets, and neither the retransmit nor the breaker counted it.
    /// </summary>
    /// <remarks>
    /// The unspecified address on port 0 is the one destination every platform refuses before anything leaves:
    /// Linux refuses port 0, macOS both, and Windows the unspecified address. The broadcast address was the
    /// premise first, and Windows sends a broadcast that Linux and macOS deny a socket without <c>SO_BROADCAST</c>.
    /// </remarks>
    [Fact]
    public async Task A_datagram_this_host_will_not_send_is_the_target_unreachable_and_releases_its_slot()
    {
        await using var exchange = new UdpSnmpExchange();
        var nowhere = new IPEndPoint(IPAddress.Any, 0);

        SnmpUnreachableException refused = await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
            await exchange.ExchangeAsync(Request(5), 5, nowhere, Patience));

        Assert.Equal(SnmpUnreachableReason.SendFailed, refused.Reason);
        Assert.Equal(nowhere, refused.EndPoint);
        Assert.IsType<SocketException>(refused.InnerException);
        Assert.Equal(0, exchange.Pending);
    }

    /// <summary>And a trap that cannot be sent is refused the same way: one seam, both verbs.</summary>
    [Fact]
    public async Task A_notification_this_host_will_not_send_is_refused_the_same_way()
    {
        await using var exchange = new UdpSnmpExchange();

        SnmpUnreachableException refused = await Assert.ThrowsAsync<SnmpUnreachableException>(async () =>
            await exchange.SendAsync(Request(5), new IPEndPoint(IPAddress.Any, 0)));

        Assert.Equal(SnmpUnreachableReason.SendFailed, refused.Reason);
    }

    // ── correlation is by request id and source address together ───────────────────────────────────

    /// <summary>
    /// <b>One id, two targets, both in flight.</b> Ids are independent random draws, so across a thousand
    /// conversations two alike is a matter of minutes — and it is no collision at all, because a reply is told
    /// apart by where it came from. Each answer lands with the question that asked that target.
    /// </summary>
    [Fact]
    public async Task One_request_id_in_flight_to_two_targets_gets_each_its_own_reply()
    {
        if (!Socket.OSSupportsIPv6) Assert.Skip("this host has no IPv6 loopback, so it has one loopback address and no second target to ask");
        using var other = new Responder(IPAddress.IPv6Loopback);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _agent.Until = answer.Task;
        await using var exchange = new UdpSnmpExchange();

        Task<ReadOnlyMemory<byte>> held = exchange.ExchangeAsync(Request(77), 77, _agent.EndPoint, Patience).AsTask();
        Assert.True(await Eventually.TrueAsync(() => Volatile.Read(ref _agent.Received) == 1), "the first request never reached its agent");

        ReadOnlyMemory<byte> second = await exchange.ExchangeAsync(Request(77), 77, other.EndPoint, Patience);

        Assert.Equal(77, Codec.Parse(second).Pdu.RequestId);
        Assert.Equal(1, Volatile.Read(ref other.Received));
        Assert.False(held.IsCompleted);                                    // the other target's answer was not the first's
        answer.SetResult();
        Assert.Equal(77, Codec.Parse(await held).Pdu.RequestId);
        Assert.Equal(0, exchange.Pending);
    }

    /// <summary>
    /// The same id to the same target twice is the one case that cannot be told apart, and it is refused
    /// in the family, saying which id — so whoever drew it draws another — and without disturbing the first.
    /// </summary>
    [Fact]
    public async Task A_request_id_already_in_flight_to_the_same_target_is_refused_as_in_use()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _agent.Until = answer.Task;
        await using var exchange = new UdpSnmpExchange();

        Task<ReadOnlyMemory<byte>> held = exchange.ExchangeAsync(Request(77), 77, _agent.EndPoint, Patience).AsTask();
        Assert.True(await Eventually.TrueAsync(() => Volatile.Read(ref _agent.Received) == 1), "the first request never reached the agent");

        SnmpRequestIdInUseException taken = await Assert.ThrowsAsync<SnmpRequestIdInUseException>(async () =>
            await exchange.ExchangeAsync(Request(77), 77, _agent.EndPoint, Patience));

        Assert.Equal(77, taken.RequestId);
        Assert.Equal(_agent.EndPoint, taken.EndPoint);
        Assert.Equal(1, Volatile.Read(ref _agent.Received));               // nothing was sent for the second
        answer.SetResult();
        Assert.Equal(77, Codec.Parse(await held).Pdu.RequestId);
        Assert.Equal(0, exchange.Pending);
    }

    /// <summary>
    /// Sockets are a resource the substrate sizes, not something a caller thinks about. Whatever the count,
    /// every conversation still finds its own answer — the lane an endpoint hashes to is an implementation
    /// detail and must stay one.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Any_number_of_sockets_still_answers_every_caller(int sockets)
    {
        await using var exchange = new UdpSnmpExchange(new SnmpExchangeOptions { Sockets = sockets });

        int[] ids = [.. Enumerable.Range(100, 24)];
        int[] answered = await Task.WhenAll(ids.Select(async id =>
            Codec.Parse(await exchange.ExchangeAsync(Request(id), id, _agent.EndPoint, Patience)).Pdu.RequestId));

        Assert.Equal(ids, answered);
        Assert.Equal(sockets, exchange.Sockets);
    }
}
