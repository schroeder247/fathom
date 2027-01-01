// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// The USM-secured sender — v3 traps and informs, composed from the machinery that already exists rather
/// than a second copy of it. RFC 3412 §6.4 splits the two by who is authoritative:
/// <list type="bullet">
/// <item><b>A trap's sender is authoritative</b>: it goes out under THIS engine's identity (id, boots,
/// time), keys localized to our own engine ID, unconfirmed, not reportable. No discovery, no reply.</item>
/// <item><b>An inform's receiver is authoritative</b>: it is a confirmed-class exchange exactly like a
/// request — engine discovery, time sync, replay defense, RFC 3413 §3.3 retransmission — so it rides
/// <see cref="V3SnmpChannel.ExecuteAsync"/>, the one exchange loop, verbatim.</item>
/// </list>
/// </summary>
public sealed class V3SnmpNotificationSender : ISnmpNotificationSender, IAsyncDisposable
{
    private readonly ISnmpExchange _transport;
    private readonly IRequestIdSource _ids;
    private readonly ISaltSource _salt;
    private readonly SnmpEngineIdentity _identity;
    private readonly UsmUser _user;
    private readonly V3SnmpChannel _informs;
    private readonly SnmpClientTelemetry _telemetry;
    // The trap keys depend only on the fixed user and this engine's ID — never the message — so derive them
    // ONCE (each is a 1 MB RFC 3414 password hash), not per SendAsync. Lazy so construction stays cheap.
    private readonly Lazy<UsmCredentials> _trapCredentials;

    /// <summary>Create a v3 sender to <paramref name="target"/> (which must carry a <see cref="SnmpTarget.User"/>).</summary>
    /// <param name="transport">The shared UDP substrate.</param>
    /// <param name="ids">Request-id source.</param>
    /// <param name="salt">Privacy salt source (RFC 3826 §3.1).</param>
    /// <param name="identity">
    /// THIS engine's identity — the authoritative side of every trap sent here: its id, its boots, and its
    /// clock. A trap tells <see cref="SnmpEngineIdentity.Time"/>, the engine's one count (RFC 3414 §2.2), so
    /// senders made at different moments under one identity tell the same time.
    /// </param>
    /// <param name="target">Where notifications go.</param>
    /// <param name="loggerFactory">Optional logging.</param>
    /// <param name="timeProvider">The clock an inform's exchange is timed on (tests inject a fake); the system clock if null.</param>
    /// <param name="metrics">Where each notification is measured; the package's own meter when <see langword="null"/>.</param>
    public V3SnmpNotificationSender(ISnmpExchange transport, IRequestIdSource ids, ISaltSource salt,
        SnmpEngineIdentity identity, SnmpTarget target,
        ILoggerFactory? loggerFactory = null, TimeProvider? timeProvider = null, FathomMetrics? metrics = null)
        : this(transport, ids, salt, new UsmEngineCache(), identity, target, loggerFactory, timeProvider, metrics)
    {
    }

    /// <summary>The factory's form: informs share the container-wide engine-discovery cache.</summary>
    internal V3SnmpNotificationSender(ISnmpExchange transport, IRequestIdSource ids, ISaltSource salt,
        UsmEngineCache engines, SnmpEngineIdentity identity, SnmpTarget target,
        ILoggerFactory? loggerFactory = null, TimeProvider? timeProvider = null, FathomMetrics? metrics = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
        _salt = salt ?? throw new ArgumentNullException(nameof(salt));
        ArgumentNullException.ThrowIfNull(engines);
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        Target = target ?? throw new ArgumentNullException(nameof(target));
        _user = target.User ?? throw new ArgumentException("a v3 notification target needs a User", nameof(target));
        _user.Validate(nameof(target));
        _informs = new V3SnmpChannel(transport, ids, salt, engines, target,
            loggerFactory?.CreateLogger<V3SnmpChannel>(), timeProvider ?? TimeProvider.System, metrics);
        _telemetry = new SnmpClientTelemetry(target, transport, metrics, timeProvider ?? TimeProvider.System);
        _trapCredentials = new Lazy<UsmCredentials>(() => new UsmCredentials
        {
            UserName = _user.UserName,
            Auth = _user.Auth,
            // Sealed-secret overloads: octets revealed for the derivation and zeroed after, never a string.
            AuthKey = _user.Auth != AuthProtocol.None
                ? _user.LocalizedAuthKey(_identity.EngineId.Span)
                : Array.Empty<byte>(),
            Priv = _user.Priv,
            PrivKey = _user.Priv != PrivProtocol.None
                ? _user.LocalizedPrivKey(_identity.EngineId.Span)
                : Array.Empty<byte>(),
        });
    }

    /// <inheritdoc/>
    public SnmpTarget Target { get; }

    // Trap/Inform come from ISnmpNotificationSender's default implementations — the same binding for every sender.

    /// <inheritdoc/>
    public async Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        return await _telemetry.NotifyAsync(notification, SnmpVersion.V3, () => DeliverAsync(notification, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<bool> DeliverAsync(SnmpNotification notification, CancellationToken cancellationToken)
    {
        // The same sendability gate the v1/v2c sender applies (version is definitionally V3 here — the
        // v1/v2c path's community/version stamping does not apply, but the invariant does): both
        // implementations of one interface method enforce the same rules.
        SnmpNotifications.RequireSendable(SnmpVersion.V3, notification.Kind);
        SnmpMessage message = notification.ToMessage(SnmpVersion.V3, string.Empty);   // v3 carries no community: USM is the security model

        if (message.Pdu.Type == PduType.InformRequest)
        {
            // Receiver-authoritative: the one exchange loop does discovery, timeliness and retransmit. The context
            // is still this engine's, as a trap's is (RFC 3413 §3.3: where the management information exists).
            try
            {
                await _informs.ExecuteAsync(PduType.InformRequest, message.Pdu.Varbinds, 0, 0, cancellationToken, _identity.EngineId).ConfigureAwait(false);
                return true;
            }
            catch (SnmpUnreachableException) { return false; }   // unacknowledged after the retransmit budget: the exchange's word for silence
        }

        // Sender-authoritative: our identity, our clock, our keys — unconfirmed and not reportable.
        var clock = _identity.ReadClock();
        var v3 = new V3Message
        {
            MessageId = _ids.NextId(),
            Reportable = false,
            Security = new UsmSecurityParameters
            {
                EngineId = _identity.EngineId,
                EngineBoots = clock.Boots,
                EngineTime = clock.Time,
                UserName = _user.UserName,
            },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = _identity.EngineId,
                ContextName = _user.ContextName,
                Pdu = message.Pdu with { RequestId = _ids.NextId() },
            },
        };
        Span<byte> salt = stackalloc byte[8];
        _salt.NextBytes(salt);
        byte[] datagram = V3Codec.Encode(v3, _trapCredentials.Value, salt);
        await _transport.SendAsync(datagram, Target.ResolvedEndPoint, cancellationToken).ConfigureAwait(false);
        return true;   // a trap is unconfirmed by definition
    }

    /// <summary>Releases the inform channel this sender owns; the shared exchange beneath it is the container's.</summary>
    public ValueTask DisposeAsync() => _informs.DisposeAsync();
}
