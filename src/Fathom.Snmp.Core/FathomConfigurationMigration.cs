// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>A configuration rewritten into the current shape, and what was changed to keep its meaning.</summary>
/// <param name="Configuration">The configuration, bound and validated as the current shape.</param>
/// <param name="Changes">One line per change, naming the key it was made at.</param>
public sealed record FathomConfigurationMigrated(FathomConfiguration Configuration, IReadOnlyList<string> Changes);

/// <summary>
/// <b>A configuration written before variables pulled, said again in the current shape with the meaning it had.</b>
/// Before, a watch polled (<c>Objects</c>, <c>Interval</c>, <c>Stagger</c>) and a level assigned it (<c>Watches: [name]</c>);
/// a watch or a policy assigned nowhere was in force everywhere, a watch's <c>Where</c> put it in force at the targets
/// it selected, and every sink was fed every sample. Now a level's variables pull, a watch is a view that polls
/// nothing, and a definition holds only where a level names it — so each of those is written out where it held:
/// <list type="bullet">
/// <item>a watch's objects become a variable, named after the watch, on every level that assigned it — on every
/// environment when nothing assigned it — and a policy appending it appends the variable instead;</item>
/// <item>a watch's <c>Where</c> over the target becomes an <c>Append</c> policy of that variable, assigned at every
/// environment; its rules stay on a watch of the same name;</item>
/// <item>a policy assigned nowhere is assigned at every environment, ahead of what is assigned there, in name order —
/// the order the everywhere pass ran in, first;</item>
/// <item>sinks, when no watch names one, are fed by a watch that admits every sample;</item>
/// <item>a variable's <c>OidPrefix</c> is its <c>Objects</c>.</item>
/// </list>
/// The tree is read as the configuration's own keys, not bound, since the old keys no longer bind; the result is bound
/// and validated, so a file that migrates is a file that loads.
/// </summary>
public static class FathomConfigurationMigration
{
    private const string Everywhere = "every";

    /// <summary>Rewrite a configuration section (the <c>Fathom</c> section of a file) into the current shape.</summary>
    /// <param name="section">The section, read by any provider.</param>
    /// <exception cref="InvalidOperationException">The result does not bind or validate; the message names the key.</exception>
    public static FathomConfigurationMigrated Migrate(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        Dictionary<string, object?> root = Map(Tree(section)) ?? Empty();
        var changes = new List<string>();

        Dictionary<string, object?> environments = Child(root, "Environments");
        Dictionary<string, object?> policies = Child(root, "Policies");
        Dictionary<string, object?> watches = Child(root, "Watches");

        foreach ((string path, Dictionary<string, object?> variable) in Variables(environments))
        {
            if (!variable.Remove("OidPrefix", out object? prefix)) continue;
            List<object?> objects = List(variable, "Objects");
            objects.Insert(0, prefix);
            changes.Add($"{path}: OidPrefix {prefix} is Objects [{prefix}]");
        }

        // What every policy is assigned at, before any is added, so the ones assigned nowhere are the file's own.
        var assigned = new HashSet<string>(Levels(environments).SelectMany(level => Names(level.Level, "Policies"))
            .Concat(Variables(environments).SelectMany(v => Names(v.Variable, "Policies"))), StringComparer.OrdinalIgnoreCase);
        var appending = new List<string>();

        foreach ((string name, object? value) in watches.ToList())
        {
            if (Map(value) is not { } watch) continue;
            bool pulls = watch.ContainsKey("Objects");
            object? objects = watch.GetValueOrDefault("Objects");
            Dictionary<string, object?> Variable()
            {
                var variable = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Name"] = name, ["Objects"] = Copy(objects) };
                foreach (string word in (string[])["Interval", "Stagger"])
                    if (watch.TryGetValue(word, out object? said)) variable[word] = said;
                return variable;
            }

            bool held = false;
            foreach ((string path, Dictionary<string, object?> level) in Levels(environments))
            {
                if (!Names(level, "Watches").Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                held = true;
                if (pulls)
                {
                    List(level, "Variables").Add(Variable());
                    changes.Add($"{path}: assigned watch '{name}', so it pulls its objects as variable '{name}'");
                }
            }

            foreach ((string policy, object? body) in policies)
            {
                if (Map(body) is not { } definition || Map(definition.GetValueOrDefault("Add")) is not { } add) continue;
                if (!Names(add, "Watches").Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                held = true;
                if (pulls) List(add, "Variables").Add(Variable());
                changes.Add($"Policies:{policy}: appended watch '{name}', so it appends it as a variable");
            }

            if (pulls && watch.Remove("Where", out object? where) && where is string condition)
            {
                held = true;
                string policy = Unique(policies, $"watch-{name}");
                policies[policy] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["When"] = condition,
                    ["Effect"] = "Append",
                    ["Add"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Variables"] = new List<object?> { Variable() } },
                };
                appending.Add(policy);
                changes.Add($"Watches:{name}: its Where ({condition}) chose targets, so it is policy '{policy}', appending the variable where it holds");
            }

            if (!held && pulls)
            {
                foreach ((string environment, object? body) in environments)
                    if (Map(body) is { } level) List(level, "Variables").Add(Variable());
                changes.Add($"Watches:{name}: assigned nowhere, so it was pulled everywhere: a variable on every environment");
            }

            foreach (string word in (string[])["Objects", "Interval", "Stagger"]) watch.Remove(word);
            if (watch.Count == 0) watches.Remove(name);
            else if (pulls) changes.Add($"Watches:{name}: keeps its rules, a view of what is pulled");
        }

        foreach ((string path, Dictionary<string, object?> level) in Levels(environments))
            if (level.Remove("Watches")) changes.Add($"{path}: Watches removed: a level assigns variables, and a watch polls nothing");
        foreach ((string policy, object? body) in policies)
            if (Map(body) is { } definition && Map(definition.GetValueOrDefault("Add")) is { } add && add.Remove("Watches") && add.Count == 0)
                definition.Remove("Add");

        // The everywhere pass ran first, in name order; the watches' policies only append, so after them.
        List<string> everywhere = [.. policies.Keys.Where(policy => !assigned.Contains(policy) && !appending.Contains(policy, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)];
        foreach (string policy in everywhere)
            changes.Add($"Policies:{policy}: assigned nowhere, so it was in force everywhere: assigned at every environment");
        everywhere.AddRange(appending);

        if (everywhere.Count > 0)
            foreach ((string environment, object? body) in environments)
                if (Map(body) is { } level) List(level, "Policies").InsertRange(0, everywhere.Cast<object?>());

        Dictionary<string, object?> sinks = Child(root, "Sinks");
        bool fed = watches.Values.Select(Map).Any(watch => watch is not null && watch.ContainsKey("Sinks"));
        if (sinks.Count > 0 && !fed)
        {
            string name = Unique(watches, Everywhere);
            watches[name] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Sinks"] = sinks.Keys.Cast<object?>().ToList() };
            changes.Add($"Sinks: every sink was fed every sample, so watch '{name}' feeds {string.Join(", ", sinks.Keys)}");
        }

        foreach (string key in (string[])["Environments", "Policies", "Watches", "Sinks"])
            if (root.TryGetValue(key, out object? said) && Map(said) is { Count: 0 }) root.Remove(key);
        return new FathomConfigurationMigrated(FathomConfiguration.Bind(root), changes);
    }

    // ── the tree as plain dictionaries and lists ──────────────────────────────────────────────────

    // A section as its keys say it: a value, a list where the keys are 0..n-1, a dictionary otherwise.
    private static object? Tree(IConfiguration section)
    {
        List<IConfigurationSection> children = [.. section.GetChildren()];
        if (children.Count == 0) return section is IConfigurationSection { Value: { } value } ? value : null;
        if (children.Select((child, i) => child.Key == i.ToString(System.Globalization.CultureInfo.InvariantCulture)).All(index => index))
            return children.Select(Tree).ToList();
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (IConfigurationSection child in children) map[child.Key] = Tree(child);
        return map;
    }

    private static Dictionary<string, object?> Empty() => new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, object?>? Map(object? value) => value as Dictionary<string, object?>;

    private static Dictionary<string, object?> Child(Dictionary<string, object?> parent, string key)
    {
        if (Map(parent.GetValueOrDefault(key)) is { } child) return child;
        var made = Empty();
        parent[key] = made;
        return made;
    }

    // A key's list, made a list if it was one value or nothing.
    private static List<object?> List(Dictionary<string, object?> parent, string key)
    {
        if (parent.GetValueOrDefault(key) is List<object?> list) return list;
        List<object?> made = parent.GetValueOrDefault(key) is { } one ? [one] : [];
        parent[key] = made;
        return made;
    }

    private static IEnumerable<string> Names(Dictionary<string, object?> level, string key) => level.GetValueOrDefault(key) switch
    {
        List<object?> list => list.OfType<string>(),
        string one => [one],
        _ => [],
    };

    private static object? Copy(object? value) => value switch
    {
        List<object?> list => list.Select(Copy).ToList(),
        Dictionary<string, object?> map => map.ToDictionary(pair => pair.Key, pair => Copy(pair.Value), StringComparer.OrdinalIgnoreCase),
        _ => value,
    };

    private static string Unique(Dictionary<string, object?> taken, string name)
    {
        string candidate = name;
        for (int i = 2; taken.ContainsKey(candidate); i++) candidate = $"{name}-{i}";
        return candidate;
    }

    // Every level: each environment, its scopes at any depth, and every target row, with the key path it is at.
    private static IEnumerable<(string Path, Dictionary<string, object?> Level)> Levels(Dictionary<string, object?> environments)
    {
        foreach ((string name, object? body) in environments)
            if (Map(body) is { } environment)
                foreach (var level in Beneath($"Environments:{name}", environment)) yield return level;

        static IEnumerable<(string, Dictionary<string, object?>)> Beneath(string path, Dictionary<string, object?> level)
        {
            yield return (path, level);
            if (Map(level.GetValueOrDefault("Scopes")) is { } scopes)
                foreach ((string name, object? body) in scopes)
                    if (Map(body) is { } scope)
                        foreach (var deeper in Beneath($"{path}:Scopes:{name}", scope)) yield return deeper;
            if (level.GetValueOrDefault("Targets") is List<object?> targets)
                for (int i = 0; i < targets.Count; i++)
                    if (Map(targets[i]) is { } target) yield return ($"{path}:Targets:{i}", target);
        }
    }

    private static IEnumerable<(string Path, Dictionary<string, object?> Variable)> Variables(Dictionary<string, object?> environments)
    {
        foreach ((string path, Dictionary<string, object?> level) in Levels(environments).ToList())
            if (level.GetValueOrDefault("Variables") is List<object?> variables)
                for (int i = 0; i < variables.Count; i++)
                    if (Map(variables[i]) is { } variable) yield return ($"{path}:Variables:{i}", variable);
    }
}
