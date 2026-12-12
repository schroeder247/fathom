// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>Each recipe written as a hashtable is the same configuration as its YAML.</b> PowerShell writes data as a hashtable,
/// and a script authors Fathom's configuration that way: in place, or kept in a <c>.psd1</c> data file beside the YAML in
/// <c>samples/Configs</c>, read with <c>Import-PowerShellDataFile</c> and handed to <c>Set-FathomContext -Properties</c>.
/// Each data file is read here as that script and that parameter read it, and its every key compared with the YAML's, a
/// duration by the time it means (<c>'2s'</c> is <c>00:00:02</c>), so a recipe's two forms cannot say different things.
/// The YAML itself is held to the host's reader by the core's <c>SampleConfigurationTests</c>.
/// </summary>
public sealed class HashtableSampleTests
{
    private static string Folder
    {
        get
        {
            var here = new DirectoryInfo(AppContext.BaseDirectory);
            while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "docfx"))) here = here.Parent;
            return Path.Combine(here?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory), "samples", "Configs");
        }
    }

    public static TheoryData<string> Hashtables() => [.. Directory.EnumerateFiles(Folder, "*.psd1", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(Folder, path).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Hashtables))]
    public void A_recipes_hashtable_is_the_same_configuration_as_its_yaml(string sample)
    {
        string yaml = Path.Combine(Folder, Path.ChangeExtension(sample, ".yaml"));
        Assert.True(File.Exists(yaml), $"samples/Configs/{sample} has no YAML beside it to be the same as");

        // As a script reads it: the data file, then -Properties' own transformation of the hashtable.
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.AddCommand("Import-PowerShellDataFile").AddParameter("Path", Path.Combine(Folder, sample));
        Hashtable written = Assert.IsType<Hashtable>(Assert.Single(shell.Invoke()).BaseObject);
        var hashtable = (IConfiguration)new ConfigurationTransformationAttribute().Transform(null!, written);

        // As a host reads the YAML: the product's reader, the Fathom section.
        IConfiguration file = new ConfigurationBuilder().SetBasePath(Path.GetDirectoryName(yaml)!).AddYamlFile(Path.GetFileName(yaml)).Build().GetSection("Fathom");

        Dictionary<string, string> fromHashtable = Keys(hashtable), fromFile = Keys(file);
        string[] differ =
        [
            .. fromFile.Where(key => !fromHashtable.TryGetValue(key.Key, out string? value) || !Same(key.Value, value))
                .Select(key => $"{key.Key}: the YAML says '{key.Value}', the hashtable {(fromHashtable.TryGetValue(key.Key, out string? value) ? $"'{value}'" : "nothing")}"),
            .. fromHashtable.Keys.Where(key => !fromFile.ContainsKey(key)).Select(key => $"{key}: the hashtable says '{fromHashtable[key]}', the YAML nothing"),
        ];
        Assert.True(differ.Length == 0, $"samples/Configs/{sample} and its YAML differ:\n  " + string.Join("\n  ", differ));
    }

    // Every key with a value, as a path under the graph's root, compared without regard to case as the binder compares.
    private static Dictionary<string, string> Keys(IConfiguration configuration)
        => configuration.AsEnumerable(makePathsRelative: true)
            .Where(pair => pair.Value is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.OrdinalIgnoreCase);

    private static bool Same(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
           || (FathomDuration.TryParse(a) is { } one && FathomDuration.TryParse(b) is { } other && one == other)
           || (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double y) && x == y);
}
