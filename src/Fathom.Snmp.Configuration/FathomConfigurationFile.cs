// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>The one way a configuration file is read</b> (CONVENTIONS §2b) — the sources a host lays over its own
/// <c>appsettings.json</c>, laid over a Fathom file the same way, by the framework's own providers, followed as they change.
/// Farthest to closest, the later winning each key it holds:
/// <list type="number">
/// <item>the file — YAML (<c>.yaml</c>, <c>.yml</c>), JSON (<c>.json</c>), INI (<c>.ini</c>), or a directory of one file per key;</item>
/// <item>its environment's overlay beside it — <c>fathom.Production.yaml</c> for <c>fathom.yaml</c>, optional, as
/// <c>appsettings.{Environment}.json</c> is, the environment named by <c>DOTNET_ENVIRONMENT</c> (or
/// <c>ASPNETCORE_ENVIRONMENT</c>), <c>Production</c> when neither says;</item>
/// <item>the environment's variables — <c>Fathom__Environments__lab__Timeout</c>;</item>
/// <item>the credentials directory <c>CREDENTIALS_DIRECTORY</c> names, one file per key — how systemd's <c>LoadCredential</c>,
/// Docker and Kubernetes hand a process its secrets.</item>
/// </list>
/// </summary>
public static class FathomConfigurationFile
{
    /// <summary>
    /// <b>Add a Fathom configuration file and what is laid over it</b>, in that order, to any builder — a host's included,
    /// after its own sources.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="path">The file, or a key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved — on, as a host's are.</param>
    /// <exception cref="ArgumentException">The path is an environment file, or its extension names no format.</exception>
    public static IConfigurationBuilder AddFathomConfiguration(this IConfigurationBuilder builder, string path, bool reloadOnChange = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(path);

        string full = Path.GetFullPath(path);
        if (Directory.Exists(full))
        {
            builder.AddKeyPerFile(full, optional: false, reloadOnChange: reloadOnChange);
        }
        else
        {
            Action<IConfigurationBuilder, string, bool> add = Format(full);
            add(builder, full, false);
            string overlay = Path.Combine(Path.GetDirectoryName(full) ?? ".", $"{Path.GetFileNameWithoutExtension(full)}.{EnvironmentName}{Path.GetExtension(full)}");
            add(builder, overlay, true);
        }

        builder.AddEnvironmentVariables();
        if (Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is { Length: > 0 } credentials)
            builder.AddKeyPerFile(credentials, optional: true, reloadOnChange: reloadOnChange);
        return builder;

        // The provider each format's file is read by, required or optional.
        Action<IConfigurationBuilder, string, bool> Format(string file) => Path.GetExtension(file).ToUpperInvariant() switch
        {
            ".YAML" or ".YML" => (into, at, optional) => into.AddYamlFile(at, optional, reloadOnChange),
            ".JSON" => (into, at, optional) => into.AddJsonFile(at, optional, reloadOnChange),
            ".INI" => (into, at, optional) => into.AddIniFile(at, optional, reloadOnChange),
            ".ENV" => throw new ArgumentException(
                $"'{path}' is an environment file: it is read by the process it starts (docker run --env-file, systemd's EnvironmentFile), "
                + "not as a file. Set its variables, and they are read over the configuration", nameof(path)),
            _ => throw new ArgumentException($"'{path}': the extension says no format; a configuration is .yaml, .yml, .json or .ini, or a key-per-file directory", nameof(path)),
        };
    }

    /// <summary>
    /// <b>Read a Fathom configuration file</b> into a root of its own, with what is laid over it
    /// (<see cref="AddFathomConfiguration"/>) — what the CLI's <c>--config</c> and the module's <c>-Path</c> read. A file that
    /// does not parse is refused; one saved broken later is not thrown on the watcher, and reloads to nothing, so a context
    /// following it keeps its last good configuration and says so.
    /// </summary>
    /// <param name="path">The file, or a key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved.</param>
    /// <exception cref="InvalidDataException">The file holds no <c>Fathom</c> section, or does not parse.</exception>
    /// <exception cref="FileNotFoundException">The file is not there.</exception>
    public static IConfigurationRoot Read(string path, bool reloadOnChange = true)
    {
        bool loaded = false;
        IConfigurationRoot root = new ConfigurationBuilder()
            .SetFileLoadExceptionHandler(failure => failure.Ignore = loaded)
            .AddFathomConfiguration(path, reloadOnChange)
            .Build();
        loaded = true;

        // A file with no Fathom: at its root is not a configuration that says nothing; it is not a configuration. Refused
        // naming the file and what its root does hold -- the file's own keys, not the environment's -- rather than read
        // as an empty context, an empty tree that looks like a working one.
        if (!root.GetSection(FathomConfiguration.Section).Exists())
        {
            string[] found = [.. root.Providers.First().GetChildKeys([], null).Distinct(StringComparer.OrdinalIgnoreCase)];
            throw new InvalidDataException(
                $"'{path}' has no '{FathomConfiguration.Section}:' section at its root, so it describes no context"
                + (found.Length == 0 ? " (the file is empty)" : $" (its root holds: {string.Join(", ", found)})")
                + $"; put the configuration under '{FathomConfiguration.Section}:'");
        }

        return root;
    }

    // The host's own word for which environment this is.
    private static string EnvironmentName
        => Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is { Length: > 0 } dotnet ? dotnet
            : Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is { Length: > 0 } aspnet ? aspnet
            : "Production";
}
