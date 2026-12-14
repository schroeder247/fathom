// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.KeyPerFile;
using Microsoft.Extensions.FileProviders;

namespace Fathom;

/// <summary>
/// <b>The one way a configuration file is read</b> (CONVENTIONS §2b) — the sources a host lays over its own
/// <c>appsettings.json</c>, laid over a Fathom file the same way, by the framework's own providers, followed as they change.
/// Farthest to closest, the later winning each key it holds:
/// <list type="number">
/// <item>the file — YAML (<c>.yaml</c>, <c>.yml</c>), JSON (<c>.json</c>), INI (<c>.ini</c>), a format the caller adds
/// (<see cref="FathomConfigurationFileFormat"/>: the PowerShell module's <c>.psd1</c>), or a directory of one file per key;</item>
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
    private static readonly IReadOnlyDictionary<string, FathomConfigurationFileFormat> NoFormats = new Dictionary<string, FathomConfigurationFileFormat>();

    private static readonly string[] FrameworkFormats = [".yaml", ".yml", ".json"];

    /// <inheritdoc cref="AddFathomConfiguration(IConfigurationBuilder, string, bool, IReadOnlyDictionary{string, FathomConfigurationFileFormat})"/>
    public static IConfigurationBuilder AddFathomConfiguration(this IConfigurationBuilder builder, string path, bool reloadOnChange = true)
        => builder.AddFathomConfiguration(path, reloadOnChange, NoFormats);

    /// <summary>
    /// <b>Add a Fathom configuration file and what is laid over it</b>, in that order, to any builder — a host's included,
    /// after its own sources.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="path">The file, or a key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved — on, as a host's are.</param>
    /// <param name="formats">Formats beyond YAML, JSON and INI, by extension (<c>.psd1</c>), each laid over as those are.</param>
    /// <exception cref="ArgumentException">The path is an environment file, or its extension names no format.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the folder's file provider is handed to the FileProviders source added after the files, which disposes it with the configuration")]
    public static IConfigurationBuilder AddFathomConfiguration(this IConfigurationBuilder builder, string path, bool reloadOnChange, IReadOnlyDictionary<string, FathomConfigurationFileFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(formats);

        string full = Path.GetFullPath(path);
        int first = builder.Sources.Count;
        if (Directory.Exists(full))
        {
            builder.AddKeyPerFile(full, optional: false, reloadOnChange: reloadOnChange);
        }
        else
        {
            // The file and its overlay are one folder's, so one file provider reads and follows both: one watcher where a
            // provider each -- what a full path gives a source -- would be two. Its filters are the ones a full path gets.
            Action<IConfigurationBuilder, IFileProvider, string, bool> add = Format(full);
            var folder = new PhysicalFileProvider(Path.GetDirectoryName(full)!);
            add(builder, folder, Path.GetFileName(full), false);
            add(builder, folder, $"{Path.GetFileNameWithoutExtension(full)}.{EnvironmentName}{Path.GetExtension(full)}", true);
        }

        builder.AddEnvironmentVariables();
        if (Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is { Length: > 0 } credentials)
            builder.AddKeyPerFile(credentials, optional: true, reloadOnChange: reloadOnChange);
        builder.Add(new FileProviders([.. builder.Sources.Skip(first).Select(source => source switch
        {
            FileConfigurationSource file => file.FileProvider,
            KeyPerFileConfigurationSource directory => directory.FileProvider,
            _ => null,
        }).OfType<IDisposable>().Distinct()]));
        return builder;

        // The provider each format's file is read by, required or optional, from the folder's file provider: a format the
        // caller added first, then the framework's own.
        Action<IConfigurationBuilder, IFileProvider, string, bool> Format(string file)
            => formats.FirstOrDefault(added => string.Equals(added.Key, Path.GetExtension(file), StringComparison.OrdinalIgnoreCase)).Value is { } read
                ? (into, files, at, optional) => into.Add(read(files, at, optional, reloadOnChange))
                : Known(file);

        Action<IConfigurationBuilder, IFileProvider, string, bool> Known(string file) => Path.GetExtension(file).ToUpperInvariant() switch
        {
            ".YAML" or ".YML" => (into, files, at, optional) => into.AddYamlFile(files, at, optional, reloadOnChange),
            ".JSON" => (into, files, at, optional) => into.AddJsonFile(files, at, optional, reloadOnChange),
            ".INI" => (into, files, at, optional) => into.AddIniFile(files, at, optional, reloadOnChange),
            ".ENV" => throw new ArgumentException(
                $"'{path}' is an environment file: it is read by the process it starts (docker run --env-file, systemd's EnvironmentFile), "
                + "not as a file. Set its variables, and they are read over the configuration", nameof(path)),
            _ => throw new ArgumentException(
                $"'{path}': the extension says no format; a configuration is {string.Join(", ", FrameworkFormats.Concat(formats.Keys))} or .ini, or a key-per-file directory", nameof(path)),
        };
    }

    /// <summary>
    /// <b>Read a Fathom configuration file</b> into a root of its own, with what is laid over it
    /// (<see cref="AddFathomConfiguration(IConfigurationBuilder, string, bool, IReadOnlyDictionary{string, FathomConfigurationFileFormat})"/>) — what the CLI's <c>--config</c> and the module's <c>-Path</c> read. A file that
    /// does not parse is refused; one saved broken later is not thrown on the watcher, and reloads to nothing, so a context
    /// following it keeps its last good configuration and says so. Dispose the root to stop following the files: that
    /// releases their watchers.
    /// </summary>
    /// <param name="path">The file, or a key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved.</param>
    /// <exception cref="InvalidDataException">The file holds no <c>Fathom</c> section, or does not parse.</exception>
    /// <exception cref="FileNotFoundException">The file is not there.</exception>
    public static IConfigurationRoot Read(string path, bool reloadOnChange = true) => Read(path, reloadOnChange, NoFormats);

    /// <inheritdoc cref="Read(string, bool)"/>
    /// <param name="path">The file, or a key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved.</param>
    /// <param name="formats">Formats beyond YAML, JSON and INI, by extension (<c>.psd1</c>).</param>
    public static IConfigurationRoot Read(string path, bool reloadOnChange, IReadOnlyDictionary<string, FathomConfigurationFileFormat> formats)
    {
        bool loaded = false;
        IConfigurationBuilder builder = new ConfigurationBuilder()
            .SetFileLoadExceptionHandler(failure => failure.Ignore = loaded)
            .AddFathomConfiguration(path, reloadOnChange, formats);
        IConfigurationRoot root;
        try
        {
            root = builder.Build();
        }
        catch (InvalidDataException unread) when (unread.InnerException is { } reason)
        {
            // The framework says which file and keeps why beneath; a shell or a terminal shows the first line alone, so the
            // why is said with it: the line a YAML parser stopped at, the expression a data file may not hold.
            foreach (FileProviders files in builder.Sources.OfType<FileProviders>()) files.Release();
            throw new InvalidDataException($"{unread.Message.TrimEnd('.')}: {reason.Message}", unread);
        }
        catch
        {
            foreach (FileProviders files in builder.Sources.OfType<FileProviders>()) files.Release();   // a file that does not parse is not followed
            throw;
        }

        loaded = true;

        // A file with no Fathom: at its root is not a configuration that says nothing; it is not a configuration. Refused
        // naming the file and what its root does hold -- the file's own keys, not the environment's -- rather than read
        // as an empty context, an empty tree that looks like a working one.
        if (!root.GetSection(FathomConfiguration.Section).Exists())
        {
            string[] found = [.. root.Providers.First().GetChildKeys([], null).Distinct(StringComparer.OrdinalIgnoreCase)];
            (root as IDisposable)?.Dispose();                                             // its watchers with it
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

    /// <summary>
    /// <b>The file providers a configuration's file sources read through, released with it.</b> A source keeps the file
    /// provider it is given or resolves, and disposing the configuration disposes the source's provider but never that
    /// file provider -- so its watcher, an inotify instance on Linux, where a user has 128, would follow the file for the
    /// life of the process. Added after the sources it holds the providers of; it holds no keys. Every configuration built
    /// from the sources reads through the same file providers -- a builder built twice, a host's
    /// <see cref="ConfigurationManager"/> rebuilding every provider when its sources change and disposing the old ones
    /// after -- so they are released when the last configuration over them is disposed.
    /// </summary>
    private sealed class FileProviders(IDisposable[] files) : IConfigurationSource
    {
        private int _configurations;

        public IConfigurationProvider Build(IConfigurationBuilder builder)
        {
            Interlocked.Increment(ref _configurations);
            return new Owner(this);
        }

        // Release them now: no configuration was built over them, or none is left.
        public void Release()
        {
            foreach (IDisposable file in files) file.Dispose();
        }

        private sealed class Owner(FileProviders files) : ConfigurationProvider, IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0 && Interlocked.Decrement(ref files._configurations) == 0) files.Release();
            }
        }
    }
}

/// <summary>
/// <b>A configuration file format beyond the ones every face reads</b> — YAML, JSON, INI — given to
/// <see cref="FathomConfigurationFile.Read(string, bool, IReadOnlyDictionary{string, FathomConfigurationFileFormat})"/> by the
/// extension it reads, and laid over as those are: its environment's overlay beside it, the environment's variables and
/// the credentials directory over it, followed as it is saved. The PowerShell module adds PowerShell data files
/// (<c>.psd1</c>) this way, which only a host with PowerShell's parser can read.
/// </summary>
/// <param name="files">The folder's file provider, which reads and follows the file and its overlay.</param>
/// <param name="path">The file's name within the folder.</param>
/// <param name="optional">Whether the file may be absent, as the overlay may.</param>
/// <param name="reloadOnChange">Whether the file is followed as it is saved.</param>
public delegate FileConfigurationSource FathomConfigurationFileFormat(IFileProvider files, string path, bool optional, bool reloadOnChange);
