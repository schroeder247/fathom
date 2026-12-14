// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace Fathom;

/// <summary>
/// <b>A YAML file as a configuration source</b> — what <c>AddYamlFile</c> adds, as
/// <c>JsonConfigurationSource</c> is what <c>AddJsonFile</c> adds. The framework's file seam does the finding,
/// watching and reloading; the provider only reads the document.
/// </summary>
public sealed class YamlConfigurationSource : FileConfigurationSource
{
    /// <inheritdoc/>
    public override IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        EnsureDefaults(builder);
        return new YamlConfigurationProvider(this);
    }
}

/// <summary>
/// Reads one YAML document into the flat <c>Section:Key</c> map every provider speaks — for a JSON document, the same
/// map the JSON provider reads from it.
/// </summary>
/// <param name="source">The source.</param>
public sealed class YamlConfigurationProvider(YamlConfigurationSource source) : FileConfigurationProvider(source)
{
    /// <inheritdoc/>
    /// <exception cref="FormatException">The document is not YAML, its top level is not a mapping, or a key is said twice.</exception>
    public override void Load(Stream stream) => Data = YamlConfigurationParser.Parse(stream);
}

/// <summary>A YAML stream as a configuration source — what <c>AddYamlStream</c> adds, as <c>AddJsonStream</c> adds JSON's.</summary>
public sealed class YamlStreamConfigurationSource : StreamConfigurationSource
{
    /// <inheritdoc/>
    public override IConfigurationProvider Build(IConfigurationBuilder builder) => new YamlStreamConfigurationProvider(this);
}

/// <summary>Reads a YAML stream into the flat <c>Section:Key</c> map, once.</summary>
/// <param name="source">The source.</param>
public sealed class YamlStreamConfigurationProvider(YamlStreamConfigurationSource source) : StreamConfigurationProvider(source)
{
    /// <inheritdoc/>
    /// <exception cref="FormatException">The document is not YAML, its top level is not a mapping, or a key is said twice.</exception>
    public override void Load(Stream stream) => Data = YamlConfigurationParser.Parse(stream);
}

/// <summary>
/// <b>Adding YAML to a configuration builder</b>, in the words and with the defaults of <c>AddJsonFile</c> and
/// <c>AddJsonStream</c>: a file is required and read once unless the call says <c>optional</c> or
/// <c>reloadOnChange</c>.
/// </summary>
public static class YamlConfigurationExtensions
{
    /// <summary>Add a YAML file: required, read once.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="path">The file, relative to the builder's base path or absolute.</param>
    public static IConfigurationBuilder AddYamlFile(this IConfigurationBuilder builder, string path)
        => builder.AddYamlFile(provider: null, path, optional: false, reloadOnChange: false);

    /// <summary>Add a YAML file, read once.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="path">The file, relative to the builder's base path or absolute.</param>
    /// <param name="optional">Whether a missing file is no configuration rather than an error.</param>
    public static IConfigurationBuilder AddYamlFile(this IConfigurationBuilder builder, string path, bool optional)
        => builder.AddYamlFile(provider: null, path, optional, reloadOnChange: false);

    /// <summary>Add a YAML file.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="path">The file, relative to the builder's base path or absolute.</param>
    /// <param name="optional">Whether a missing file is no configuration rather than an error.</param>
    /// <param name="reloadOnChange">Whether a change to the file reloads it, so what was bound from it follows.</param>
    public static IConfigurationBuilder AddYamlFile(this IConfigurationBuilder builder, string path, bool optional, bool reloadOnChange)
        => builder.AddYamlFile(provider: null, path, optional, reloadOnChange);

    /// <summary>Add a YAML file from a file provider.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="provider">Where the file is found; the builder's, from its base path, when <see langword="null"/>.</param>
    /// <param name="path">The file, relative to the provider's root or absolute.</param>
    /// <param name="optional">Whether a missing file is no configuration rather than an error.</param>
    /// <param name="reloadOnChange">Whether a change to the file reloads it, so what was bound from it follows.</param>
    public static IConfigurationBuilder AddYamlFile(this IConfigurationBuilder builder, IFileProvider? provider, string path, bool optional, bool reloadOnChange)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(path);
        return builder.AddYamlFile(source =>
        {
            source.FileProvider = provider;
            source.Path = path;
            source.Optional = optional;
            source.ReloadOnChange = reloadOnChange;
            source.ResolveFileProvider();
        });
    }

    /// <summary>Add a YAML file, the source configured by the caller.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="configureSource">Sets the source's path, provider, optionality and reloading.</param>
    public static IConfigurationBuilder AddYamlFile(this IConfigurationBuilder builder, Action<YamlConfigurationSource>? configureSource)
        => builder.Add(configureSource);

    /// <summary>Add a YAML stream, read once when the configuration is built.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="stream">The YAML.</param>
    public static IConfigurationBuilder AddYamlStream(this IConfigurationBuilder builder, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(stream);
        return builder.Add<YamlStreamConfigurationSource>(source => source.Stream = stream);
    }
}
