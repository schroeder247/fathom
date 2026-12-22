// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.FileProviders;

namespace Fathom;

/// <summary>One key of the configuration in force: its value, and the source that supplied it.</summary>
/// <param name="Key">The key, relative to the <c>Fathom</c> section, sections joined by <c>:</c>.</param>
/// <param name="Value">The value in force; a secret as the host's redactor renders it, <c>***</c> by default.</param>
/// <param name="Source">
/// Who said it: <c>file &lt;path&gt;</c>, <c>environment variables</c>, <c>command line</c>, <c>memory</c>,
/// <c>set in place</c> (a write to the running context — <c>Set-FathomContext</c>, <c>context.Set</c>),
/// <c>code</c> (the graph, dictionary or hashtable the context was made from), or <c>default</c> (nobody said it;
/// the graph holds it).
/// </param>
public sealed record FathomEffectiveValue(string Key, string? Value, string Source);

/// <summary>One of a target's settled words, and the level of the tree — or the policy — that settled it.</summary>
/// <param name="Setting">The word: <c>Timeout</c>, <c>Community</c>, <c>Tags:role</c>, <c>Watches:system</c>, <c>Policies:lldp</c>.</param>
/// <param name="Value">What it settled to; a secret as the host's redactor renders it.</param>
/// <param name="Origin">
/// Where it came from: <c>default</c>, <c>environment &lt;name&gt;</c>, <c>scope &lt;path&gt;</c>, <c>target row</c>,
/// <c>discovery &lt;service&gt;</c> (a target a <c>Discover</c> found, and the words its block gives), or
/// <c>policy &lt;name&gt;</c>; for a watch or a policy, why it is in force there.
/// </param>
public sealed record FathomEffectiveSetting(string Setting, string? Value, string Origin);

public sealed partial class FathomContext
{
    // The root a context was made from when it held a Fathom section: its providers name a key's source.
    private IConfigurationRoot? _origin;

    // The sections parts beyond the core claimed in this context's services: a write is validated with them in force.
    private string[] _claimed = [];

    /// <summary>
    /// <b>The configuration in force, every key with the source that supplied it.</b> The keys the providers
    /// hold — a file, environment variables over it, a write made in place over both — each named by the provider
    /// that wins it (the last to hold it, the framework's own precedence), and beside them every value the bound
    /// graph holds that nobody said, named <c>default</c>. A secret, by its <c>[Secret]</c> classification, is
    /// rendered by the host's redactor and never leaves as itself.
    /// </summary>
    /// <remarks>
    /// The providers' own enumeration, not a re-reading of the files: <see cref="IConfigurationProvider.TryGet"/>
    /// in reverse order is how <see cref="ConfigurationRoot"/> itself resolves a key, and how
    /// <see cref="ConfigurationRootExtensions.GetDebugView(IConfigurationRoot)"/> attributes one. The debug view
    /// itself is a text rendering of one root; this descends through the context's base layer into the root a file
    /// and the environment were built into, which the view cannot see.
    /// </remarks>
    public IReadOnlyList<FathomEffectiveValue> GetEffectiveConfiguration()
    {
        Microsoft.Extensions.Compliance.Redaction.Redactor? redactor = Redactor;
        var values = new SortedDictionary<string, FathomEffectiveValue>(StringComparer.OrdinalIgnoreCase);

        foreach ((string key, string? value) in _configuration.AsEnumerable(makePathsRelative: true))
        {
            if (value is null) continue;
            values[key] = new FathomEffectiveValue(key, Shown(key, value, redactor), SourceOf(key));
        }

        // What the graph holds that no provider said: the defaults the options types carry.
        foreach ((string key, string? value) in Flatten(FathomConfiguration.ToDictionary(Configuration), null))
            if (value is not null && !values.ContainsKey(key))
                values[key] = new FathomEffectiveValue(key, Shown(key, value, redactor), "default");

        return [.. values.Values];
    }

    /// <summary>
    /// <b>The configuration to save into the file it follows</b>: what that file says, with the keys written in place over
    /// it, and nothing another source supplies. A context laid over a file by environment variables, a credentials directory
    /// or an <c>X.Production.yaml</c> has those keys in force and not in its file, most often because they are secrets that
    /// were to be kept out of it (beta PSX-003). A context that follows nothing is its own source, and saves whole.
    /// </summary>
    /// <param name="elsewhere">
    /// The keys in force that are left out because another source supplies them, each with that source and its value, a
    /// secret as the host's redactor renders it. A key the file says too, and another source wins, is not among them: the
    /// file keeps its own.
    /// </param>
    /// <returns>The configuration, its secrets withheld from a view as <see cref="Options"/> withholds them and carried by <see cref="FathomConfiguration.ToDictionary"/>.</returns>
    public FathomConfiguration GetConfigurationToSave(out IReadOnlyList<FathomEffectiveValue> elsewhere)
    {
        elsewhere = [];
        if (_origin is not { } origin || Followed(origin) is not { } file) return Options;

        IConfigurationProvider[] over = [.. origin.Providers.SkipWhile(provider => !ReferenceEquals(provider, file)).Skip(1)];
        IConfigurationProvider[] beneath = [.. origin.Providers.TakeWhile(provider => !ReferenceEquals(provider, file))];
        var saved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var left = new List<FathomEffectiveValue>();
        foreach ((string key, string? value) in _configuration.AsEnumerable(makePathsRelative: true))
        {
            if (value is null) continue;
            string full = ConfigurationPath.Combine(FathomConfiguration.Section, key);
            string? said = null;
            bool layered = over.LastOrDefault(provider => provider.TryGet(full, out said)) is not null;
            bool own = file.TryGet(full, out string? here);
            if (!layered && !own) layered = beneath.LastOrDefault(provider => provider.TryGet(full, out said)) is not null;

            // Written in place, and not merely copied: a list is written whole, what another source says in it included.
            if (_writable.TryGet(key, out string? written) && !(layered && string.Equals(written, said, StringComparison.Ordinal))) saved[key] = written;
            else if (own) saved[key] = here;
            else if (layered) left.Add(new FathomEffectiveValue(key, Shown(key, value, Redactor), SourceOf(key) is var source && source != "set in place" ? source : BaseSourceOf(key)));
            else saved[key] = value;
        }

        elsewhere = left;
        // Bound and not validated: without what the other sources supply it may not stand alone, and is not meant to.
        var configuration = new FathomConfiguration();
        FathomConfigurationKeys.Bind(FathomClaimedSection.Unclaimed(new ConfigurationBuilder().AddInMemoryCollection(saved).Build(), _claimed), configuration);
        return FathomConfiguration.ToRedactedView(configuration, Redactor);

        // The file a person named: the first of the files, the later ones being laid over it; else the first source to say anything.
        static IConfigurationProvider? Followed(IConfigurationRoot origin)
            => origin.Providers.OfType<FileConfigurationProvider>().FirstOrDefault()
                ?? origin.Providers.FirstOrDefault(provider => provider.GetChildKeys([], FathomConfiguration.Section).Any());
    }

    /// <summary>
    /// <b>One target's settled words, each with where it came from in the cascade</b> — the default, an environment,
    /// a scope, the target's own row, or a policy — exactly as composition settled them: the reach words carry their
    /// origins through the cascade, a policy says which words it set, and a watch says why it is in force.
    /// </summary>
    /// <param name="target">The target's name (<c>core-1</c>, or a discovered target's address) or its path (<c>lab/dc-a/core-1</c>).</param>
    /// <exception cref="KeyNotFoundException">No target the configuration declares or discovery found has that name; the message lists the ones there are.</exception>
    public IReadOnlyList<FathomEffectiveSetting> GetEffectiveSettings(string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        // The running tree's own discovery answers, so a target a sweep, a service or an exploration found is settled too.
        IReadOnlyList<(string Path, FathomSettlement.SnmpSettled Settled)> all = FathomSettlement.Settled(Configuration, Mib, Secrets, Environments.Discovered);
        (string path, FathomSettlement.SnmpSettled settled) = all.FirstOrDefault(one => string.Equals(one.Path, target, StringComparison.OrdinalIgnoreCase));
        if (settled is null)
        {
            // By name, a name one target has: one several share says none of them (beta CFG-005), so it is refused with their paths.
            (string Path, FathomSettlement.SnmpSettled Settled)[] named =
                [.. all.Where(one => string.Equals(one.Settled.Shaped.Target.Name, target, StringComparison.OrdinalIgnoreCase))];
            if (named.Length > 1)
                throw new KeyNotFoundException($"'{target}' names {named.Length} targets, at {string.Join(", ", named.Select(one => one.Path))}; ask for one by its path");
            if (named.Length == 1) (path, settled) = named[0];
        }
        if (settled is null)
            throw new KeyNotFoundException(all.Count == 0
                ? $"no target named '{target}': the configuration declares none"
                : $"no target named '{target}'; there are {string.Join(", ", all.Select(one => one.Path))}");

        Microsoft.Extensions.Compliance.Redaction.Redactor? redactor = Redactor;
        Snmp.SnmpTarget settledTarget = settled.Shaped.Target;
        FathomTargetResilience words = settled.Shaped.Resilience;
        IReadOnlyDictionary<string, string> reach = settled.Reach.Origins;
        IReadOnlyDictionary<string, string> enforced = settled.Shaped.SetBy;
        // A discovered target's row is its Discover block: what the row says, the discovery said.
        string row = settled.Discovery is { } service ? $"discovery {service}" : SnmpReach.Row;
        string Origin(string word) => enforced.GetValueOrDefault(word) ?? (reach.GetValueOrDefault(word) is { } said ? (said == SnmpReach.Row ? row : said) : "default");
        static string? Text(object? value) => value switch
        {
            null => null,
            TimeSpan span => span.ToString("c", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };

        List<FathomEffectiveSetting> settings =
        [
            new("Path", path, "the tree"),
            new("Address", settledTarget.EndPoint.ToString(), row),
            // A user makes a target v3 whatever Version says, so v3 by a user is said by whoever gave the user (beta CFG-009).
            new(nameof(Snmp.SnmpTarget.Version), settledTarget.Version.ToString(),
                settledTarget.User is not null && Origin(nameof(Snmp.SnmpTarget.Version)) == "default" ? Origin(nameof(Snmp.SnmpTarget.User)) : Origin(nameof(Snmp.SnmpTarget.Version))),
            new(nameof(Snmp.SnmpTarget.Community), settledTarget.User is null ? "***" : null,
                settledTarget.User is null ? Origin(nameof(Snmp.SnmpTarget.Community)) : $"not used: v3 as {settledTarget.User.UserName} ({Origin(nameof(Snmp.SnmpTarget.User))})"),
            new(nameof(Snmp.SnmpTarget.User), settledTarget.User?.UserName, Origin(nameof(Snmp.SnmpTarget.User))),
            new(nameof(Snmp.SnmpTarget.Timeout), Text(settledTarget.Timeout), Origin(nameof(Snmp.SnmpTarget.Timeout))),
            new(nameof(Snmp.SnmpTarget.Retries), Text(settledTarget.Retries), Origin(nameof(Snmp.SnmpTarget.Retries))),
            new(nameof(Snmp.SnmpTarget.MaxRepetitions), Text(settledTarget.MaxRepetitions), Origin(nameof(Snmp.SnmpTarget.MaxRepetitions))),
            new(nameof(FathomTargetResilience.Deadline), Text(words.Deadline), Origin(nameof(FathomTargetResilience.Deadline))),
            new(nameof(FathomTargetResilience.InFlight), Text(words.InFlight), Origin(nameof(FathomTargetResilience.InFlight))),
            new(nameof(FathomTargetResilience.Rate), Text(words.Rate), Origin(nameof(FathomTargetResilience.Rate))),
            new(nameof(FathomTargetResilience.Breaker), words.Breaker is { } breaker
                ? $"{Text(breaker.FailureRatio)} of at least {breaker.MinimumThroughput} in {Text(breaker.SamplingDuration)}, open {Text(breaker.BreakDuration)}"
                : null, Origin(nameof(FathomTargetResilience.Breaker))),
            new("Resilience", words.Pipelines.IsEmpty ? null : string.Join(", ", words.Pipelines), Origin("Resilience")),
        ];

        // The cadence: the policy's when one enforces it, else the nearest level that says it -- the default for a
        // variable that names none of its own (a variable's own interval wins over the tree's, as config-file.md says).
        foreach ((string word, Func<FathomSettlement.Level, TimeSpan?> said, TimeSpan? policy) in
            (ReadOnlySpan<(string, Func<FathomSettlement.Level, TimeSpan?>, TimeSpan?)>)[
                (nameof(FathomPollOverrides.Interval), static level => level.Interval, settled.Shaped.Cadence?.Interval),
                (nameof(FathomPollOverrides.Stagger), static level => level.Stagger, settled.Shaped.Cadence?.Stagger)])
        {
            FathomSettlement.Level? nearest = settled.Levels.LastOrDefault(level => said(level) is not null) is { Origin: not null } found ? found : null;
            settings.Add(policy is { } enforcedCadence
                ? new(word, Text(enforcedCadence), enforced.GetValueOrDefault(word) ?? "a policy")
                : nearest is { } level ? new(word, Text(said(level)), level.Origin!) : new(word, null, "default"));
        }

        foreach ((string tag, string value) in settledTarget.Tags.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            settings.Add(new($"Tags:{tag}", value, enforced.GetValueOrDefault($"Tags:{tag}") ?? row));
        // What it polls: each object once, with the variable nearest it that named it -- declared on a level, its own
        // row, or appended by a policy -- and the cadence it is pulled at: a policy's where one enforces it over the
        // variable's (beta CFG-003: the variable's own was reported while the policy's ran), else the variable's, else the tree's.
        var polled = new Dictionary<string, (string Value, string Origin)>(StringComparer.OrdinalIgnoreCase);
        foreach (FathomSettlement.Pulled pulled in settled.Pulls)
        {
            FathomSettlement.Declared declared = pulled.Declared;
            string cadence = pulled.Interval is { } interval ? $"every {Text(interval)}" : "at the tree's cadence";
            if (pulled.IntervalBy is { } by)
                cadence += declared.Variable.Interval is { } own && own != pulled.Interval ? $" ({by}; the variable says every {Text(own)})" : $" ({by})";
            string origin = declared.Section is null
                ? declared.Variable.Objects.Select(@object => enforced.GetValueOrDefault($"Variables:{@object}")).FirstOrDefault(said => said is not null) ?? "a policy"
                : declared.Here.StartsWith(settled.Here, StringComparison.Ordinal) ? row : declared.Here;
            foreach (string @object in declared.Variable.Objects)
                polled[@object] = (cadence, origin);
        }
        foreach ((string @object, (string value, string origin)) in polled.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            settings.Add(new($"Variables:{@object}", value, origin));
        foreach (string policy in settled.Shaped.Applied)
            settings.Add(new($"Policies:{policy}", "applied", Assigned(settled.Levels, policy)));
        foreach (FathomPolicy armed in settled.Shaped.Armed)
            settings.Add(new($"Policies:{armed.Name}", "armed: applied while its Observed condition holds", Assigned(settled.Levels, armed.Name)));
        return settings;

        static string Assigned(System.Collections.Immutable.ImmutableList<FathomSettlement.Level> levels, string policy)
            => FathomSettlement.AssignedAt(levels, policy) is "a variable" ? "assigned on a variable" : $"assigned at {FathomSettlement.AssignedAt(levels, policy)}";
    }

    // A secret, by its classification, as the redactor renders it; anything else as it stands.
    private static string Shown(string key, string value, Microsoft.Extensions.Compliance.Redaction.Redactor? redactor)
        => FathomConfiguration.IsSecretKey(key) ? FathomConfiguration.Mask(value, redactor) : value;

    // The provider that wins a key, the framework's precedence: the last one that holds it.
    private string SourceOf(string key)
    {
        IConfigurationProvider[] providers = [.. ((IConfigurationRoot)_configuration).Providers];
        for (int i = providers.Length - 1; i >= 0; i--)
        {
            if (!providers[i].TryGet(key, out _)) continue;
            return providers[i] switch
            {
                FathomConfigurationProvider writable when ReferenceEquals(writable, _writable) => _base is null ? "code" : "set in place",
                FathomLayeredProvider => BaseSourceOf(key),
                IConfigurationProvider other => Named(other),
            };
        }

        return "default";
    }

    // Beneath the base layer: the root a file and the environment were built into, when the context was given it.
    private string BaseSourceOf(string key)
    {
        if (_origin is null) return "base configuration";
        string full = ConfigurationPath.Combine(FathomConfiguration.Section, key);
        IConfigurationProvider[] providers = [.. _origin.Providers];
        for (int i = providers.Length - 1; i >= 0; i--)
            if (providers[i].TryGet(full, out _)) return Named(providers[i]);
        return "base configuration";
    }

    // A provider named the way an operator would say where a value lives.
    private static string Named(IConfigurationProvider provider) => provider switch
    {
        FileConfigurationProvider file => $"file {Located(file.Source)}",
        EnvironmentVariablesConfigurationProvider => "environment variables",
        CommandLineConfigurationProvider => "command line",
        MemoryConfigurationProvider => "memory",
        FathomConfigurationProvider => "code",
        _ => provider.ToString() ?? provider.GetType().Name,
    };

    private static string Located(FileConfigurationSource source)
        => source.FileProvider is PhysicalFileProvider physical && source.Path is { } relative
            ? Path.Combine(physical.Root, relative)
            : source.Path ?? "(unnamed)";

    // A tree of dictionaries and lists as configuration keys, the way every provider stores one.
    private static IEnumerable<(string Key, string? Value)> Flatten(object? node, string? prefix)
    {
        switch (node)
        {
            case IReadOnlyDictionary<string, object?> map:
                foreach ((string key, object? child) in map)
                    foreach ((string, string?) leaf in Flatten(child, prefix is null ? key : ConfigurationPath.Combine(prefix, key))) yield return leaf;
                break;
            case System.Collections.IDictionary dictionary:
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                {
                    string key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty;
                    foreach ((string, string?) leaf in Flatten(entry.Value, prefix is null ? key : ConfigurationPath.Combine(prefix, key))) yield return leaf;
                }

                break;
            case System.Collections.IList list:
                for (int i = 0; i < list.Count; i++)
                    foreach ((string, string?) leaf in Flatten(list[i], ConfigurationPath.Combine(prefix ?? string.Empty, i.ToString(CultureInfo.InvariantCulture)))) yield return leaf;
                break;
            case null:
                break;
            default:
                yield return (prefix ?? string.Empty, node switch
                {
                    bool flag => flag ? "True" : "False",
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    JsonElement element => element.ToString(),
                    _ => node.ToString(),
                });
                break;
        }
    }
}
