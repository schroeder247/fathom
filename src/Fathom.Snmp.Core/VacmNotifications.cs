// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// An <see cref="ISnmpNotificationSender"/> decorator that applies a <see cref="Vacm"/>'s <b>notify view</b>
/// (RFC 3413 §3.3, step 3): a notification goes to the target only when its <c>snmpTrapOID</c> and every one of its
/// varbinds lie in the notify view the target's principal was granted — in the target's context (its USM user's; the default at v1 and v2c), under its security
/// model, at its security level. Anything else is not sent to that target, and the send answers
/// <see langword="false"/>, as an unacknowledged inform does. The mirror of <see cref="VacmAgent"/>, on the
/// sending path: <c>sender.WithVacm(vacm)</c>.
/// </summary>
/// <remarks>
/// The principal is the target's, as RFC 3413's <c>snmpTargetParams</c> names it: a v1 or v2c target's community
/// under security model 1 or 2, a USM user under model 3, or the configured TLS/DTLS target name under model 4 at authPriv. Map it with
/// <see cref="Vacm.AddCommunity"/> or <see cref="Vacm.AddUser"/> and grant the group a notify view; a principal
/// no group holds, or a group with no notify view, receives nothing.
/// </remarks>
public sealed partial class VacmNotificationSender : ISnmpNotificationSender
{
    private readonly ISnmpNotificationSender _inner;
    private readonly Vacm _vacm;
    private readonly ILogger _logger;

    /// <summary>Wrap <paramref name="inner"/>, sending only what <paramref name="vacm"/>'s notify view admits.</summary>
    /// <param name="inner">The sender to gate.</param>
    /// <param name="vacm">The access configuration.</param>
    /// <param name="logger">Where a withheld notification is said; nowhere when <see langword="null"/>.</param>
    public VacmNotificationSender(ISnmpNotificationSender inner, Vacm vacm, ILogger<VacmNotificationSender>? logger = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _vacm = vacm ?? throw new ArgumentNullException(nameof(vacm));
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc/>
    public SnmpTarget Target => _inner.Target;

    /// <inheritdoc/>
    /// <remarks>Answers <see langword="false"/> without sending when the target's notify view does not hold the notification.</remarks>
    public Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (Withheld(notification) is { } reason)
        {
            Log.Withheld(_logger, notification.TrapOid, Target.Name, reason);
            return Task.FromResult(false);
        }

        return _inner.SendAsync(notification, cancellationToken);
    }

    /// <summary>Why the notification may not go to this target, or <see langword="null"/> when it may.</summary>
    private string? Withheld(SnmpNotification notification)
    {
        SnmpTarget target = Target;
        SnmpVersion version = notification.Version ?? target.Version;
        TsmCodec? transport = (_inner as SnmpNotificationSender)?.TransportSecurity;
        string context = transport?.ContextName ?? (version is SnmpVersion.V3 ? target.User?.ContextName ?? string.Empty : string.Empty);
        (int model, string name, SnmpSecurityLevel level) = version switch
        {
            _ when transport is not null => (TsmCodec.SecurityModel, target.Name, SnmpSecurityLevel.AuthPriv),
            SnmpVersion.V3 => (3, target.User?.UserName ?? string.Empty, LevelOf(target.User)),
            SnmpVersion.V1 => (1, (notification.Community.IsEmpty ? target.Community : notification.Community).Reveal(), SnmpSecurityLevel.NoAuthNoPriv),
            _ => (2, (notification.Community.IsEmpty ? target.Community : notification.Community).Reveal(), SnmpSecurityLevel.NoAuthNoPriv),
        };

        if (!_vacm.Contexts.Contains(context)) return "its context is not one this agent serves";
        if (_vacm.GroupFor(model, name) is not { } group) return "its principal belongs to no group";
        if (_vacm.AccessFor(group, context, model, level)?.Notify is not { } view) return "its group holds no notify view";
        if (_vacm.Admits(view, notification.TrapOid) is not VacmAccess.Granted) return "the notify view does not hold snmpTrapOID";
        foreach (Varbind varbind in notification.Varbinds)
            if (_vacm.Admits(view, varbind.Oid) is not VacmAccess.Granted)
                return $"the notify view does not hold {varbind.Oid}";

        return null;
    }

    private static SnmpSecurityLevel LevelOf(UsmUser? user) => user switch
    {
        { Priv: not PrivProtocol.None } => SnmpSecurityLevel.AuthPriv,
        { Auth: not AuthProtocol.None } => SnmpSecurityLevel.AuthNoPriv,
        _ => SnmpSecurityLevel.NoAuthNoPriv,
    };

    private static partial class Log
    {
        [LoggerMessage(EventId = 1507, Level = LogLevel.Information, Message = "Notification {TrapOid} withheld from {Target}: {Reason} (RFC 3413 §3.3)")]
        public static partial void Withheld(ILogger logger, Oid trapOid, string? target, string reason);
    }
}

/// <summary>The fluent verb for <see cref="VacmNotificationSender"/>.</summary>
public static class VacmNotificationSenderExtensions
{
    /// <summary>
    /// Send through <paramref name="vacm"/>'s notify view — <c>sender.WithVacm(vacm)</c>, as an agent's reads and
    /// writes go through its read and write views. The configuration freezes here.
    /// </summary>
    /// <param name="sender">The sender to gate.</param>
    /// <param name="vacm">The access configuration.</param>
    /// <param name="logger">Where a withheld notification is said.</param>
    public static ISnmpNotificationSender WithVacm(this ISnmpNotificationSender sender, Vacm vacm, ILogger<VacmNotificationSender>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(vacm);
        vacm.MakeReadOnly();
        return new VacmNotificationSender(sender, vacm, logger);
    }

    /// <summary>Gate every sender of a collection by <paramref name="vacm"/>'s notify view, each by its own target's principal.</summary>
    /// <param name="senders">The senders, one per destination.</param>
    /// <param name="vacm">The access configuration.</param>
    /// <param name="logger">Where a withheld notification is said.</param>
    public static SnmpNotificationSenderCollection WithVacm(this SnmpNotificationSenderCollection senders, Vacm vacm, ILogger<VacmNotificationSender>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(senders);
        ArgumentNullException.ThrowIfNull(vacm);
        vacm.MakeReadOnly();
        return new SnmpNotificationSenderCollection(senders.Select(sender => (ISnmpNotificationSender)new VacmNotificationSender(sender, vacm, logger)));
    }
}
