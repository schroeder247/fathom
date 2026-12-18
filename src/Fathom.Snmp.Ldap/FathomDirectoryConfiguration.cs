// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>Reading the estate from a directory, as one more configuration source.</summary>
public static class LdapConfigurationExtensions
{
    /// <summary>
    /// <b>The estate, from the directory.</b> The OU tree beneath <see cref="LdapDirectoryOptions.BaseDn"/>
    /// becomes the configuration's environments, scopes and devices; attributes become their words; group
    /// membership becomes their watches, policies and labels; USM user entries become the security section;
    /// and a <c>fathomWatchDefinition</c> entry becomes a watch (its selector and rules) and, wherever an entry names it, a variable (its objects and pace).
    /// <para>
    /// <b>Order decides precedence, and this one goes first.</b> A configuration builder lets the later source
    /// win, so
    /// <c>AddFathomDirectory(…).AddYamlFile("fathom.yaml").AddCommandLine(args)</c> reads: the directory is the
    /// base, the file refines it, an argument settles it. That is the layering to want — the estate is the
    /// organisation's and belongs in the directory, while the ask is the monitoring team's and belongs
    /// somewhere reviewable, and putting the file second is what lets it keep the ask.
    /// </para>
    /// <para>
    /// The reverse order is legitimate too and means the reverse thing: with the directory <i>last</i> it
    /// overrides the file, which is what a site wants when the directory is authoritative for everything. The
    /// point is that this is now a choice. It did not used to be — the directory could not express a watch at
    /// all, so no ordering could put the two sources in conflict, and the documentation recommended the order
    /// that is now the wrong default.
    /// </para>
    /// </summary>
    /// <param name="builder">The configuration builder.</param>
    /// <param name="configure">Where the directory is, and what its attributes mean.</param>
    public static IConfigurationBuilder AddFathomDirectory(this IConfigurationBuilder builder, Action<LdapDirectoryOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new LdapDirectoryOptions();
        configure(options);
        return builder.AddFathomDirectory(options);
    }

    /// <summary>
    /// <b>The estate, from a directory described once.</b> The same overload every other directory consumer
    /// has, so one <see cref="LdapDirectoryOptions"/> serves all of them:
    /// <code>
    /// var directory = new LdapDirectoryOptions { Server = "adlds.example", BaseDn = "OU=Fathom,DC=acme,DC=local" };
    /// builder.Configuration.AddFathomDirectory(directory);
    /// builder.Services.AddSnmpDirectoryUsers(directory);
    /// builder.Services.AddSnmpAgent("sim", _ => twin).AddDirectoryVacm(directory);
    /// </code>
    /// </summary>
    /// <remarks>
    /// The estate is a <i>configuration source</i> and is built before the container exists, so the three
    /// cannot share a registration — they share the options object instead. Written out three times, the
    /// server, base DN, bind, TLS and certificate words drift apart, and the one that drifts is the one that
    /// stops reading credentials.
    /// </remarks>
    /// <param name="builder">The configuration builder.</param>
    /// <param name="options">Where the directory is, and what its attributes mean.</param>
    public static IConfigurationBuilder AddFathomDirectory(this IConfigurationBuilder builder, LdapDirectoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        return builder.Add(new FathomDirectorySource(options));
    }
}

/// <summary>The directory as a configuration source.</summary>
/// <param name="options">Where it is, and what its attributes mean.</param>
public sealed class FathomDirectorySource(LdapDirectoryOptions options) : IConfigurationSource
{
    /// <inheritdoc/>
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new FathomDirectoryProvider(options);
}

/// <summary>
/// <b>The configuration a directory information tree describes.</b> One search, and the tree falls out of the
/// distinguished names: the first relative name under the base is an environment, the ones below it are
/// scopes, and an entry that carries an address is a device in the scope its own name puts it in. Nothing
/// maps anything — the directory's containment <i>is</i> Fathom's, which is the whole reason to read one.
/// </summary>
public sealed class FathomDirectoryProvider : ConfigurationProvider, IDisposable
{
    private readonly LdapDirectoryOptions _options;
    private readonly ILogger _logger;
    private ITimer? _refresh;
    private bool _loaded;

    /// <summary>Create the provider.</summary>
    /// <param name="options">Where the directory is, and what its attributes mean.</param>
    public FathomDirectoryProvider(LdapDirectoryOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = (options.Loggers ?? NullLoggerFactory.Instance).CreateLogger("Fathom.Directory");
    }

    /// <inheritdoc/>
    public override void Load()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.Server, nameof(LdapDirectoryOptions.Server));
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.BaseDn, nameof(LdapDirectoryOptions.BaseDn));

        try
        {
            Dictionary<string, string?> read = Render();
            bool changed = _loaded && !Same(Data, read);
            Data = read;
            if (changed) OnReload();
        }
        catch (Exception failure) when (_loaded && failure is not OutOfMemoryException)
        {
            // The estate that is running is the estate that was read: a directory that stops answering does
            // not empty it. The first read is different -- a plan nobody could read is not an empty plan.
            LdapLog.RefreshFailed(_logger, failure, _options.BaseDn);
            return;
        }

        _loaded = true;
        // One shot, re-armed when a read has finished: a directory slower to answer than the period never has two reads
        // running at once, each replacing Data under the other, as a periodic timer's overlapping callbacks did.
        if (_options.Refresh is { } period && _refresh is null)
            _refresh = (_options.Clock ?? TimeProvider.System).CreateTimer(_ => { Load(); _refresh?.Change(period, Timeout.InfiniteTimeSpan); }, null, period, Timeout.InfiniteTimeSpan);
    }

    private static bool Same(IDictionary<string, string?> before, Dictionary<string, string?> after)
        => before.Count == after.Count && after.All(entry => before.TryGetValue(entry.Key, out string? was) && was == entry.Value);

    private Dictionary<string, string?> Render()
    {
        using ILdapDirectory directory = _options.Open();
        IReadOnlyList<LdapEntry> entries = directory.Search(_options.BaseDn, _options.Filter, LdapSearchScope.Subtree, _options.Attributes.Wanted());

        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        LdapAttributeMap map = _options.Attributes;
        string root = _options.Root is { Length: > 0 } ? _options.Root + ":" : string.Empty;
        // Which of Fathom's groups each entry is in, read from the groups themselves -- the half of membership
        // that a directory without the memberOf back-link is the only one to have.
        ILookup<string, string> membership = LdapNames.Membership(entries, map, _options.Groups);

        // Sorted by name, so a device keeps its index across a refresh and an unchanged estate renders
        // identically -- the reload token fires when the directory changed, never because a server reordered.
        var devices = new List<LdapEntry>();
        var containers = new List<LdapEntry>();
        var users = new List<LdapEntry>();
        var watches = new List<LdapEntry>();
        int skippedWatches = 0;
        foreach (LdapEntry entry in entries.OrderBy(e => e.Dn, StringComparer.OrdinalIgnoreCase))
        {
            // A watch is asked about before anything else, because it is not part of the estate at all: it
            // sits wherever the operator put it and its distinguished name says nothing about reach.
            if (map.WatchClass is { Length: > 0 } && entry.Is(map.WatchClass)) watches.Add(entry);
            else if (map.UserClass is { Length: > 0 } && entry.Is(map.UserClass)) users.Add(entry);
            else if (IsDevice(entry, map)) devices.Add(entry);
            else if (map.ContainerClasses.Any(entry.Is)) containers.Add(entry);
        }

        // The ask, where the directory carries it. A definition is named by its own cn and says two things: what to
        // pull (its objects, interval and stagger) and what to react to (its selector and rules). The reaction lands
        // in the configuration's Watches section as a subscription of that name; the pull lands as a variable on each
        // level or device that names the definition, because a pull is said where it happens. A file layered over the
        // directory overrides the subscription by naming the same watch, which is the precedence an operator expects.
        var definitions = new Dictionary<string, LdapEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (LdapEntry watch in watches)
        {
            if (Unnameable([watch.Rdn]) is { } refusedWatch)
            {
                LdapLog.Unnameable(_logger, watch.Dn, refusedWatch);
                skippedWatches++;
                continue;
            }

            definitions[watch.Rdn] = watch;
            string here = $"{root}Watches:{watch.Rdn}";
            if (watch.Value(map.Selector) is { Length: > 0 } selector) data[$"{here}:Where"] = selector;

            // Its rules are its children: containment says which watch a rule belongs to, so nothing has to
            // name anything. Ordered by name for the same reason devices are -- an unchanged directory has to
            // render identically, or the reload token fires because a server answered in a different order.
            int rule = 0;
            foreach (LdapEntry child in entries
                .Where(e => map.RuleClass is { Length: > 0 } && e.Is(map.RuleClass)
                         && e.Dn.EndsWith("," + watch.Dn, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Dn, StringComparer.OrdinalIgnoreCase))
            {
                string at = $"{here}:Rules:{rule++.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                if (child.Value(map.When) is { Length: > 0 } when) data[$"{at}:When"] = when;
                if (child.Value(map.Level) is { Length: > 0 } level) data[$"{at}:Level"] = level;
                if (child.Value(map.Message) is { Length: > 0 } message) data[$"{at}:Message"] = message;
            }
        }

        // What was left out, counted as well as logged: the summary line is the one an operator reads, and
        // "61 devices" while ten were skipped is the wrong fact told confidently.
        int skippedLevels = 0;

        // The levels first: an OU carries the words everything beneath it inherits, and the groups it belongs
        // to assign to everything beneath it, which is the cascade the tree already has. The configuration has two
        // levels -- an environment and its sites -- so only the first two OUs are levels. An OU deeper than a
        // site is folded: its words and assignments are kept here and handed to each device beneath it, so the
        // cascade an operator built in the directory still decides every device's words.
        var folded = new Dictionary<string, LdapEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (LdapEntry container in containers)
        {
            IReadOnlyList<string> path = container.PathUnder(_options.BaseDn);
            if (Unnameable([.. path, container.Rdn]) is { } refusedLevel)
            {
                LdapLog.Unnameable(_logger, container.Dn, refusedLevel);
                skippedLevels++;
                continue;
            }

            if (path.Count >= 2)
            {
                folded[Normal(container.Dn)] = container;
                continue;
            }

            string here = root + Level([.. path, container.Rdn]);
            Words(data, here, container, map, device: false);
            Assignments(data, here, [container], map, _options.Groups, membership, definitions);
        }

        int skipped = 0;
        int rendered = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (LdapEntry device in devices)
        {
            string? address = device.Value(map.Address);
            if (address is not { Length: > 0 })
            {
                LdapLog.NoAddress(_logger, device.Dn, string.Join(", ", map.Address));
                skipped++;
                continue;
            }

            IReadOnlyList<string> where = device.PathUnder(_options.BaseDn);
            if (Unnameable(where) is { } refusedPath)
            {
                LdapLog.Unnameable(_logger, device.Dn, refusedPath);
                skipped++;
                continue;
            }

            string level = root + Level(where);
            // A target is keyed by its name, as a file keys it; two devices of one name at one level would be one.
            string name = device.Value(map.Name) ?? device.Rdn;
            string here = $"{level}:Targets:{name}";
            if (name.Contains(':', StringComparison.Ordinal))
            {
                LdapLog.Unnameable(_logger, device.Dn, name);
                skipped++;
                continue;
            }

            if (!names.Add(here))
            {
                LdapLog.SameName(_logger, device.Dn, name);
                skipped++;
                continue;
            }

            data[$"{here}:Address"] = address;

            // The OUs between the device's site and the device, shallowest first, then the device itself: each
            // writes over the one before, so the nearest word wins exactly as the deeper levels' cascade did.
            List<LdapEntry> between = Between(device, where.Count, folded);
            foreach (LdapEntry ou in between) Words(data, here, ou, map, device: true);
            Words(data, here, device, map, device: true);
            Assignments(data, here, [.. between, device], map, _options.Groups, membership, definitions);
            // Where it sat below its site, kept as a label a policy or a filter can select on: Tag("ou") == "floor2/switches".
            if (where.Count > 2 && !data.ContainsKey($"{here}:Tags:{OuTag}"))
                data[$"{here}:Tags:{OuTag}"] = string.Join('/', where.Skip(2));
            rendered++;
        }

        for (int i = 0; i < users.Count; i++) User(data, $"{root}Security:Users:{i.ToString(System.Globalization.CultureInfo.InvariantCulture)}", users[i], map);
        LdapLog.Read(_logger, _options.BaseDn, rendered, containers.Count - skippedLevels, users.Count, skipped + skippedLevels + skippedWatches);
        return data;
    }

    /// <summary>The tag a device carries naming the OUs between its site and itself: <c>floor2/switches</c>.</summary>
    public const string OuTag = "ou";

    /// <summary>The folded OUs above <paramref name="device"/>, from just under its site down to its parent.</summary>
    private static List<LdapEntry> Between(LdapEntry device, int depth, Dictionary<string, LdapEntry> folded)
    {
        // The device's DN with one more RDN removed per step: its parent, its grandparent, ... down to just
        // under the site (path entries 2 and deeper, of `depth` above the device).
        string[] parts = LdapNames.Split(device.Dn);
        var chain = new List<LdapEntry>();
        for (int up = 1; up <= depth - 2 && up < parts.Length; up++)
            if (folded.TryGetValue(string.Join(',', parts[up..]), out LdapEntry? ou)) chain.Add(ou);

        chain.Reverse();
        return chain;
    }

    // A DN as Split reads it, so the same entry is the same key however a server spaced its commas.
    private static string Normal(string dn) => string.Join(',', LdapNames.Split(dn));

    private static bool IsDevice(LdapEntry entry, LdapAttributeMap map)
        => map.DeviceClasses.Count > 0 ? map.DeviceClasses.Any(entry.Is) : entry.Value(map.Address) is { Length: > 0 };

    /// <summary>
    /// The first name in <paramref name="path"/> that cannot be one configuration key segment, or
    /// <see langword="null"/> when every one of them can.
    /// </summary>
    /// <remarks>
    /// <b>This is a boundary, not a tidiness rule.</b> A level's name is concatenated into an
    /// <see cref="IConfiguration"/> key, where <c>:</c> separates sections — and <c>:</c> is perfectly legal
    /// in an LDAP RDN. So an OU named <c>acme:Scopes:east</c>, sitting as a <i>sibling</i> of <c>acme</c> and
    /// nowhere near its subtree, rendered into <c>Environments:acme:Scopes:east</c> and set the real scope's
    /// community. It did not appear as an extra environment; it merged, invisibly. Anyone who could create an
    /// OU could set any word in the configuration at any level — a community, a v3 user, a target's address — and
    /// creating an OU is delegated far more widely in most directories than changing SNMP credentials is.
    /// <para>
    /// Refused rather than escaped or rewritten: <see cref="IConfiguration"/> has no escape for <c>:</c>, and
    /// substituting a character would only move the collision (a rewritten <c>a:b</c> could land on a real
    /// <c>a_b</c>). A name that cannot be said here is not a name this estate can use, so the entry is left
    /// out and said — the same answer this file already gives a device with no address.
    /// </para>
    /// </remarks>
    private static string? Unnameable(IReadOnlyList<string> path)
    {
        foreach (string name in path)
            if (name.Contains(':', StringComparison.Ordinal))
                return name;

        return null;
    }

    /// <summary>
    /// The configuration path a chain of relative names sits at: the first is an environment, the second its
    /// site. Anything deeper sits in that site -- the directory maps one level of sites -- and is folded onto
    /// its devices instead.
    /// </summary>
    private string Level(IReadOnlyList<string> path)
    {
        if (path.Count == 0) return $"Environments:{LdapNames.RdnValue(_options.BaseDn)}";
        return path.Count == 1 ? $"Environments:{path[0]}" : $"Environments:{path[0]}:Scopes:{path[1]}";
    }

    // The reach words, where the entry carries them. A word an entry does not say is not written, so the level
    // above it keeps speaking -- the cascade is the tree's, and this only puts the words where they were said.
    private static void Words(Dictionary<string, string?> data, string here, LdapEntry entry, LdapAttributeMap map, bool device)
    {
        if (entry.Value(map.Community) is { Length: > 0 } community) data[$"{here}:Community"] = community;
        if (entry.Value(map.Version) is { Length: > 0 } version) data[$"{here}:Version"] = Version(version);
        if (entry.Value(map.User) is { Length: > 0 } user) data[$"{here}:User"] = user;
        if (FathomDuration.Normalized(entry.Value(map.Interval)) is { } interval) data[$"{here}:Interval"] = interval;
        // A level says its wire words outright; a device says them about its own conversation, which is its
        // channel -- the same split the configuration has, because a branch's word about a timeout reached nothing.
        string wire = device ? $"{here}:Channel" : here;
        if (FathomDuration.Normalized(entry.Value(map.Timeout)) is { } timeout) data[$"{wire}:Timeout"] = timeout;
        if (entry.Value(map.Retries) is { Length: > 0 } retries) data[$"{wire}:Retries"] = retries;
    }

    // Labels, pulls and policies: the entries' own attributes, and the groups they belong to. A definition an entry
    // names is pulled there, as a variable carrying the definition's objects and pace. Several entries
    // when OUs below a site fold onto a device: pulls and policies union, and a label the nearer entry states
    // again takes its value -- the entries arrive shallowest first, so the last word is the nearest.
    private static void Assignments(Dictionary<string, string?> data, string here, IReadOnlyList<LdapEntry> entries, LdapAttributeMap map, LdapGroupMap groups, ILookup<string, string> membership, Dictionary<string, LdapEntry> definitions)
    {
        var tags = new List<(string Key, string Value)>();
        var watches = new List<string>();
        var policies = new List<string>();
        foreach (LdapEntry entry in entries)
        {
            watches.AddRange(entry.Values(map.Watches));
            policies.AddRange(entry.Values(map.Policies));
            foreach (string tag in entry.Values(map.Tags)) tags.Add(Label(tag));
            foreach (string group in entry.Values(map.MemberOf).Select(LdapNames.RdnValue).Concat(membership[entry.Dn]).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                switch (groups.Means(group))
                {
                    case ("watch", string watch): watches.Add(watch); break;
                    case ("policy", string policy): policies.Add(policy); break;
                    case ("tag", string label): tags.Add(Label(label)); break;
                    default: break;
                }
            }
        }

        foreach ((string key, string value) in tags) data[$"{here}:Tags:{key}"] = value;
        int index = 0;
        foreach (string name in watches.Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            // A name no definition carries is the object itself -- fathomWatch: system pulls the system group --
            // so an operator can say what to pull without defining it first; one the MIB does not know is refused by name.
            string at = $"{here}:Variables:{index++.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            data[$"{at}:Name"] = name;
            if (!definitions.TryGetValue(name, out LdapEntry? definition))
            {
                data[$"{at}:Objects:0"] = name;
                continue;
            }

            Many(data, $"{at}:Objects", definition.Values(map.Objects));
            if (FathomDuration.Normalized(definition.Value(map.Interval)) is { } every) data[$"{at}:Interval"] = every;
            if (FathomDuration.Normalized(definition.Value(map.Stagger)) is { } stagger) data[$"{at}:Stagger"] = stagger;
        }

        Many(data, $"{here}:Policies", policies);

        static (string, string) Label(string text)
        {
            int equals = text.IndexOf('=', StringComparison.Ordinal);
            return equals < 0 ? (text.Trim(), string.Empty) : (text[..equals].Trim(), text[(equals + 1)..].Trim());
        }
    }

    private static void Many(Dictionary<string, string?> data, string here, IEnumerable<string> values)
    {
        int index = 0;
        foreach (string value in values.Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            data[$"{here}:{index++.ToString(System.Globalization.CultureInfo.InvariantCulture)}"] = value;
    }

    private static void User(Dictionary<string, string?> data, string here, LdapEntry entry, LdapAttributeMap map)
    {
        data[$"{here}:Name"] = entry.Value(map.Name) ?? entry.Rdn;
        if (entry.Value(map.UserAuth) is { Length: > 0 } auth) data[$"{here}:Auth"] = auth;
        if (entry.Value(map.UserAuthKey) is { Length: > 0 } authKey) data[$"{here}:AuthKey"] = authKey;
        else if (entry.Value(map.UserAuthPassword) is { Length: > 0 } authPassword) data[$"{here}:AuthPassword"] = authPassword;
        if (entry.Value(map.UserPriv) is { Length: > 0 } priv) data[$"{here}:Priv"] = priv;
        if (entry.Value(map.UserPrivKey) is { Length: > 0 } privKey) data[$"{here}:PrivKey"] = privKey;
        else if (entry.Value(map.UserPrivPassword) is { Length: > 0 } privPassword) data[$"{here}:PrivPassword"] = privPassword;
    }

    /// <summary>A version as the configuration spells it, however the directory spelled it.</summary>
    private static string Version(string value) => value.Trim().ToUpperInvariant() switch
    {
        "1" or "V1" => "V1",
        "2" or "2C" or "V2" or "V2C" => "V2c",
        "3" or "V3" => "V3",
        _ => value,
    };

    /// <inheritdoc/>
    public void Dispose()
    {
        _refresh?.Dispose();
        _refresh = null;
    }
}

/// <summary>What the directory source says it did.</summary>
// 17xx is this assembly's block. 1500-1502 collided with Fathom.Snmp.Core's notification and receiver ids
// (1501 InformUnacknowledged, 1502 NotificationUndecodable): an operator filtering on an id got two
// unrelated events, and the uniqueness rule could not see it because it reflects over one assembly.
internal static partial class LdapLog
{
    [LoggerMessage(EventId = 1700, Level = LogLevel.Information,
        Message = "{BaseDn}: {Devices} device(s), {Levels} level(s), {Users} user(s); {Skipped} entry(ies) left out")]
    public static partial void Read(ILogger logger, string baseDn, int devices, int levels, int users, int skipped);

    [LoggerMessage(EventId = 1701, Level = LogLevel.Warning, Message = "{Dn} carries none of {Attributes}, so it is no device; it is left out")]
    public static partial void NoAddress(ILogger logger, string dn, string attributes);

    [LoggerMessage(EventId = 1702, Level = LogLevel.Error, Message = "{BaseDn} could not be read again; the estate stands as it was")]
    public static partial void RefreshFailed(ILogger logger, Exception exception, string baseDn);

    [LoggerMessage(EventId = 1703, Level = LogLevel.Warning,
        Message = "{Dn}: '{Name}' cannot be a level's name because it contains ':', which separates configuration keys; the entry and everything under it is left out")]
    public static partial void Unnameable(ILogger logger, string dn, string name);

    [LoggerMessage(EventId = 1704, Level = LogLevel.Warning,
        Message = "{Dn}: a device named '{Name}' is already at this level; a target is keyed by its name, so this one is left out")]
    public static partial void SameName(ILogger logger, string dn, string name);
}
