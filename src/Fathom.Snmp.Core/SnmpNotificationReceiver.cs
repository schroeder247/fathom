// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>A source of inbound notifications, which IS the stream.</b> No <c>Open</c>, no <c>Start</c>, no
/// subscription object: <c>await foreach</c> over the receiver, and query it with LINQ like anything else
/// that arrives over time.
/// </summary>
/// <remarks>
/// <b>Threads and ownership.</b> One reader at a time: a second concurrent enumeration is refused, because serving it
/// would mean duplicating every notification or splitting them. Its counters are safe to read from any thread. A
/// receiver you opened is yours to dispose, which closes its socket and ends its reader; one a container injected by
/// name is the container's, follows the configuration, and is not ended by disposing it.
/// </remarks>
public interface ISnmpNotificationReceiver : IAsyncEnumerable<SnmpNotification>, IAsyncDisposable
{
    /// <summary>Where it is listening.</summary>
    IPEndPoint EndPoint { get; }

    /// <summary>How many notifications were dropped because the buffer was full under a lossy policy.</summary>
    long DroppedCount { get; }

    /// <summary>How the buffer in front of the reader behaves: the policy given, or the bounded, lossless default.</summary>
    FathomStreamPolicy Policy { get; }
}

/// <summary>
/// Listens for traps and informs on a UDP port, decodes each datagram where it arrives, and hands the
/// notifications to one reader.
/// </summary>
/// <remarks>
/// <para>
/// <b>One stream out, per the faucet.</b> A second concurrent enumeration is refused rather than served,
/// because the only thing this type could do to honour it is duplicate every notification — which is the
/// broadcast the architecture does not do. A consumer that needs two destinations fans out itself, and
/// knows what that costs.
/// </para>
/// <para>
/// <b>The clock stops at the socket.</b> Each notification is stamped when its datagram is decoded, not when
/// a consumer gets round to reading it, so a burst that waited in the buffer keeps the times it actually
/// arrived at. A stamp applied at the reader would compress a real burst into whatever shape the consumer's
/// pace happened to have.
/// </para>
/// <para>
/// The buffer is lossless and bounded by default (<see cref="FathomStreamPolicy.Wait(int)"/> of
/// <see cref="DefaultBuffer"/>): nothing is dropped in the process, and a full buffer leaves the OS's socket queue to
/// decide what to drop, which is what a UDP listener's queue is for. A trap needs no credentials and its source can be
/// spoofed, so a sender must never be what sets this process's memory; <see cref="FathomStreamPolicy.Unbounded"/> is
/// there for a reader that asks for it. A drop policy discards here and counts it, because a stream that silently
/// loses traps is indistinguishable from a quiet network: every notification the channel discards is counted in
/// <see cref="DroppedCount"/> and logged (event 1505).
/// </para>
/// <para>
/// <b>An inform is acknowledged when it arrives, under every policy.</b> Under <c>Wait</c> a full buffer
/// must not stop the receive loop, or the informs behind it go unanswered and their senders time out; so
/// what the loop has decoded and acknowledged waits in a bounded backlog behind the buffer, and only when
/// that is full too does the loop wait and the kernel's receive buffer take the back-pressure.
/// </para>
/// <para>
/// <b>One datagram is one sender's problem.</b> A datagram that will not decode, or whose notification is
/// malformed, is dropped and said (event 1502); whatever else handling it raised is caught for that datagram
/// alone (event 1045). A receive loop one datagram could end would be a port anyone able to reach it could
/// silence, for every sender and for the life of the process.
/// </para>
/// <para>
/// <b>SNMPv3, with a <see cref="UsmEngine"/> beside it</b> — as one beside a listener makes an agent speak v3.
/// RFC 3412 §6.4 splits the two notifications by who is authoritative. A <b>trap's sender</b> is: its keys
/// are localized from each user's expanded keys to the engine ID the datagram itself names — net-snmp's
/// <c>createUser -e</c>, with no engine to declare — and its timeliness is judged against what has been
/// learned of that sender's clock. An <b>inform's receiver</b> is: discovery is answered with this engine's
/// id, boots and time, and the inform is acknowledged by a v3 Response under the same user. Whatever USM
/// refuses — an unknown user, a wrong digest, a level the user lacks or is above, a stale clock, a payload
/// that does not decrypt — is counted in <see cref="UsmEngine.Stats"/>, logged (event 1506) and not delivered.
/// </para>
/// </remarks>
public sealed class UdpSnmpNotificationReceiver : ISnmpNotificationReceiver
{
    private readonly SnmpSocketSet _sockets;
    /// <summary>What this receiver promised about losing things — asked at every write, not just at construction.</summary>
    private readonly FathomStreamPolicy _policy;
    private readonly Channel<SnmpNotification> _buffer;
    /// <summary>Where the receive loop writes: the buffer itself, or under <c>Wait</c> the backlog in front of it.</summary>
    private readonly ChannelWriter<SnmpNotification> _arrivals;
    private readonly CancellationTokenSource _stop = new();
    private readonly ISnmpCodec _codec;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly SnmpServerTelemetry _telemetry;
    private readonly SnmpLogGate _undecodable, _refused;                                   // said once a window (beta SEC-005)
    private readonly Func<UsmEngine?>? _usm;                                              // asked per v3 datagram, by the receive loop alone
    private readonly Task _receiving;
    private readonly Task _handingOn;
    private long _dropped;
    private int _readers;
    private int _disposed;

    // Whether its reader closed it: the factory then opens the socket again rather than lend a closed one.
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// How many received datagrams, or acknowledged notifications, may wait in the process for the stage
    /// above. One number for both, so the receiver's memory is bounded by the same figure at each stage.
    /// </summary>
    private const int Backlog = 1024;

    /// <summary>
    /// How many notifications wait for the reader when no policy is given: the buffer of a receiver's default
    /// <see cref="FathomStreamPolicy.Wait(int)"/>, the same figure as each stage in front of it.
    /// </summary>
    public const int DefaultBuffer = Backlog;

    /// <summary>Begin listening.</summary>
    /// <param name="bind">Where to listen; port 162 is the RFC 3417 default.</param>
    /// <param name="codec">How a datagram becomes a message.</param>
    /// <param name="policy">How the buffer behaves; by default <see cref="FathomStreamPolicy.Wait(int)"/> of <see cref="DefaultBuffer"/>, lossless and bounded.</param>
    /// <param name="timeProvider">The clock that stamps each arrival.</param>
    /// <param name="logger">Where a malformed datagram, an unacknowledged inform and every dropped notification are reported.</param>
    /// <param name="usm">
    /// The USM engine that makes this receiver take v3 traps and informs, or <see langword="null"/> for v1 and
    /// v2c only: its users are who may notify, and its identity is the engine an inform is addressed to.
    /// </param>
    /// <param name="metrics">Where each notification is measured; the package's own meter when <see langword="null"/>.</param>
    public UdpSnmpNotificationReceiver(
        IPEndPoint bind,
        ISnmpCodec? codec = null,
        FathomStreamPolicy? policy = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        UsmEngine? usm = null,
        FathomMetrics? metrics = null)
        : this(usm is null ? null : () => usm, bind, codec, policy, timeProvider, logger, metrics)
    {
    }

    /// <summary>
    /// A receiver whose v3 half may arrive after it: <paramref name="usm"/> is asked for the engine each time a v3 datagram
    /// arrives, so users declared while it listens are heard on the socket it has, and nothing waiting in its buffer is lost.
    /// </summary>
    internal UdpSnmpNotificationReceiver(
        Func<UsmEngine?>? usm,
        IPEndPoint bind,
        ISnmpCodec? codec = null,
        FathomStreamPolicy? policy = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        FathomMetrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(bind);
        _usm = usm;

        _codec = codec ?? new BerSnmpCodec();
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _telemetry = new SnmpServerTelemetry(metrics, "udp", _time);
        // Its loops outlive whatever is starting it, so they leave that caller's span.
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();
        _undecodable = new SnmpLogGate(1502, _time);
        _refused = new SnmpLogGate(1506, _time);

        _policy = policy ??= FathomStreamPolicy.Wait(DefaultBuffer);
        // The drop is the channel's, so the count is too: under DropOldest, DropNewest and DropWrite the
        // writer's TryWrite answers true whether or not the item was kept, and the only thing told what was
        // discarded is the itemDropped callback. Counting TryWrite's false counted nothing (H5).
        _buffer = policy.Capacity is { } capacity
            ? Channel.CreateBounded<SnmpNotification>(
                new BoundedChannelOptions(capacity)
                {
                    FullMode = policy.WhenFull,
                    SingleReader = true,
                    SingleWriter = true,
                },
                Dropped)
            : Channel.CreateUnbounded<SnmpNotification>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        // Under Wait, the loop that acknowledges informs must not be the one that waits for the reader (M2):
        // it writes into a bounded backlog, and a second loop hands the backlog on to the buffer at the
        // reader's pace. Every other policy never waits on a write, so the loop writes to the buffer itself.
        if (policy is { Capacity: not null, IsLossy: false })
        {
            Channel<SnmpNotification> backlog = Channel.CreateBounded<SnmpNotification>(
                new BoundedChannelOptions(Backlog) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = true });
            _arrivals = backlog.Writer;
            _handingOn = Task.Run(() => HandOnAsync(backlog.Reader, _stop.Token));
        }
        else
        {
            _arrivals = _buffer.Writer;
            _handingOn = Task.CompletedTask;
        }

        // One socket per address the bind names, so an inform is acknowledged from the address it was sent to.
        _sockets = new SnmpSocketSet(bind, Backlog, logger);
        _telemetry.EndPoint = EndPoint = _sockets.EndPoint;

        // The loop starts now, not on first enumeration: a listener that only listens once somebody reads
        // would lose every trap sent before the reader arrived, which is exactly when a deployment is
        // starting and things are most likely to be trapping.
        _receiving = Task.Run(() => ReceiveAsync(_stop.Token));
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint { get; }

    /// <inheritdoc/>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <inheritdoc/>
    public FathomStreamPolicy Policy => _policy;

    /// <inheritdoc/>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the closing source is handed to the Reader, whose DisposeAsync disposes it")]
    public IAsyncEnumerator<SnmpNotification> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        // Claimed here rather than inside the iterator, so a second reader is refused when it ASKS rather
        // than when it first moves -- otherwise the mistake surfaces one await later, somewhere else.
        if (Interlocked.Increment(ref _readers) != 1)
        {
            Interlocked.Decrement(ref _readers);
            throw new InvalidOperationException(
                "this receiver already has a reader. One stream out per consumer is deliberate — the SDK "
                + "never multiplies data on anyone's behalf. Fan out from the one stream if several "
                + "destinations need it.");
        }

        var closing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        return new SnmpSingleReader<SnmpNotification>(() => Interlocked.Decrement(ref _readers), ReadAsync(closing.Token), closing);
    }

    // The token is passed explicitly rather than through [EnumeratorCancellation], which only applies to a
    // method returning IAsyncEnumerable; this one returns the enumerator, because the reader is claimed
    // before iteration begins.
    private async IAsyncEnumerator<SnmpNotification> ReadAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);

        await foreach (SnmpNotification notification in
            _buffer.Reader.ReadAllAsync(linked.Token).ConfigureAwait(false))
            yield return notification;
    }

    private async Task ReceiveAsync(CancellationToken token)
    {
        try
        {
            await foreach (SnmpSocketSet.Received received in _sockets.Datagrams.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    // A v3 datagram is the engine's to open: its scoped PDU is authenticated and may be encrypted.
                    if (_codec.TryPeekVersion(received.Datagram, out SnmpVersion version) && version is SnmpVersion.V3)
                        await ReceiveV3Async(received, token).ConfigureAwait(false);
                    else
                        await ReceiveCommunityAsync(received, token).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // isolation per datagram: whatever handling one raised -- a codec, a user store, a fault nothing foresaw -- is that datagram's, and letting it escape would end the loop and silence every trap after it. Logged as 1045 with the exception attached.
                catch (Exception failure) when (failure is not OperationCanceledException || !token.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    _logger?.NotificationFailed(failure, received.From.ToString());
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
        finally
        {
            _arrivals.TryComplete();
        }
    }

    /// <summary>
    /// One v1 or v2c datagram: decoded and stamped where it arrived, an inform acknowledged by the socket it
    /// came in on before the notification is queued.
    /// </summary>
    private async Task ReceiveCommunityAsync(SnmpSocketSet.Received received, CancellationToken token)
    {
        // Stamped HERE, at the socket, not at the reader.
        SnmpMessage message;
        SnmpNotification? notification;
        ArrayBufferWriter<byte>? acknowledgement = null;
        try
        {
            try
            {
                message = _codec.Parse(received.Datagram);
            }
            catch
            {
                _telemetry.Refused(SnmpServerTelemetry.Undecodable);
                throw;
            }

            // A notification receiver receives notifications (RFC 3413 §3.3): a trap (a v1 Trap arrives translated
            // to one, RFC 3584 §3.1) or an inform. A request, a response or a report sent to this port is none, and
            // delivering it put a stranger's GET in the notification stream (design review DOS-07).
            if (message.Pdu.Type is not (PduType.TrapV2 or PduType.InformRequest))
            {
                _logger?.NotificationUndecodable(received.From.ToString(), $"a {message.Pdu.Type} is not a notification");
                _telemetry.Refused(SnmpServerTelemetry.Undecodable);
                return;
            }

            // The clock is handed to the decoder, so ReceivedAt is read at THIS point -- the one
            // place reception time is read -- rather than anywhere downstream.
            bool deliver = true;
            if (message.Pdu.Type == PduType.InformRequest)
            {
                acknowledgement = new ArrayBufferWriter<byte>();
                _codec.Encode(SnmpResponseBudget.InformResponse(message, int.MaxValue)!, acknowledgement);
                if (acknowledgement.WrittenCount > SnmpRequestContext.RecommendedMaxResponseSize)
                {
                    deliver = false;
                    acknowledgement.Clear();
                    _codec.Encode(SnmpResponseBudget.TooBig(message), acknowledgement);
                    if (acknowledgement.WrittenCount > SnmpRequestContext.RecommendedMaxResponseSize) return;
                }
            }
            notification = deliver ? _telemetry.Receive(message, received.From, _time) : null;
        }
        catch (Exception failure) when (failure is SnmpException or Fathom.Asn.BerException)
        {
            // A malformed datagram is one sender's problem. Ending the listener over it would let
            // anyone who can reach the port silence every trap in the environment.
            if (_undecodable.Admit(_logger)) _logger?.NotificationUndecodable(received.From.ToString(), failure.Message);
            return;
        }

        // An inform is acknowledged (RFC 3416 §4.2.7): the same varbinds back as a Response, by the
        // socket it arrived on, before it is queued -- the sender is waiting, and its retransmits are
        // the cost of silence. Acknowledged whether or not a reader will ever take it: the sender's
        // question is "did it arrive", and it did.
        if (acknowledgement is not null)
        {
            try
            {
                await SnmpSocketSet.SendAsync(received.Via, acknowledgement.WrittenMemory, received.From, token).ConfigureAwait(false);
                if (_logger?.IsEnabled(LogLevel.Debug) == true) _logger.InformAcknowledged(received.From.ToString(), message.Pdu.RequestId);
            }
            catch (SocketException failure)
            {
                _logger?.InformNotAcknowledged(failure, received.From.ToString());
            }
        }

        if (notification is not null)
        {
            // WriteAsync, under every policy, because each mode then does exactly what it names: a drop
            // mode completes at once and reports what it discarded through Dropped; Unbounded never
            // waits; and Wait waits only once the backlog behind the buffer is full too. (TryWrite in
            // Wait mode returns false the instant the buffer is full, which once made the lossless
            // policy the one that dropped -- A16.)
            //
            // Waiting here does not reintroduce C3's unbounded growth: both stages are bounded and the
            // backpressure lands on the socket's own receive buffer, where the kernel accounts for it
            // (and `fathom.host.udp.undelivered` already reports it). A drop the OS makes is visible;
            // one this loop made silently was not.
            await _arrivals.WriteAsync(notification, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One v3 datagram, through the engine: an inform is acknowledged (or discovery answered) by the socket it
    /// arrived on before the notification is queued, as at v2c; a refusal is logged; a notification that
    /// passed USM is queued like any other.
    /// </summary>
    private async Task ReceiveV3Async(SnmpSocketSet.Received received, CancellationToken token)
    {
        if (_usm?.Invoke() is not { } usm)
        {
            if (_undecodable.Admit(_logger)) _logger?.NotificationUndecodable(received.From.ToString(), "an SNMPv3 message, and this receiver has no USM engine to open it");
            _telemetry.Refused(SnmpServerTelemetry.NoEngine);
            return;
        }

        var notified = new Notified(received.From, _time, _telemetry);
        UsmEngine.UsmOutcome outcome;
        try
        {
            outcome = await usm.ReceiveAsync(received.Datagram, notified, sendersEngines: true, cancellationToken: token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SnmpException or Fathom.Asn.BerException)
        {
            // USM let it through and the notification itself is malformed: one sender's problem here as at v2c,
            // and an inform that is not a notification is not acknowledged.
            if (_undecodable.Admit(_logger)) _logger?.NotificationUndecodable(received.From.ToString(), failure.Message);
            return;
        }

        if (outcome.Answer is { } answer)
        {
            try
            {
                await SnmpSocketSet.SendAsync(received.Via, answer, received.From, token).ConfigureAwait(false);
                if (notified.Notification is { IsInform: true } && _logger?.IsEnabled(LogLevel.Debug) == true)
                    _logger.InformAcknowledged(received.From.ToString(), notified.RequestId);
            }
            catch (SocketException failure)
            {
                _logger?.InformNotAcknowledged(failure, received.From.ToString());
            }
        }

        if (outcome.Refusal is { } refusal)
        {
            _telemetry.Refused(refusal);
            if (_refused.Admit(_logger)) _logger?.NotificationRefused(received.From.ToString(), refusal);
        }

        if (notified.Notification is { } notification) await _arrivals.WriteAsync(notification, token).ConfigureAwait(false);
    }

    /// <summary>
    /// The notification receiver as the engine's application (RFC 3413 §4): it takes a trap or an inform the
    /// engine let through, and answers an inform with its own varbinds as a Response — the acknowledgement
    /// the engine then signs under the inform's user and level. Anything else is not a notification, and
    /// gets nothing.
    /// </summary>
    private sealed class Notified(IPEndPoint source, TimeProvider time, SnmpServerTelemetry telemetry) : ISnmpAgent
    {
        public SnmpNotification? Notification { get; private set; }

        public int RequestId { get; private set; }

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            if (request.Pdu.Type is not (PduType.TrapV2 or PduType.InformRequest)) return ValueTask.FromResult<SnmpMessage?>(null);

            SnmpMessage? response = SnmpResponseBudget.InformResponse(request, context.MaxResponseSize);
            if (response?.Pdu.Status != SnmpErrorStatus.TooBig)
                Notification = telemetry.Receive(request, source, time) with { ContextName = context.ContextName };
            RequestId = request.Pdu.RequestId;
            return ValueTask.FromResult(response);
        }
    }

    /// <summary>
    /// Under <c>Wait</c>, moves what has been acknowledged into the buffer at the reader's pace, and completes
    /// the buffer when the backlog is done. Order is kept: one reader, one writer, first in first out.
    /// </summary>
    private async Task HandOnAsync(ChannelReader<SnmpNotification> backlog, CancellationToken token)
    {
        try
        {
            await foreach (SnmpNotification notification in backlog.ReadAllAsync(token).ConfigureAwait(false))
                await _buffer.Writer.WriteAsync(notification, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
        finally
        {
            _buffer.Writer.TryComplete();
        }
    }

    /// <summary>The buffer's item-dropped callback: the one place a policy's discard is seen, so it is counted and said here.</summary>
    private void Dropped(SnmpNotification notification)
    {
        Interlocked.Increment(ref _dropped);
        _telemetry.Metrics.NotificationDropped();
        _logger?.NotificationDropped(notification.Source?.ToString() ?? "an unknown source", notification.TrapOid.ToString(), _policy.ToString());
    }

    /// <summary>Stop listening and complete the reader.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // Cancel, close the sockets (which completes their queue), then wait for the loop that drains it.
        await _stop.CancelAsync().ConfigureAwait(false);
        await _sockets.DisposeAsync().ConfigureAwait(false);
        try { await _receiving.ConfigureAwait(false); } catch (OperationCanceledException) { /* stopping */ }
        try { await _handingOn.ConfigureAwait(false); } catch (OperationCanceledException) { /* stopping */ }

        _buffer.Writer.TryComplete();
        _stop.Dispose();
    }
}

/// <summary>What a listener has to say for itself.</summary>
internal static partial class NotificationLog
{
    [LoggerMessage(EventId = 1502, Level = LogLevel.Warning, Message = "A datagram from {Source} could not be decoded as a notification and was dropped: {Reason}")]
    public static partial void NotificationUndecodable(this ILogger logger, string source, string reason);

    [LoggerMessage(EventId = 1503, Level = LogLevel.Debug, Message = "An inform from {Source} (request-id {RequestId}) was acknowledged")]
    public static partial void InformAcknowledged(this ILogger logger, string source, int requestId);

    [LoggerMessage(EventId = 1504, Level = LogLevel.Warning, Message = "An inform from {Source} could not be acknowledged; the sender will send it again")]
    public static partial void InformNotAcknowledged(this ILogger logger, Exception failure, string source);

    [LoggerMessage(EventId = 1505, Level = LogLevel.Warning, Message = "A notification {TrapOid} from {Source} was dropped: the buffer was full under {Policy}")]
    public static partial void NotificationDropped(this ILogger logger, string source, string trapOid, string policy);

    [LoggerMessage(EventId = 1506, Level = LogLevel.Warning, Message = "An SNMPv3 message from {Source} was refused by USM and not delivered: {Reason}")]
    public static partial void NotificationRefused(this ILogger logger, string source, string reason);

    [LoggerMessage(EventId = 1509, Level = LogLevel.Error, Message = "Receiver '{Receiver}', written into the running config, could not be opened: {Reason}")]
    public static partial void ReceiverNotOpened(this ILogger logger, Exception failure, string receiver, string reason);

    [LoggerMessage(EventId = 1045, Level = LogLevel.Error, Message = "The receiver failed handling a datagram from {Source} and it was dropped")]
    public static partial void NotificationFailed(this ILogger logger, Exception failure, string source);
}
