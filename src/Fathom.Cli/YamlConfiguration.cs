// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Microsoft.Extensions.Configuration;
using YamlDotNet.RepresentationModel;

namespace Fathom.Cli;

/// <summary>
/// YAML as a configuration source — what <c>fathom --config fathom.yaml</c> reads, and what the Tour sample links. The framework's file-provider seam does the file watching, reload and
/// path handling; this adapter only turns YamlDotNet's document tree into the flat <c>Section:Key</c> map
/// every provider speaks. Forty lines, because the extension point already exists.
/// </summary>
internal sealed class YamlConfigurationSource : FileConfigurationSource
{
    /// <inheritdoc/>
    public override IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        EnsureDefaults(builder);
        return new YamlConfigurationProvider(this);
    }
}

/// <summary>Reads one YAML document into the flat <c>Section:Key</c> map every provider speaks.</summary>
/// <param name="source">The source.</param>
internal sealed class YamlConfigurationProvider(YamlConfigurationSource source) : FileConfigurationProvider(source)
{
    /// <inheritdoc/>
    public override void Load(Stream stream)
    {
        var yaml = new YamlStream();
        using var reader = new StreamReader(stream);
        yaml.Load(reader);

        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (yaml.Documents.Count > 0) Visit(yaml.Documents[0].RootNode, null, data);
        Data = data;
    }

    private static void Visit(YamlNode node, string? path, Dictionary<string, string?> data)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach ((YamlNode key, YamlNode value) in mapping.Children)
                    Visit(value, Combine(path, ((YamlScalarNode)key).Value ?? string.Empty), data);
                break;
            case YamlSequenceNode sequence:
                for (int index = 0; index < sequence.Children.Count; index++)
                    Visit(sequence.Children[index], Combine(path, index.ToString(CultureInfo.InvariantCulture)), data);
                break;
            case YamlScalarNode scalar:
                data[path ?? string.Empty] = scalar.Value;
                break;
        }
    }

    private static string Combine(string? path, string key) => path is null ? key : ConfigurationPath.Combine(path, key);
}

/// <summary>Adding a YAML file to a configuration builder.</summary>
internal static class YamlConfigurationExtensions
{
    /// <summary>Add a YAML file, followed for changes.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="path">The file.</param>
    public static IConfigurationBuilder AddYamlFile(this IConfigurationBuilder builder, string path)
        => (builder ?? throw new ArgumentNullException(nameof(builder))).Add(new YamlConfigurationSource { Path = path, ReloadOnChange = true });
}
