// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A configuration on a page is shown both ways, and the two are one configuration.</b> Wherever a page configures
/// Fathom it shows the C# that does it without a file and the YAML a file says for the same thing, side by side
/// (docs/DOCS-PLAN.md §3, rule 10). The C# is a <c>#region</c> of a program, as every C# fence is (§4); the method around
/// it, marked <c>[ConfigurationExample("name")]</c>, returns the configuration it built — or, where the region composes a
/// container (<c>services.AddFathom(snmp =&gt; …)</c>), the container, whose configuration is what it holds. The YAML fence is headed
/// <c>&lt;!-- configuration: name --&gt;</c> and keeps its comments, because a person wrote it — so this binds it with the
/// product's own YAML reader, the strict binder and the graph's validator, and holds it to the method's configuration,
/// compared as <see cref="FathomConfiguration.ToJson"/> writes each with a map's keys in any order. A key renamed in the
/// code fails the YAML's bind; a value changed on one side and not the other fails the comparison; neither can drift alone.
/// </summary>
public sealed partial class ConfigurationPairTests
{
    private static string Docs => Path.Combine(Repository.Root, "docfx");

    [Fact]
    public void Every_configuration_a_page_shows_is_the_same_in_its_yaml_and_its_code()
    {
        IReadOnlyDictionary<string, Func<FathomConfiguration>> examples = Examples();
        var problems = new List<string>();
        var shown = new HashSet<string>(StringComparer.Ordinal);

        foreach (string page in Pages())
        {
            string text = File.ReadAllText(page).ReplaceLineEndings("\n");
            string relative = Path.GetRelativePath(Repository.Root, page).Replace('\\', '/');
            foreach (Match pair in Marked().Matches(text))
            {
                string name = pair.Groups["name"].Value;
                shown.Add(name);
                if (!text.Contains($"<!-- snippet: {name} -->", StringComparison.Ordinal))
                    problems.Add($"{relative}: configuration '{name}' is shown as YAML only; its C# (<!-- snippet: {name} -->) belongs beside it");
                if (!examples.TryGetValue(name, out Func<FathomConfiguration>? build))
                {
                    problems.Add($"{relative}: configuration '{name}' names no [ConfigurationExample] method under samples/");
                    continue;
                }

                string file, code;
                try { file = Canonical(FathomConfiguration.ToJson(Bound(pair.Groups["yaml"].Value))); }
                catch (Exception refused) when (refused is InvalidOperationException or FormatException or ArgumentException)
                {
                    problems.Add($"{relative}: configuration '{name}': the YAML does not bind: {refused.Message}");
                    continue;
                }

                code = Canonical(FathomConfiguration.ToJson(build()));
                if (file != code) problems.Add($"{relative}: configuration '{name}': the YAML and the C# differ\n    yaml: {file}\n    code: {code}");
            }
        }

        problems.AddRange(examples.Keys.Where(name => !shown.Contains(name)).Order(StringComparer.Ordinal)
            .Select(name => $"[ConfigurationExample(\"{name}\")] is shown on no page"));
        Assert.True(problems.Count == 0, "configurations whose two faces disagree:\n  " + string.Join("\n  ", problems));
    }

    // The YAML as a host reads it: the product's YAML provider, the strict binder FathomConfiguration.Bind uses, and the
    // graph's validator -- every rule of it but one: whether a path names something on THIS machine. A page's paths are
    // the reader's (/usr/share/snmp/mibs, captures/core-1.json); the validator is right to refuse them at a real start,
    // and a page is right to show them.
    private static FathomConfiguration Bound(string yaml)
    {
        string folder = Directory.CreateTempSubdirectory("fathom-pair-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "fathom.yaml"), yaml);
            IConfigurationRoot root = new ConfigurationBuilder().SetBasePath(folder).AddYamlFile("fathom.yaml").Build();
            IConfigurationSection section = root.GetSection(FathomConfiguration.Section);
            try { return FathomConfiguration.Bind(section); }
            catch (InvalidOperationException refused) when (refused.Message.Split('\n').Where(line => line.TrimStart().StartsWith('•')).All(line => line.Contains("does not exist", StringComparison.Ordinal)))
            {
                // Refused for this machine's paths alone: the same strict binder, without the existence check -- the core's
                // keys bound, and each section a part reads held as the object holds it.
                var core = new HashSet<string>(FathomConfigurationJson.Default.FathomConfiguration.Properties.Where(key => !key.IsExtensionData).Select(key => key.Name), StringComparer.OrdinalIgnoreCase);
                var options = new FathomConfiguration();
                new ConfigurationBuilder().AddInMemoryCollection(section.AsEnumerable(makePathsRelative: true)
                        .Where(key => core.Contains(key.Key.Split(ConfigurationPath.KeyDelimiter)[0])))
                    .Build().Bind(options, binder => binder.ErrorOnUnknownConfiguration = true);
                foreach (IConfigurationSection part in section.GetChildren().Where(child => !core.Contains(child.Key)))
                    options.WithSection(part.Key, part);
                return options;
            }
            finally { (root as IDisposable)?.Dispose(); }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // A map is unordered -- environments, watches and policies are keyed by name -- so a page may list them in the order
    // that teaches; a sequence keeps its order, because there it means something. Objects are compared with their keys
    // sorted, recursively; arrays as they are.
    private static string Canonical(string json) => Sorted(System.Text.Json.Nodes.JsonNode.Parse(json))?.ToJsonString() ?? "null";

    private static System.Text.Json.Nodes.JsonNode? Sorted(System.Text.Json.Nodes.JsonNode? node) => node switch
    {
        System.Text.Json.Nodes.JsonObject map => new System.Text.Json.Nodes.JsonObject(map
            .OrderBy(property => property.Key, StringComparer.Ordinal)
            .Select(property => KeyValuePair.Create(property.Key, Sorted(property.Value)))),
        System.Text.Json.Nodes.JsonArray list => new System.Text.Json.Nodes.JsonArray([.. list.Select(Sorted)]),
        null => null,
        _ => node.DeepClone(),
    };

    // Every [ConfigurationExample] method of the documentation's programs -- the pages' snippets and the cookbook's
    // recipes -- by name. Each program declares its own attribute; it is matched by name.
    private static IReadOnlyDictionary<string, Func<FathomConfiguration>> Examples()
    {
        var examples = new Dictionary<string, Func<FathomConfiguration>>(StringComparer.Ordinal);
        foreach (MethodInfo method in new[] { "Snippets", "Cookbook" }.Select(Assembly.Load)
            .SelectMany(programs => programs.GetTypes())
            .SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)))
        {
            if (method.GetCustomAttributes().FirstOrDefault(attribute => attribute.GetType().Name == "ConfigurationExampleAttribute") is not { } marked) continue;
            string name = (string)marked.GetType().GetProperty("Name")!.GetValue(marked)!;
            Assert.True(method.GetParameters().Length == 0 && (method.ReturnType == typeof(FathomConfiguration) || typeof(ServiceProvider).IsAssignableFrom(method.ReturnType)),
                $"{method.DeclaringType!.Name}.{method.Name}: a [ConfigurationExample] method takes nothing and returns the FathomConfiguration it built, or the container it composed");
            Assert.True(examples.TryAdd(name, () => Configured(method.Invoke(null, null)!)), $"[ConfigurationExample(\"{name}\")] is declared twice");
        }

        return examples;
    }

    // What a region built: the configuration itself, or the one a container it composed holds -- read, then released.
    private static FathomConfiguration Configured(object built)
    {
        if (built is FathomConfiguration configuration) return configuration;
        using var services = (ServiceProvider)built;
        return services.GetRequiredService<IOptions<FathomConfiguration>>().Value;
    }

    // The documentation's pages, the repository's README, and the cookbook's README, which shows the same recipes where
    // GitHub shows the program.
    private static IEnumerable<string> Pages()
        => Directory.EnumerateFiles(Docs, "*.md", SearchOption.AllDirectories).Where(page => !page.Contains("_site", StringComparison.Ordinal))
            .Append(Path.Combine(Repository.Root, "README.md"))
            .Append(Path.Combine(Repository.Root, "samples", "Cookbook", "README.md"));

    // The marker and the YAML fence under it.
    [GeneratedRegex(@"<!-- configuration: (?<name>[a-z0-9-]+) -->\n```yaml\n(?<yaml>(?:(?!```).*\n)*?)```", RegexOptions.Multiline)]
    private static partial Regex Marked();
}
