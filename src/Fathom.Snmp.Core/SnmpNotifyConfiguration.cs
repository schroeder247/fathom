// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using System.Collections.Immutable;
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
/// <see cref="Senders(ISnmpNotificationSenderFactory, IEnumerable{SnmpTarget}, ILogger?)"/> is the notification originator: one sender per target a notify entry selects, sending as the entry
/// says and through the target's filter. <see cref="ToVarbinds(IEnumerable{SnmpTarget})"/> is the same configuration served as SNMP-TARGET-MIB and
/// SNMP-NOTIFICATION-MIB rows, read-only, so a manager can read what the agent will send where. <see cref="ServeOn"/>
/// serves them writable instead: the configuration then <i>is</i> the rows the agent holds, and a manager's SET of
/// any of the five tables changes who the next notification goes to, how, and through which filter.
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
    private SnmpTwin? _served;
    private FrozenDictionary<string, SnmpTarget> _known = FrozenDictionary<string, SnmpTarget>.Empty;
    private IUsmUserStore? _users;

    /// <summary>An empty configuration: no entry selects any target until one is added.</summary>
    public SnmpNotifyConfiguration() => _resolved = new(() =>
        _profiles.ToFrozenDictionary(profile => profile.Key, profile => profile.Value.Resolve(_resolveSubtree), StringComparer.Ordinal));

    /// <summary>The <c>snmpNotifyTable</c>, by <c>snmpNotifyName</c>; once served, its active rows as the agent holds them.</summary>
    public IReadOnlyDictionary<string, SnmpNotifyEntry> Entries => _served is { } twin ? ServedEntries(twin) : _notify;

    /// <summary>The filter profiles (<c>snmpNotifyFilterTable</c>), by <c>snmpNotifyFilterProfileName</c>; once served, as the agent holds them.</summary>
    public IReadOnlyDictionary<string, VacmView> Profiles => _served is { } twin ? ServedProfiles(twin) : _profiles;

    /// <summary>Which target is filtered by which profile (<c>snmpNotifyFilterProfileTable</c>), by target name; once served, as the agent holds it.</summary>
    public IReadOnlyDictionary<string, string> Filters => _served is { } twin ? ServedFilters(twin) : _filters;

    /// <summary>
    /// Once served (<see cref="ServeOn"/>), the targets the agent's active <c>snmpTargetAddrTable</c> rows describe, each with
    /// its <c>snmpTargetParamsTable</c> row; empty until then, when targets are handed to each call instead.
    /// </summary>
    /// <remarks>
    /// A row names a target given to <see cref="ServeOn"/> by its <c>snmpTargetAddrName</c>, and the target then keeps
    /// everything the tables do not carry (its resilience words, its tag values); what the row says — address, timeout,
    /// retries, tags, version, security name and level — it takes from the row. The secrets are never in a row: a v1 or
    /// v2c security name that names a given target takes that target's community, and any other is itself the community
    /// (as an <c>snmpCommunityTable</c> row mapping a community to the same name would, RFC 3584 §5.2); a v3 security
    /// name is a user of a given target, or of the user store <see cref="ServeOn"/> was handed, held to the row's level.
    /// A row whose address is not UDP over IPv4 or IPv6, whose parameters are not an active row, or whose user is not
    /// known or not provisioned for its level, names no target and is passed over.
    /// </remarks>
    public IReadOnlyList<SnmpTarget> Targets => _served is { } twin ? ServedTargets(twin) : [];

    /// <summary>Whether the configuration is serving, and so can no longer change in code.</summary>
    public bool IsReadOnly => _resolved.IsValueCreated || _served is not null;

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
        (IReadOnlyDictionary<string, SnmpNotifyEntry> entries, IReadOnlyDictionary<string, string> filters, IReadOnlyDictionary<string, ResolvedView> views) = Snapshot();
        return new SnmpNotificationSenderCollection(Selected(entries, targets)
            .Select(selected => new SnmpNotifySender(
                factory.Create(selected.Target),
                selected.Type,
                filters.TryGetValue(selected.Target.Name ?? string.Empty, out string? profile) ? (profile, views.GetValueOrDefault(profile) ?? Nothing) : null,
                log)));
    }

    /// <summary>
    /// <b>The notification originator over the tables the agent holds</b> (<see cref="ServeOn"/>): <see cref="Senders(ISnmpNotificationSenderFactory, IEnumerable{SnmpTarget}, ILogger?)"/>
    /// to the <see cref="Targets"/> the rows describe, read as they stand at the call — so ask for the senders per notification,
    /// and each goes where the tables said when it was raised.
    /// </summary>
    /// <param name="factory">Makes each target's sender.</param>
    /// <param name="logger">Where a notification a filter holds back is said.</param>
    /// <exception cref="InvalidOperationException">The configuration is not served.</exception>
    public SnmpNotificationSenderCollection Senders(ISnmpNotificationSenderFactory factory, ILogger? logger = null)
    {
        if (_served is null) throw new InvalidOperationException("this notification configuration is not served: hand the targets to Senders, or ServeOn an agent first");
        return Senders(factory, Targets, logger);
    }

    /// <summary>A profile with no families: RFC 3413 §6's filter that holds every notification back, as an empty view contains nothing.</summary>
    private static readonly ResolvedView Nothing = new([], []);

    /// <summary>The entries, the filters and each profile resolved, as configured or as the agent now holds them.</summary>
    private (IReadOnlyDictionary<string, SnmpNotifyEntry> Entries, IReadOnlyDictionary<string, string> Filters, IReadOnlyDictionary<string, ResolvedView> Views) Snapshot()
        => _served is { } twin
            ? (ServedEntries(twin), ServedFilters(twin), ServedProfiles(twin).ToDictionary(profile => profile.Key, profile => profile.Value.Resolve(Oid.Parse), StringComparer.Ordinal))
            : (_notify, _filters, _resolved.Value);

    /// <summary>Each target an entry selects, once per type.</summary>
    private static IEnumerable<(SnmpTarget Target, SnmpNotifyType Type)> Selected(IReadOnlyDictionary<string, SnmpNotifyEntry> entries, IEnumerable<SnmpTarget> targets)
        => targets
            .SelectMany(target => entries.Values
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
    /// <param name="targets">The targets, as <see cref="Senders(ISnmpNotificationSenderFactory, IEnumerable{SnmpTarget}, ILogger?)"/> takes them.</param>
    public IEnumerable<Varbind> ToVarbinds(IEnumerable<SnmpTarget> targets) => ToVarbinds(targets, SnmpStorageType.ReadOnly);

    /// <summary>This configuration and <paramref name="targets"/> as an agent serves them, as <see cref="ToVarbinds(IEnumerable{SnmpTarget})"/> does, each row of <paramref name="storage"/>.</summary>
    /// <param name="targets">The targets, as <see cref="Senders(ISnmpNotificationSenderFactory, IEnumerable{SnmpTarget}, ILogger?)"/> takes them.</param>
    /// <param name="storage">The rows' storage type: <see cref="SnmpStorageType.ReadOnly"/> keeps a manager from changing them.</param>
    public IEnumerable<Varbind> ToVarbinds(IEnumerable<SnmpTarget> targets, SnmpStorageType storage)
    {
        ArgumentNullException.ThrowIfNull(targets);
        MakeReadOnly();
        (IReadOnlyDictionary<string, SnmpNotifyEntry> entries, IReadOnlyDictionary<string, string> filters, IReadOnlyDictionary<string, ResolvedView> views) = Snapshot();
        var bindings = new List<Varbind>();
        foreach (SnmpTarget target in targets)
        {
            if (string.IsNullOrEmpty(target.Name) || !target.TryGetResolvedEndPoint(out IPEndPoint? endPoint)) continue;
            Oid row = Implied(target.Name);
            (Oid domain, byte[] address) = Address(endPoint);
            Row(bindings, TargetObjects.AddrEntry, row, storage,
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
            Row(bindings, TargetObjects.ParamsEntry, row, storage,
                (2, SnmpValue.Integer(mp)), (3, SnmpValue.Integer(model)), (4, SnmpValue.OctetString(name)), (5, SnmpValue.Integer(level)));
            if (filters.TryGetValue(target.Name, out string? profile))
                Row(bindings, TargetObjects.FilterProfileEntry, row, storage, 1, (1, SnmpValue.OctetString(profile)));
        }

        foreach ((string name, SnmpNotifyEntry entry) in entries)
            Row(bindings, TargetObjects.NotifyEntry, Implied(name), storage, (2, SnmpValue.OctetString(entry.Tag)), (3, SnmpValue.Integer((int)entry.Type)));

        foreach ((string profile, ResolvedView resolved) in views)
        {
            foreach ((Oid subtree, bool included, byte[] mask) in resolved.Families)
            {
                Oid row = MibValues.JoinIndex([SnmpValue.OctetString(profile), SnmpValue.ObjectIdentifier(subtree)], implied: true);
                Row(bindings, TargetObjects.FilterEntry, row, storage, (2, SnmpValue.OctetString(mask)), (3, SnmpValue.Integer(included ? 1 : 2)));
            }
        }

        bindings.Sort((a, b) => a.Oid.CompareTo(b.Oid));
        return bindings;
    }

    /// <summary>
    /// <b>Serve this configuration from <paramref name="agent"/>, writable</b> (RFC 3413 §4, §6): it and <paramref name="targets"/>
    /// become the agent's SNMP-TARGET-MIB and SNMP-NOTIFICATION-MIB rows, as <see cref="ToVarbinds(IEnumerable{SnmpTarget}, SnmpStorageType)"/>
    /// gives them, with <c>snmpTargetSpinLock</c> for managers that take it; and from then on the configuration reads those
    /// rows. A manager with write access adds a destination with a <c>createAndGo</c> address and parameters row tagged
    /// for an entry, moves one by writing its address, makes traps informs by writing <c>snmpNotifyType</c>, filters a
    /// target by giving its parameters a profile — and the next <see cref="Senders(ISnmpNotificationSenderFactory, ILogger?)"/>
    /// sends as the tables then say.
    /// </summary>
    /// <param name="agent">The agent that serves the tables, and whose SETs change them.</param>
    /// <param name="targets">The targets to serve to begin with; they also hold the secrets a row cannot carry (see <see cref="Targets"/>).</param>
    /// <param name="storage">The storage type the configuration's own rows are served with: <see cref="SnmpStorageType.NonVolatile"/> lets a manager change and destroy them, <see cref="SnmpStorageType.Permanent"/> only change them.</param>
    /// <param name="users">The USM users a v3 row a manager made may name, beyond those of <paramref name="targets"/>.</param>
    /// <returns>This configuration, served.</returns>
    /// <exception cref="InvalidOperationException">The configuration is already served, or a target is filtered by a profile no <see cref="AddFilter"/> defines.</exception>
    public SnmpNotifyConfiguration ServeOn(SnmpAgent agent, IEnumerable<SnmpTarget> targets, SnmpStorageType storage = SnmpStorageType.NonVolatile, IUsmUserStore? users = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(targets);
        if (_served is not null) throw new InvalidOperationException("this notification configuration is already served");
        SnmpTarget[] given = [.. targets];
        SnmpTwin twin = agent.Twin;
        SnmpServedTables.Write(twin, ToVarbinds(given, storage));
        if (!twin.TryGet(TargetObjects.SpinLock, out _)) SnmpServedTables.Write(twin, [new Varbind(TargetObjects.SpinLock, SnmpValue.Integer(0))]);
        _known = given.Where(target => !string.IsNullOrEmpty(target.Name)).DistinctBy(target => target.Name, StringComparer.Ordinal)
            .ToFrozenDictionary(target => target.Name, StringComparer.Ordinal);
        _users = users;
        _served = twin;
        return this;
    }

    // ---- the tables as the agent holds them: each the inverse of what ToVarbinds serves ----

    private static Dictionary<string, SnmpNotifyEntry> ServedEntries(SnmpTwin twin)
    {
        var entries = new Dictionary<string, SnmpNotifyEntry>(StringComparer.Ordinal);
        foreach ((Oid index, IReadOnlyDictionary<uint, SnmpValue> row) in SnmpServedTables.ActiveRows(twin, TargetObjects.NotifyEntry, 5))
        {
            if (SnmpServedTables.Name(index) is not { } name) continue;
            long type = SnmpServedTables.Number(row, 3, (long)SnmpNotifyType.Trap);
            entries[name] = new SnmpNotifyEntry(SnmpServedTables.Text(row, 2), type is (long)SnmpNotifyType.Inform ? SnmpNotifyType.Inform : SnmpNotifyType.Trap);
        }

        return entries;
    }

    private static Dictionary<string, VacmView> ServedProfiles(SnmpTwin twin)
    {
        var profiles = new Dictionary<string, VacmView>(StringComparer.Ordinal);
        foreach ((Oid index, IReadOnlyDictionary<uint, SnmpValue> row) in SnmpServedTables.ActiveRows(twin, TargetObjects.FilterEntry, 5))
        {
            if (MibValues.SplitIndex(index, [SmiType.OctetString, SmiType.ObjectIdentifier], implied: true) is not [{ } name, { } subtree]) continue;
            string profile = System.Text.Encoding.UTF8.GetString(name.AsBytes());
            if (!profiles.TryGetValue(profile, out VacmView? view)) profiles[profile] = view = new VacmView();
            byte[] mask = row.TryGetValue(2, out SnmpValue held) && held.Type is SmiType.OctetString ? held.AsBytes().ToArray() : [];
            if (SnmpServedTables.Number(row, 3, 1) == 2) view.Exclude((Oid)subtree, mask);
            else view.Include((Oid)subtree, mask);
        }

        return profiles;
    }

    /// <summary>Which target each profile filters: a profile row is keyed by the parameters a target's address row names (RFC 3413 §4.1.3).</summary>
    private static Dictionary<string, string> ServedFilters(SnmpTwin twin)
    {
        Dictionary<string, string> byParams = ActiveByName(twin, TargetObjects.FilterProfileEntry, 3)
            .ToDictionary(row => row.Name, row => SnmpServedTables.Text(row.Columns, 1), StringComparer.Ordinal);
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string target, IReadOnlyDictionary<uint, SnmpValue> row) in ActiveByName(twin, TargetObjects.AddrEntry, 9))
            if (byParams.TryGetValue(SnmpServedTables.Text(row, 7), out string? profile) && profile.Length > 0)
                filters[target] = profile;
        return filters;
    }

    private List<SnmpTarget> ServedTargets(SnmpTwin twin)
    {
        Dictionary<string, IReadOnlyDictionary<uint, SnmpValue>> parameters = ActiveByName(twin, TargetObjects.ParamsEntry, 7)
            .ToDictionary(row => row.Name, row => row.Columns, StringComparer.Ordinal);
        var targets = new List<SnmpTarget>();
        foreach ((string name, IReadOnlyDictionary<uint, SnmpValue> addr) in ActiveByName(twin, TargetObjects.AddrEntry, 9))
        {
            if (EndPointOf(addr) is not { } endPoint
                || !parameters.TryGetValue(SnmpServedTables.Text(addr, 7), out IReadOnlyDictionary<uint, SnmpValue>? security))
                continue;
            SnmpTarget? known = _known.GetValueOrDefault(name);
            SnmpTarget target = (known ?? new SnmpTarget { EndPoint = endPoint }) with
            {
                Name = name,
                Timeout = TimeSpan.FromMilliseconds(SnmpServedTables.Number(addr, 4, 1500) * 10),
                Retries = (int)SnmpServedTables.Number(addr, 5, 3),
                Tags = SnmpServedTables.Text(addr, 6).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Distinct(StringComparer.Ordinal)
                    .ToImmutableDictionary(tag => tag, tag => known?.Tags.GetValueOrDefault(tag) ?? string.Empty, StringComparer.Ordinal),
            };
            if (known is null || !known.TryGetResolvedEndPoint(out IPEndPoint? kept) || !kept.Equals(endPoint))
                target = target with { EndPoint = endPoint, Resolved = null };
            if (Secured(target, security) is { } secured) targets.Add(secured);
        }

        return targets;
    }

    /// <summary>The target with the version and the credentials its parameters row names, or <see langword="null"/> when they name none this side holds.</summary>
    private SnmpTarget? Secured(SnmpTarget target, IReadOnlyDictionary<uint, SnmpValue> security)
    {
        string securityName = SnmpServedTables.Text(security, 4);
        long level = SnmpServedTables.Number(security, 5, 1);
        switch (SnmpServedTables.Number(security, 2, -1))
        {
            case 0 or 1 when securityName.Length > 0:
                ProtectedSecret community = _known.GetValueOrDefault(securityName) is { Version: not SnmpVersion.V3 } named ? named.Community : securityName;
                return target with { Version = SnmpServedTables.Number(security, 2, -1) == 0 ? SnmpVersion.V1 : SnmpVersion.V2c, Community = community, User = null };
            case 3:
                UsmUser? user = _known.Values.Select(known => known.User).FirstOrDefault(held => held?.UserName == securityName)
                    ?? _users?.GetUsers().GetValueOrDefault(securityName);
                if (user is null || Level(user) < level) return null;
                user = level switch
                {
                    1 => user with { Auth = AuthProtocol.None, Priv = PrivProtocol.None },
                    2 => user with { Priv = PrivProtocol.None },
                    _ => user,
                };
                return target with { Version = SnmpVersion.V3, User = user };
            default:
                return null;
        }
    }

    /// <summary>A table's active rows that are indexed by an <c>IMPLIED</c> name, by that name.</summary>
    private static IEnumerable<(string Name, IReadOnlyDictionary<uint, SnmpValue> Columns)> ActiveByName(SnmpTwin twin, Oid entry, uint status)
        => SnmpServedTables.ActiveRows(twin, entry, status)
            .Select(row => (Name: SnmpServedTables.Name(row.Index), row.Columns))
            .Where(row => row.Name is not null)
            .Select(row => (row.Name!, row.Columns));

    /// <summary>An address row's <c>TDomain</c> and <c>TAddress</c> as an endpoint: UDP over IPv4 (RFC 3417, RFC 3419) or IPv6 (RFC 3419).</summary>
    private static IPEndPoint? EndPointOf(IReadOnlyDictionary<uint, SnmpValue> addr)
    {
        if (!addr.TryGetValue(2, out SnmpValue domain) || domain.Type is not SmiType.ObjectIdentifier
            || !addr.TryGetValue(3, out SnmpValue address) || address.Type is not SmiType.OctetString)
            return null;
        ReadOnlySpan<byte> octets = address.AsBytes();
        Oid kind = (Oid)domain;
        if (kind == TargetObjects.UdpIpv6Zone && octets.Length == 22)
            return new IPEndPoint(new IPAddress(octets[..16], System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(octets[16..])),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(octets[20..]));
        if (kind == TargetObjects.UdpIpv4Zone && octets.Length == 10 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(octets[4..]) == 0)
            return new IPEndPoint(new IPAddress(octets[..4]), System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(octets[8..]));
        int length = kind == TargetObjects.UdpDomain || kind == TargetObjects.UdpIpv4Domain ? 6 : kind == TargetObjects.UdpIpv6Domain ? 18 : -1;
        return octets.Length == length
            ? new IPEndPoint(new IPAddress(octets[..^2]), (octets[^2] << 8) | octets[^1])
            : null;
    }

    private static void Row(List<Varbind> bindings, Oid entry, Oid row, SnmpStorageType storage, params (uint Column, SnmpValue Value)[] columns)
        => Row(bindings, entry, row, storage, (int)columns[^1].Column, columns);

    /// <summary>The row's columns, then its storage type and row status (<c>active</c>) as the two after the last.</summary>
    private static void Row(List<Varbind> bindings, Oid entry, Oid row, SnmpStorageType storage, int last, params (uint Column, SnmpValue Value)[] columns)
    {
        foreach ((uint column, SnmpValue value) in columns)
            bindings.Add(new Varbind(entry.Append(column).Concat(row), value));
        bindings.Add(new Varbind(entry.Append((uint)last + 1).Concat(row), SnmpValue.Integer((int)storage)));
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
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0)
            return (TargetObjects.UdpIpv6Zone, [.. new SnmpInetAddress(ip).Octets, (byte)(endPoint.Port >> 8), (byte)endPoint.Port]);
        byte[] address = [.. ip.GetAddressBytes(), (byte)(endPoint.Port >> 8), (byte)endPoint.Port];
        return (ip.AddressFamily is AddressFamily.InterNetwork ? TargetObjects.UdpDomain : TargetObjects.UdpIpv6Domain, address);
    }

    private static class TargetObjects
    {
        public static readonly Oid SpinLock = Oid.Parse("1.3.6.1.6.3.12.1.1.0");
        public static readonly Oid AddrEntry = Oid.Parse("1.3.6.1.6.3.12.1.2.1");
        public static readonly Oid ParamsEntry = Oid.Parse("1.3.6.1.6.3.12.1.3.1");
        public static readonly Oid NotifyEntry = Oid.Parse("1.3.6.1.6.3.13.1.1.1");
        public static readonly Oid FilterProfileEntry = Oid.Parse("1.3.6.1.6.3.13.1.2.1");
        public static readonly Oid FilterEntry = Oid.Parse("1.3.6.1.6.3.13.1.3.1");
        public static readonly Oid UdpDomain = Oid.Parse("1.3.6.1.6.1.1");
        public static readonly Oid UdpIpv4Domain = Oid.Parse("1.3.6.1.2.1.100.1.1");
        public static readonly Oid UdpIpv4Zone = Oid.Parse("1.3.6.1.2.1.100.1.3");
        public static readonly Oid UdpIpv6Zone = Oid.Parse("1.3.6.1.2.1.100.1.4");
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
