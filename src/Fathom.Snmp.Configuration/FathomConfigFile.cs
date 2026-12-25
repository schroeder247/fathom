// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.KeyPerFile;
using Microsoft.Extensions.FileProviders;

namespace Fathom;

/// <summary>
/// <b>The one way a config file is read</b> (CONVENTIONS §2b) — the sources a host lays over its own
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
public static class FathomConfigFile
{
    private static readonly string[] DefaultNames = ["fathom.yaml", "fathom.yml", "fathom.json"];

    /// <summary>
    /// <b>The folder a user's own config is kept in</b>, the one the command line and the PowerShell module both look in:
    /// <c>fathom-snmp</c> in the platform's config folder — <c>~/.config</c> on Linux, <c>~/Library/Application Support</c>
    /// on macOS, <c>%APPDATA%</c> on Windows — as the MIB cache is <c>fathom-snmp</c> in its data folder.
    /// </summary>
    public static string UserFolder
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "fathom-snmp");

    /// <summary>The config a folder holds: its <c>fathom.yaml</c>, else <c>fathom.yml</c>, else <c>fathom.json</c>, else none.</summary>
    /// <param name="folder">The folder, <see cref="UserFolder"/> most often.</param>
    public static string? InFolder(string folder)
        => DefaultNames.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    /// <summary>
    /// <b>Write a config file whole or not at all</b>: beside itself first and then renamed over, so a full disk or a kill
    /// leaves the old one as it was, and whoever follows it never reads half of one. A link is written through, not replaced.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="text">What it is to say.</param>
    /// <param name="secret">
    /// Whether it holds credentials: then it is its owner's alone on a system with modes (<c>0600</c>), created so, however the
    /// umask is set and whether or not it was there before. Otherwise a file that is there keeps the mode it has. On Windows a
    /// file takes its folder's permissions, which in a user's profile are the user's.
    /// </param>
    public static void Write(string path, string text, bool secret)
    {
        // Through a link to the file it names: renaming over the link would leave a file in its place.
        string whole = File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is { } linked ? linked.FullName : Path.GetFullPath(path);
        string staging = Path.Combine(Path.GetDirectoryName(whole)!, $".{Path.GetFileName(whole)}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            if (secret) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            else if (File.Exists(whole)) options.UnixCreateMode = File.GetUnixFileMode(whole);
        }

        try
        {
            using (var stream = new FileStream(staging, options))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            File.Move(staging, whole, overwrite: true);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
    }

    /// <summary>
    /// <b>Add a Fathom config file and what is laid over it</b>, in that order, to any builder — a host's included,
    /// after its own sources.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="path">The file, or a key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved — on, as a host's are.</param>
    /// <exception cref="ArgumentException">The path is an environment file, or its extension names no format.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the folder's file provider is handed to the FileProviders source added after the files, which disposes it with the config")]
    public static IConfigurationBuilder AddFathomConfig(this IConfigurationBuilder builder, string path, bool reloadOnChange = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(path);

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

        // The provider each format's file is read by, required or optional, from the folder's file provider.
        Action<IConfigurationBuilder, IFileProvider, string, bool> Format(string file) => Path.GetExtension(file).ToUpperInvariant() switch
        {
            ".YAML" or ".YML" => (into, files, at, optional) => into.AddYamlFile(files, at, optional, reloadOnChange),
            ".JSON" => (into, files, at, optional) => into.AddJsonFile(files, at, optional, reloadOnChange),
            ".INI" => (into, files, at, optional) => into.AddIniFile(files, at, optional, reloadOnChange),
            ".ENV" => throw new ArgumentException(
                $"'{path}' is an environment file: it is read by the process it starts (docker run --env-file, systemd's EnvironmentFile), "
                + "not as a file. Set its variables, and they are read over the config", nameof(path)),
            _ => throw new ArgumentException($"'{path}': the extension says no format; a config is .yaml, .yml, .json or .ini, or a key-per-file directory", nameof(path)),
        };
    }

    /// <summary>
    /// <b>Read a Fathom config file</b> into a root of its own, with what is laid over it
    /// (<see cref="AddFathomConfig"/>) — what the CLI's <c>--config</c> and the module's <c>-Path</c> read. A file that
    /// does not parse is refused; one saved broken later is not thrown on the watcher, and reloads to nothing, so a host
    /// following it keeps its last good config and says so. Dispose the root to stop following the files: that
    /// releases their watchers.
    /// </summary>
    /// <param name="path">The file, or a key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved.</param>
    /// <exception cref="InvalidDataException">The file holds no <c>Fathom</c> section, or does not parse.</exception>
    /// <exception cref="FileNotFoundException">The file is not there.</exception>
    public static IConfigurationRoot Read(string path, bool reloadOnChange = true)
    {
        bool loaded = false;
        IConfigurationBuilder builder = new ConfigurationBuilder()
            .SetFileLoadExceptionHandler(failure => failure.Ignore = loaded)
            .AddFathomConfig(path, reloadOnChange);
        IConfigurationRoot root;
        try
        {
            root = builder.Build();
        }
        catch (InvalidDataException unread) when (unread.InnerException is not null)
        {
            foreach (FileProviders files in builder.Sources.OfType<FileProviders>()) files.Release();   // a file that does not parse is not followed
            // The framework's own words name the file and nothing else ("Failed to load config from file"); the reason,
            // with its line and column, is the parser's, beneath it (beta CFG-006, NET-015, SEC-013).
            throw new InvalidDataException($"'{path}' does not parse: {Reason(unread)}", unread);
        }
        catch
        {
            foreach (FileProviders files in builder.Sources.OfType<FileProviders>()) files.Release();   // a file that does not parse is not followed
            throw;
        }

        loaded = true;

        // A file with no Fathom: at its root is not a config that says nothing; it is not a config. Refused
        // naming the file and what its root does hold -- the file's own keys, not the environment's -- rather than read
        // as an empty host, an empty tree that looks like a working one.
        if (!root.GetSection(FathomConfig.Section).Exists())
        {
            string[] found = [.. root.Providers.First().GetChildKeys([], null).Distinct(StringComparer.OrdinalIgnoreCase)];
            (root as IDisposable)?.Dispose();                                             // its watchers with it
            throw new InvalidDataException(
                $"'{path}' has no '{FathomConfig.Section}:' section at its root, so it describes no host"
                + (found.Length == 0 ? " (the file is empty)" : $" (its root holds: {string.Join(", ", found)})")
                + $"; put the config under '{FathomConfig.Section}:'");
        }

        return root;
    }

    /// <summary>
    /// What a file that would not load says is wrong with it: the parser's own message beneath the framework's, every
    /// layer of it that adds something (JSON's says where in a second exception under its first).
    /// </summary>
    /// <param name="failure">What loading the file threw.</param>
    public static string Reason(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var said = new List<string>();
        for (Exception? layer = failure is InvalidDataException { InnerException: { } inner } ? inner : failure; layer is not null; layer = layer.InnerException)
            if (layer.Message.TrimEnd('.') is { Length: > 0 } message && !said.Exists(earlier => earlier.Contains(message, StringComparison.Ordinal))) said.Add(message);
        return string.Join(": ", said);
    }

    // The host's own word for which environment this is.
    private static string EnvironmentName
        => Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is { Length: > 0 } dotnet ? dotnet
            : Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is { Length: > 0 } aspnet ? aspnet
            : "Production";

    /// <summary>
    /// <b>The file providers a config's file sources read through, released with it.</b> A source keeps the file
    /// provider it is given or resolves, and disposing the config disposes the source's provider but never that
    /// file provider -- so its watcher, an inotify instance on Linux, where a user has 128, would follow the file for the
    /// life of the process. Added after the sources it holds the providers of; it holds no keys. Every config built
    /// from the sources reads through the same file providers -- a builder built twice, a host's
    /// <see cref="ConfigurationManager"/> rebuilding every provider when its sources change and disposing the old ones
    /// after -- so they are released when the last config over them is disposed.
    /// </summary>
    private sealed class FileProviders(IDisposable[] files) : IConfigurationSource
    {
        private int _configurations;

        public IConfigurationProvider Build(IConfigurationBuilder builder)
        {
            Interlocked.Increment(ref _configurations);
            return new Owner(this);
        }

        // Release them now: no config was built over them, or none is left.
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
