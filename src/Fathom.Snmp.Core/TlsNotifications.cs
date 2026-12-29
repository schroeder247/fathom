// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Traps and informs over TLS</b> (RFC 6353, port <see cref="SnmpTls.NotificationPort"/>): a
/// <see cref="TlsSnmpListener"/> whose agent is the notification receiver application (RFC 3413 §4), and the
/// notifications it takes as the stream — <c>await foreach</c> over it, as over the UDP receiver.
/// </summary>
/// <remarks>
/// <para>
/// <b>Who may notify is who the map names.</b> A sender is admitted in the TLS handshake by its certificate,
/// through the same <see cref="SnmpTlsCertificateMap"/> an agent admits a manager by; a certificate no rule names
/// is refused there (event 1615) and nothing it sends is read.
/// </para>
/// <para>
/// <b>An inform is acknowledged once it is buffered</b>: the same varbinds back as a Response, on the session it
/// came in on, under its context and level. The transport is reliable, so under a <c>Wait</c> policy a full
/// buffer holds that session's reading — TCP carries the back-pressure to that sender, and its inform waits
/// rather than being acknowledged and then lost. A drop policy discards, counts in <see cref="DroppedCount"/>
/// and says so (event 1505), as at UDP.
/// </para>
/// <para>
/// A message that will not decode is dropped and said (event 1616); a trap or inform whose preamble is
/// malformed is too (event 1502). Neither ends the session, and no other sender's.
/// </para>
/// </remarks>
public sealed class TlsSnmpNotificationReceiver : ISnmpNotificationReceiver
{
    private readonly SnmpListenedNotifications _notifications;

    /// <summary>Bind and begin receiving.</summary>
    /// <param name="bind">Where to listen; <see cref="SnmpTls.NotificationPort"/> is the IANA port.</param>
    /// <param name="certificate">This receiver's certificate, with its private key.</param>
    /// <param name="senders">Who may notify, by certificate.</param>
    /// <param name="policy">How the buffer behaves; by default <see cref="FathomStreamPolicy.Wait(int)"/> of
    /// <see cref="UdpSnmpNotificationReceiver.DefaultBuffer"/>: lossless, and a full buffer slows the senders' sessions.</param>
    /// <param name="timeProvider">The clock that stamps each arrival.</param>
    /// <param name="logger">Where a refused sender, an undecodable message and every dropped notification are said.</param>
    /// <param name="metrics">Where each notification is measured; the package's own meter when <see langword="null"/>.</param>
    public TlsSnmpNotificationReceiver(
        IPEndPoint bind,
        X509Certificate2 certificate,
        SnmpTlsCertificateMap senders,
        FathomStreamPolicy? policy = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        FathomMetrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(senders);
        _notifications = new SnmpListenedNotifications(
            application => new TlsSnmpListener(application, bind, certificate, senders, logger, timeProvider, metrics: metrics), policy, timeProvider, logger, new SnmpServerTelemetry(metrics, "tcp", timeProvider));
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint => _notifications.EndPoint;

    /// <inheritdoc/>
    public long DroppedCount => _notifications.DroppedCount;

    /// <inheritdoc/>
    public FathomStreamPolicy Policy => _notifications.Policy;

    /// <inheritdoc/>
    public IAsyncEnumerator<SnmpNotification> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => _notifications.GetAsyncEnumerator(cancellationToken);

    /// <summary>Stop listening, close every session, and complete the reader.</summary>
    public ValueTask DisposeAsync() => _notifications.DisposeAsync();
}

/// <summary>
/// The notification receiver application (RFC 3413 §4) behind any session listener: what arrives is buffered under a
/// <see cref="FathomStreamPolicy"/> and read by one reader, and an inform is answered on the session it came in on.
/// TLS and DTLS differ only in the listener.
/// </summary>
internal sealed class SnmpListenedNotifications : ISnmpNotificationReceiver
{
    private readonly Channel<SnmpNotification> _buffer;
    private readonly FathomStreamPolicy _policy;
    private readonly ISnmpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ILogger? _logger;
    private readonly SnmpServerTelemetry _telemetry;
    private long _dropped;
    private int _readers;
    private int _disposed;

    /// <summary>Begin receiving through the listener <paramref name="listen"/> makes around the receiver application.</summary>
    public SnmpListenedNotifications(Func<ISnmpAgent, ISnmpListener> listen, FathomStreamPolicy? policy, TimeProvider? timeProvider, ILogger? logger, SnmpServerTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(listen);
        _logger = logger;
        _telemetry = telemetry;
        _policy = policy ??= FathomStreamPolicy.Wait(UdpSnmpNotificationReceiver.DefaultBuffer);
        _buffer = policy.Capacity is { } capacity
            ? Channel.CreateBounded<SnmpNotification>(
                new BoundedChannelOptions(capacity) { FullMode = policy.WhenFull, SingleReader = true },
                Dropped)
            : Channel.CreateUnbounded<SnmpNotification>(new UnboundedChannelOptions { SingleReader = true });

        // Listening starts now, not on first read: a trap sent before the reader arrives is still taken.
        _listener = listen(new Notified(_buffer.Writer, timeProvider ?? TimeProvider.System, logger, telemetry));
        telemetry.EndPoint = EndPoint = _listener.EndPoint;
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint { get; }

    /// <inheritdoc/>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <inheritdoc/>
    public FathomStreamPolicy Policy => _policy;

    /// <inheritdoc/>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the closing source is handed to the reader, whose DisposeAsync disposes it")]
    public IAsyncEnumerator<SnmpNotification> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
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

    private async IAsyncEnumerator<SnmpNotification> ReadAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        await foreach (SnmpNotification notification in _buffer.Reader.ReadAllAsync(linked.Token).ConfigureAwait(false))
            yield return notification;
    }

    private void Dropped(SnmpNotification notification)
    {
        Interlocked.Increment(ref _dropped);
        _telemetry.Metrics.NotificationDropped();
        _logger?.NotificationDropped(notification.Source?.ToString() ?? "an unknown source", notification.TrapOid.ToString(), _policy.ToString());
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _listener.DisposeAsync().ConfigureAwait(false);
        _buffer.Writer.TryComplete();
        _stop.Dispose();
    }

    /// <summary>
    /// The notification receiver as the listener's application: a trap or an inform is buffered, and an inform
    /// answered with its own varbinds as a Response, which the listener sends back under the inform's context and
    /// level. Anything else is not a notification, and gets nothing.
    /// </summary>
    private sealed class Notified(ChannelWriter<SnmpNotification> arrivals, TimeProvider time, ILogger? logger, SnmpServerTelemetry telemetry) : ISnmpAgent
    {
        public async ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            if (request.Pdu.Type is not (PduType.TrapV2 or PduType.InformRequest)) return null;

            SnmpMessage? response = SnmpResponseBudget.InformResponse(request, context.MaxResponseSize);
            if (response?.Pdu.Status == SnmpErrorStatus.TooBig) return response;
            IPEndPoint source = context.Source ?? new IPEndPoint(IPAddress.None, 0);   // the listener always says who
            SnmpNotification notification;
            try
            {
                notification = telemetry.Receive(request, source, time);
            }
            catch (SnmpException malformed)
            {
                logger?.NotificationUndecodable(source.ToString(), malformed.Message);
                return null;
            }

            await arrivals.WriteAsync(notification, cancellationToken).ConfigureAwait(false);
            return response;
        }
    }
}
