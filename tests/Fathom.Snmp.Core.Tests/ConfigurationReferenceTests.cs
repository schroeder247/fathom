// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The configuration reference names every key, in its own section's table.</b> <c>reference/config-file.md</c>
/// promises the complete schema: every key, its type, its default and what it means. The schema is generated from the
/// options types (<see cref="ConfigurationSchemaTests"/>), so it is the list of keys there are; this holds the page to
/// it. Each options type has the section that documents it, and each of the type's keys is the first cell of a table row
/// in that section — so a key the code gains is a failing test until a row says what it is, and a key is never documented
/// only in passing under another section's heading.
/// </summary>
public sealed partial class ConfigurationReferenceTests
{
    // Which section of the page documents each options type: its heading, as written.
    private static readonly Dictionary<string, string> Sections = new(StringComparer.Ordinal)
    {
        ["(root)"] = "## The root: `Fathom`",
        ["FathomApiOptions"] = "## `Api`",
        ["FathomBreakerOptions"] = "## `Breaker`",
        ["FathomDiscoverOptions"] = "### `Discover`",
        ["FathomEnvironmentOptions"] = "## `Environments`",
        ["FathomLogRuleOptions"] = "## `Watches`",
        ["FathomLoggingOptions"] = "## `Logging`",
        ["FathomPolicyAddOptions"] = "## `Policies`",
        ["FathomPolicyLogOptions"] = "## `Policies`",
        ["FathomPolicyOptions"] = "## `Policies`",
        ["FathomPolicySetOptions"] = "## `Policies`",
        ["FathomScopeOptions"] = "## `Scopes`",
        ["FathomSinkOptions"] = "## `Sinks`",
        ["FathomWatchOptions"] = "## `Watches`",
        ["SnmpAgentOptions"] = "## `Agents`",
        ["SnmpChannelOptions"] = "### `Channel` (a target's, a profile's, a `Discover`'s)",
        ["SnmpChannelProfileOptions"] = "## `Channels`",
        ["SnmpExchangeOptions"] = "## `Exchange`",
        ["SnmpIdentifyOptions"] = "## `Identify`",
        ["SnmpMibOptions"] = "## `Mibs`",
        ["SnmpReceiverOptions"] = "## `Receivers`",
        ["SnmpSecurityOptions"] = "## `Security`",
        ["SnmpTargetOptions"] = "## `Targets`",
        ["SnmpUserOptions"] = "## `Security`",
        ["SnmpVariableOptions"] = "### `Variables`",
        ["FathomStoreOptions"] = "### `Store`",
        ["SnmpAgentXOptions"] = "### `AgentX`",
        ["SnmpAgentXMasterOptions"] = "### `AgentX`",
        ["SnmpAgentXSubagentOptions"] = "### `AgentX`",
    };

    [Fact]
    public void Every_key_of_the_schema_is_a_row_in_its_sections_table()
    {
        JsonNode schema = JsonNode.Parse(File.ReadAllText(Path.Combine(Repository.Root, "docs", "fathom.schema.json")))!;
        string[] page = File.ReadAllLines(Path.Combine(Repository.Root, "docfx", "articles", "reference", "config-file.md"));
        var problems = new List<string>();

        var types = new List<(string Type, IEnumerable<string> Keys)>
        {
            ("(root)", schema["properties"]!["Fathom"]!["properties"]!.AsObject().Select(property => property.Key)),
        };
        foreach ((string name, JsonNode? definition) in schema["$defs"]!.AsObject())
        {
            if (definition?["properties"] is not JsonObject properties) continue;            // an enumeration: no keys
            types.Add((name, properties.Select(property => property.Key)));
        }

        foreach ((string type, IEnumerable<string> keys) in types)
        {
            if (!Sections.TryGetValue(type, out string? heading))
            {
                problems.Add($"{type}: no section of config-file.md is named for it; add its heading to {nameof(Sections)} and a table there");
                continue;
            }

            IReadOnlySet<string>? rows = Rows(page, heading);
            if (rows is null)
            {
                problems.Add($"{type}: config-file.md has no heading '{heading}'");
                continue;
            }

            problems.AddRange(keys.Where(key => !rows.Contains(key)).Select(key => $"{type}.{key}: no table row under '{heading}' names it"));
        }

        Assert.True(problems.Count == 0, "keys the configuration reference does not document:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>
    /// A package beyond the core claims a section of the same configuration (<c>[FathomSection("Store")]</c>), and the
    /// schema does not list it; its options type does. Each claimed section is a <c>###</c> heading of its own under
    /// "Sections other parts of Fathom read", and every key its options type binds, nested ones too, is a row there.
    /// </summary>
    [Fact]
    public void Every_key_of_a_section_another_package_claims_is_a_row_in_its_table()
    {
        string[] page = File.ReadAllLines(Path.Combine(Repository.Root, "docfx", "articles", "reference", "config-file.md"));
        var problems = new List<string>();
        var claimed = new List<string>();

        foreach (Type options in FathomAssemblies().SelectMany(Loadable))
        {
            if (options.GetCustomAttributes().FirstOrDefault(attribute => attribute.GetType().Name == "FathomSectionAttribute") is not { } section) continue;
            string name = (string)section.GetType().GetProperty("Name")!.GetValue(section)!;
            claimed.Add(name);
            string heading = $"### `{name}`";
            IReadOnlySet<string>? rows = Rows(page, heading);
            if (rows is null)
            {
                problems.Add($"{name}: claimed by {options.FullName}, and config-file.md has no heading '{heading}'");
                continue;
            }

            problems.AddRange(Keys(options, []).Where(key => !rows.Contains(key)).Distinct().Select(key => $"{name}.{key}: no table row under '{heading}' names it"));
        }

        Assert.Contains("Store", claimed);                                  // the scan found the packages at all
        Assert.Contains("AgentX", claimed);
        Assert.True(problems.Count == 0, "claimed sections' keys the configuration reference does not document:\n  " + string.Join("\n  ", problems));
    }

    // The keys an options type binds: its public properties, and those of the option types it holds, through a list's
    // element or a map's value.
    private static IEnumerable<string> Keys(Type options, HashSet<Type> seen)
    {
        if (!seen.Add(options)) yield break;
        foreach (PropertyInfo property in options.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0) continue;
            if (!property.CanWrite && !IsCollection(property.PropertyType)) continue;        // computed, not bound
            yield return property.Name;
            if (Held(property.PropertyType) is { } inner)
                foreach (string key in Keys(inner, seen)) yield return key;
        }
    }

    private static bool IsCollection(Type type) => type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    // The options type a property holds, if it holds one: itself, a list's element, a map's value.
    private static Type? Held(Type type)
    {
        Type candidate = Nullable.GetUnderlyingType(type) ?? type;
        if (candidate.IsGenericType && IsCollection(candidate)) candidate = candidate.GetGenericArguments()[^1];
        return candidate.IsClass && candidate != typeof(string) && candidate.Namespace?.StartsWith("Fathom", StringComparison.Ordinal) == true ? candidate : null;
    }

    private static IEnumerable<Assembly> FathomAssemblies()
        => Directory.EnumerateFiles(AppContext.BaseDirectory, "Fathom.Snmp*.dll")
            .Where(path => !Path.GetFileNameWithoutExtension(path).EndsWith(".Tests", StringComparison.Ordinal))      // a test's fixtures claim sections too
            .Select(path => Assembly.Load(AssemblyName.GetAssemblyName(path)));

    private static IEnumerable<Type> Loadable(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException partial) { return partial.Types.OfType<Type>(); }
    }

    // The keys a section's tables name: the backticked words of each row's first cell, the last segment of a path
    // (`Users[].AuthKey` and `Subagents.<name>.Serves` name AuthKey and Serves). A section runs to the next heading; a DocFX tab marker is not one.
    private static IReadOnlySet<string>? Rows(string[] page, string heading)
    {
        int start = Array.FindIndex(page, line => line.TrimEnd() == heading);
        if (start < 0) return null;

        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = start + 1; i < page.Length; i++)
        {
            string line = page[i];
            if (line.StartsWith('#') && !line.StartsWith("# [", StringComparison.Ordinal)) break;
            if (!line.StartsWith("| ", StringComparison.Ordinal)) continue;

            string first = line.Split('|')[1];
            foreach (Match word in Backticked().Matches(first))
                keys.Add(word.Groups[1].Value.Split('.')[^1].Replace("[]", "", StringComparison.Ordinal));
        }

        return keys;
    }

    [GeneratedRegex("`([A-Za-z][A-Za-z0-9.<>\\[\\]]*)`")]
    private static partial Regex Backticked();
}
