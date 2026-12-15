// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>Whether a notification entry's targets get traps or informs (SNMP-NOTIFICATION-MIB <c>snmpNotifyType</c>, whose values these are).</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1008:Enums should have zero value", Justification = "the values are the MIB's, which has no zero")]
public enum SnmpNotifyType
{
    /// <summary>An unconfirmed notification: a trap.</summary>
    Trap = 1,

    /// <summary>A confirmed notification: an inform, retried until acknowledged.</summary>
    Inform = 2,
}

/// <summary>One row of SNMP-NOTIFICATION-MIB's <c>snmpNotifyTable</c>: the targets carrying <paramref name="Tag"/> get notifications as <paramref name="Type"/>.</summary>
/// <param name="Tag">The tag a target must carry to be selected (<c>snmpNotifyTag</c>); one of the target's <see cref="SnmpTarget.Tags"/> keys.</param>
/// <param name="Type">Traps or informs (<c>snmpNotifyType</c>).</param>
public sealed record SnmpNotifyEntry(string Tag, SnmpNotifyType Type = SnmpNotifyType.Trap);

/// <summary>
/// <b>Who gets which notifications, as RFC 3413 configures it</b> (§3.2, §4–§7): the <c>snmpNotifyTable</c> that selects
/// targets by tag and says trap or inform, and the filter profiles (<c>snmpNotifyFilterProfileTable</c>,
/// <c>snmpNotifyFilterTable</c>) that hold back what a target should not see. The targets themselves are ordinary
/// <see cref="SnmpTarget"/>s: their <see cref="SnmpTarget.Tags"/> keys are the <c>snmpTargetAddrTagList</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Senders"/> is the notification originator: one sender per target a notify entry selects, sending as the entry
/// says and through the target's filter. <see cref="ToVarbinds"/> is the same configuration served as SNMP-TARGET-MIB and
/// SNMP-NOTIFICATION-MIB rows, read-only, so a manager can read what the agent will send where.
/// </para>
/// <para>
/// A filter is a <see cref="VacmView"/>: RFC 3413 §6 uses VACM's view families (subtree, mask, included or excluded,
/// longest match wins). A notification goes to a filtered target only if the filter holds its <c>snmpTrapOID</c> and
/// every one of its objects; a target with no filter gets everything its entries select.
/// </para>
/// </remarks>
public sealed partial class SnmpNotifyConfiguration
{
    private readonly Dictionary<string, SnmpNotifyEntry> _notify = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VacmView> _profiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _filters = new(StringComparer.Ordinal);
    private readonly Lazy<FrozenDictionary<string, ResolvedView>> _resolved;
    private Func<string, Oid> _resolveSubtree = Oid.Parse;

    /// <summary>An empty configuration: no entry selects any target until one is added.</summary>
    public SnmpNotifyConfiguration() => _resolved = new(() =>
        _profiles.ToFrozenDictionary(profile => profile.Key, profile => profile.Value.Resolve(_resolveSubtree), StringComparer.Ordinal));

    /// <summary>The <c>snmpNotifyTable</c>, by <c>snmpNotifyName</c>.</summary>
    public IReadOnlyDictionary<string, SnmpNotifyEntry> Entries => _notify;

    /// <summary>The filter profiles (<c>snmpNotifyFilterTable</c>), by <c>snmpNotifyFilterProfileName</c>.</summary>
    public IReadOnlyDictionary<string, VacmView> Profiles => _profiles;

    /// <summary>Which target is filtered by which profile (<c>snmpNotifyFilterProfileTable</c>), by target name.</summary>
    public IReadOnlyDictionary<string, string> Filters => _filters;

    /// <summary>Whether the configuration is serving, and so can no longer change.</summary>
    public bool IsReadOnly => _resolved.IsValueCreated;

    /// <summary>Send to the targets tagged <paramref name="tag"/>, as <paramref name="type"/> (a <c>snmpNotifyEntry</c>).</summary>
    /// <param name="name">The entry's name (<c>snmpNotifyName</c>).</param>
    /// <param name="tag">The tag a target must carry, as a key of its <see cref="SnmpTarget.Tags"/>.</param>
    /// <param name="type">Traps or informs.</param>
    public SnmpNotifyConfiguration AddNotify(string name, string tag, SnmpNotifyType type = SnmpNotifyType.Trap)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        if (tag.Any(char.IsWhiteSpace)) throw new ArgumentException($"a tag holds no white space (RFC 3413 SnmpTagValue): '{tag}'", nameof(tag));
        VerifyMutable();
        _notify[name] = new SnmpNotifyEntry(tag, type);
        return this;
    }

    /// <summary>Define a filter profile: the families of objects a filtered target may be sent (<c>snmpNotifyFilterTable</c>).</summary>
    /// <param name="profile">The profile's name.</param>
    /// <param name="configure">Its families: <c>f =&gt; f.Include("1.3.6.1.6.3.1.1.5").Exclude("1.3.6.1.6.3.1.1.5.1")</c>.</param>
    public SnmpNotifyConfiguration AddFilter(string profile, Action<VacmView> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(profile);
        ArgumentNullException.ThrowIfNull(configure);
        VerifyMutable();
        var view = new VacmView();
        configure(view);
        _profiles[profile] = view;
        return this;
    }

    /// <summary>Filter what <paramref name="target"/> is sent through <paramref name="profile"/> (a <c>snmpNotifyFilterProfileEntry</c>).</summary>
    /// <param name="target">The target's name.</param>
    /// <param name="profile">A profile <see cref="AddFilter"/> defines.</param>
    public SnmpNotifyConfiguration Filter(string target, string profile)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        ArgumentException.ThrowIfNullOrEmpty(profile);
        VerifyMutable();
        _filters[target] = profile;
        return this;
    }

    /// <summary>Resolve filter subtrees given as names with <paramref name="resolver"/> (a MIB name to its OID), as <see cref="Vacm.ResolveSubtreesWith"/> does.</summary>
    /// <param name="resolver">The name resolver; dotted OIDs by default.</param>
    public SnmpNotifyConfiguration ResolveSubtreesWith(Func<string, Oid> resolver)
    {
        VerifyMutable();
        _resolveSubtree = resolver ?? throw new ArgumentNullException(nameof(resolver));
        return this;
    }

    /// <summary>Freeze the configuration: every filter resolves here, so a profile that names no object fails where it was written.</summary>
    /// <exception cref="InvalidOperationException">A target is filtered by a profile that is not defined.</exception>
    public void MakeReadOnly()
    {
        if (_filters.FirstOrDefault(filter => !_profiles.ContainsKey(filter.Value)) is { Key: not null } missing)
            throw new InvalidOperationException($"target '{missing.Key}' is filtered by profile '{missing.Value}', which no AddFilter defines");
        _ = _resolved.Value;
    }

    private void VerifyMutable()
    {
        if (IsReadOnly) throw new InvalidOperationException("this notification configuration is serving and can no longer be configured");
    }

    /// <summary>
    /// <b>The notification originator</b> (RFC 3413 §3.2): for each entry, every one of <paramref name="targets"/> that
    /// carries its tag, sent to as the entry says and through the target's filter. A target two entries select with the
    /// same type is sent to once; with both types, once as each. A v1 target is sent traps, since RFC 1157 has no inform.
    /// </summary>
    /// <param name="factory">Makes each target's sender.</param>
    /// <param name="targets">The candidate targets (<c>snmpTargetAddrTable</c>).</param>
    /// <param name="logger">Where a notification a filter holds back is said.</param>
    public SnmpNotificationSenderCollection Senders(ISnmpNotificationSenderFactory factory, IEnumerable<SnmpTarget> targets, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(targets);
        MakeReadOnly();
        ILogger log = logger ?? NullLogger.Instance;
        return new SnmpNotificationSenderCollection(Selected(targets)
            .Select(selected => new SnmpNotifySender(
                factory.Create(selected.Target),
                selected.Type,
                _filters.TryGetValue(selected.Target.Name ?? string.Empty, out string? profile) ? (profile, _resolved.Value[profile]) : null,
                log)));
    }

    /// <summary>Each target an entry selects, once per type.</summary>
    private IEnumerable<(SnmpTarget Target, SnmpNotifyType Type)> Selected(IEnumerable<SnmpTarget> targets)
        => targets
            .SelectMany(target => _notify.Values
                .Where(entry => target.Tags.ContainsKey(entry.Tag))
                .Select(entry => (Target: target, Type: target.Version is SnmpVersion.V1 ? SnmpNotifyType.Trap : entry.Type)))
            .Distinct();

    /// <summary>
    /// This configuration and <paramref name="targets"/> as an agent serves them, read-only (<c>readOnly(5)</c> storage,
    /// <c>active(1)</c> rows): SNMP-TARGET-MIB's <c>snmpTargetAddrTable</c> and <c>snmpTargetParamsTable</c>, one row of
    /// each per target under its name, and SNMP-NOTIFICATION-MIB's notify, filter profile and filter tables.
    /// </summary>
    /// <remarks>
    /// A v1 or v2c target's security name is served as the target's name: the community is a secret, and is never served.
    /// A target with no address yet resolved, a tag with white space in it and a filter given as a predicate rather
    /// than a subtree have no form in these tables, and are left out.
    /// </remarks>
    /// <param name="targets">The targets, as <see cref="Senders"/> takes them.</param>
    public IEnumerable<Varbind> ToVarbinds(IEnumerable<SnmpTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        MakeReadOnly();
        var bindings = new List<Varbind>();
        foreach (SnmpTarget target in targets)
        {
            if (string.IsNullOrEmpty(target.Name) || target.ResolvedEndPoint is not { } endPoint) continue;
            Oid row = Implied(target.Name);
            (Oid domain, byte[] address) = Address(endPoint);
            Row(bindings, TargetObjects.AddrEntry, row,
                (2, SnmpValue.ObjectIdentifier(domain)),
                (3, SnmpValue.OctetString(address)),
                (4, SnmpValue.Integer((long)target.Timeout.TotalMilliseconds / 10)),
                (5, SnmpValue.Integer(Math.Clamp(target.Retries, 0, 255))),
                (6, SnmpValue.OctetString(string.Join(' ', target.Tags.Keys.Where(tag => !tag.Any(char.IsWhiteSpace)).Order(StringComparer.Ordinal)))),
                (7, SnmpValue.OctetString(target.Name)));
            (int mp, int model, string name, int level) = target.Version switch
            {
                SnmpVersion.V3 => (3, 3, target.User?.UserName ?? string.Empty, Level(target.User)),
                SnmpVersion.V1 => (0, 1, target.Name, 1),
                _ => (1, 2, target.Name, 1),
            };
            Row(bindings, TargetObjects.ParamsEntry, row,
                (2, SnmpValue.Integer(mp)), (3, SnmpValue.Integer(model)), (4, SnmpValue.OctetString(name)), (5, SnmpValue.Integer(level)));
            if (_filters.TryGetValue(target.Name, out string? profile))
                Row(bindings, TargetObjects.FilterProfileEntry, row, 1, (1, SnmpValue.OctetString(profile)));
        }

        foreach ((string name, SnmpNotifyEntry entry) in _notify)
            Row(bindings, TargetObjects.NotifyEntry, Implied(name), (2, SnmpValue.OctetString(entry.Tag)), (3, SnmpValue.Integer((int)entry.Type)));

        foreach ((string profile, VacmView view) in _profiles)
        {
            ResolvedView resolved = _resolved.Value[profile];
            foreach ((Oid subtree, bool included, byte[] mask) in resolved.Families)
            {
                Oid row = MibValues.JoinIndex([SnmpValue.OctetString(profile), SnmpValue.ObjectIdentifier(subtree)], implied: true);
                Row(bindings, TargetObjects.FilterEntry, row, (2, SnmpValue.OctetString(mask)), (3, SnmpValue.Integer(included ? 1 : 2)));
            }
        }

        bindings.Sort((a, b) => a.Oid.CompareTo(b.Oid));
        return bindings;
    }

    private static void Row(List<Varbind> bindings, Oid entry, Oid row, params (uint Column, SnmpValue Value)[] columns)
        => Row(bindings, entry, row, (int)columns[^1].Column, columns);

    /// <summary>The row's columns, then its storage type (<c>readOnly</c>) and row status (<c>active</c>) as the two after the last.</summary>
    private static void Row(List<Varbind> bindings, Oid entry, Oid row, int last, params (uint Column, SnmpValue Value)[] columns)
    {
        foreach ((uint column, SnmpValue value) in columns)
            bindings.Add(new Varbind(entry.Append(column).Concat(row), value));
        bindings.Add(new Varbind(entry.Append((uint)last + 1).Concat(row), SnmpValue.Integer(5)));
        bindings.Add(new Varbind(entry.Append((uint)last + 2).Concat(row), SnmpValue.Integer(1)));
    }

    private static Oid Implied(string name) => MibValues.JoinIndex([SnmpValue.OctetString(name)], implied: true);

    private static int Level(UsmUser? user) => user switch
    {
        { Priv: not PrivProtocol.None } => 3,
        { Auth: not AuthProtocol.None } => 2,
        _ => 1,
    };

    /// <summary>The endpoint as a <c>TDomain</c> and <c>TAddress</c>: RFC 3417's <c>snmpUDPDomain</c> for IPv4, RFC 3419's <c>transportDomainUdpIpv6</c> for IPv6.</summary>
    private static (Oid Domain, byte[] Address) Address(IPEndPoint endPoint)
    {
        IPAddress ip = endPoint.Address.IsIPv4MappedToIPv6 ? endPoint.Address.MapToIPv4() : endPoint.Address;
        byte[] address = [.. ip.GetAddressBytes(), (byte)(endPoint.Port >> 8), (byte)endPoint.Port];
        return (ip.AddressFamily is AddressFamily.InterNetwork ? TargetObjects.UdpDomain : TargetObjects.UdpIpv6Domain, address);
    }

    private static class TargetObjects
    {
        public static readonly Oid AddrEntry = Oid.Parse("1.3.6.1.6.3.12.1.2.1");
        public static readonly Oid ParamsEntry = Oid.Parse("1.3.6.1.6.3.12.1.3.1");
        public static readonly Oid NotifyEntry = Oid.Parse("1.3.6.1.6.3.13.1.1.1");
        public static readonly Oid FilterProfileEntry = Oid.Parse("1.3.6.1.6.3.13.1.2.1");
        public static readonly Oid FilterEntry = Oid.Parse("1.3.6.1.6.3.13.1.3.1");
        public static readonly Oid UdpDomain = Oid.Parse("1.3.6.1.6.1.1");
        public static readonly Oid UdpIpv6Domain = Oid.Parse("1.3.6.1.2.1.100.1.2");
    }
}

/// <summary>A target's sender as a notify entry selected it: the entry's type, through the target's filter (RFC 3413 §3.2, §6).</summary>
internal sealed partial class SnmpNotifySender(ISnmpNotificationSender inner, SnmpNotifyType type, (string Name, ResolvedView View)? filter, ILogger logger) : ISnmpNotificationSender
{
    /// <inheritdoc/>
    public SnmpTarget Target => inner.Target;

    /// <inheritdoc/>
    /// <remarks>Answers <see langword="false"/> without sending when the target's filter does not hold the notification.</remarks>
    public Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (filter is { } applied)
        {
            ResolvedView view = applied.View;
            Oid? outside = !view.Contains(notification.TrapOid) ? notification.TrapOid
                : notification.Varbinds.Select(binding => (Oid?)binding.Oid).FirstOrDefault(oid => !view.Contains(oid!.Value));
            if (outside is { } excluded)
            {
                if (logger.IsEnabled(LogLevel.Information))
                {
                    string trapOid = notification.TrapOid.ToString(), held = excluded.ToString();
                    Log.Filtered(logger, trapOid, Target.Name, applied.Name, held);
                }
                return Task.FromResult(false);
            }
        }

        PduType kind = type is SnmpNotifyType.Inform ? PduType.InformRequest : PduType.TrapV2;
        return inner.SendAsync(notification.Kind == kind ? notification : notification with { Kind = kind }, cancellationToken);
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1508, Level = LogLevel.Information, Message = "Notification {TrapOid} not sent to {Target}: filter profile {Profile} does not hold {Object} (RFC 3413 §6)")]
        public static partial void Filtered(ILogger logger, string trapOid, string? target, string profile, string @object);
    }
}
