// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Traps and informs over DTLS</b> (RFC 6353 §5, port <see cref="SnmpTls.NotificationPort"/>): a
/// <see cref="DtlsSnmpListener"/> whose agent is the notification receiver application (RFC 3413 §4), and the
/// notifications it takes as the stream, as the TLS receiver is. A sender is admitted in the handshake by its
/// certificate through the <see cref="SnmpTlsCertificateMap"/> (event 1620 when no rule names it); an inform is
/// acknowledged on the session it came in on, once it is buffered.
/// </summary>
/// <remarks>
/// A sender needs nothing new: the ordinary <see cref="SnmpNotificationSender"/> composed with a
/// <see cref="DtlsSnmpExchange"/> and a <see cref="TsmCodec"/> sends over DTLS. DTLS keeps a datagram's loss a loss,
/// so an inform's retries are what makes it reliable here.
/// </remarks>
public sealed class DtlsSnmpNotificationReceiver : ISnmpNotificationReceiver
{
    private readonly SnmpListenedNotifications _notifications;

    /// <summary>Bind and begin receiving.</summary>
    /// <param name="bind">Where to listen; <see cref="SnmpTls.NotificationPort"/> is the IANA port, for DTLS as for TLS.</param>
    /// <param name="certificate">This receiver's certificate, with its private key.</param>
    /// <param name="senders">Who may notify, by certificate.</param>
    /// <param name="policy">How the buffer behaves; by default <see cref="FathomStreamPolicy.Wait(int)"/> of
    /// <see cref="UdpSnmpNotificationReceiver.DefaultBuffer"/>: lossless and bounded.</param>
    /// <param name="timeProvider">The clock that stamps each arrival and measures a session's idleness.</param>
    /// <param name="logger">Where a refused sender, an undecodable message and every dropped notification are said.</param>
    /// <param name="idle">How long a sender's session may be silent before it is closed; five minutes by default.</param>
    /// <param name="metrics">Where each notification is measured; the package's own meter when <see langword="null"/>.</param>
    public DtlsSnmpNotificationReceiver(
        IPEndPoint bind,
        X509Certificate2 certificate,
        SnmpTlsCertificateMap senders,
        FathomStreamPolicy? policy = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        TimeSpan? idle = null,
        FathomMetrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(senders);
        _notifications = new SnmpListenedNotifications(
            application => new DtlsSnmpListener(application, bind, certificate, senders, logger, idle, timeProvider, metrics: metrics), policy, timeProvider, logger, new SnmpServerTelemetry(metrics, "udp", timeProvider));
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
