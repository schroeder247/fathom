// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Ini;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Configuration.KeyPerFile;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace Fathom.Configuration.Tests;

[CollectionDefinition(nameof(ProcessEnvironment), DisableParallelization = true)]
public sealed class ProcessEnvironment;

/// <summary>
/// <b>One way to read a configuration file, a host's</b> (CONVENTIONS §2b): the file, its environment's overlay, the
/// environment's variables and the credentials directory, farthest to closest, each by the framework's own provider and
/// each followed as it changes — so the CLI, the module and a host read one file the same way.
/// </summary>
[Collection(nameof(ProcessEnvironment))]
public sealed class FathomConfigFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-file-").FullName;

    // Whether a folder's file provider was disposed, its watcher with it. .NET 10's refuses Watch once disposed; .NET 11's
    // hands back an inert token instead (a change fires neither), so the one sign both runtimes give is the provider's own.
    private static bool Released(IFileProvider provider) =>
        typeof(PhysicalFileProvider).GetField("_disposed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(provider) is true;

    public void Dispose()
    {
        foreach (string name in (string[])["DOTNET_ENVIRONMENT", "CREDENTIALS_DIRECTORY", "Fathom__Environments__lab__Retries"])
            Environment.SetEnvironmentVariable(name, null);
        Directory.Delete(_folder, recursive: true);
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Every_source_is_laid_farthest_to_closest()
    {
        string file = Write("fathom.yaml", "Fathom:\n  Environments:\n    lab:\n      Interval: 00:00:10\n      Timeout: 00:00:01\n      Retries: 1\n      Community: from-file\n");
        Write("fathom.Staging.yaml", "Fathom:\n  Environments:\n    lab:\n      Timeout: 00:00:02\n");
        string credentials = Directory.CreateDirectory(Path.Combine(_folder, "credentials")).FullName;
        File.WriteAllText(Path.Combine(credentials, "Fathom__Environments__lab__Community"), "from-credentials");
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Staging");
        Environment.SetEnvironmentVariable("Fathom__Environments__lab__Retries", "3");
        Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", credentials);

        IConfigurationRoot root = FathomConfigFile.Read(file);
        IConfigurationSection lab = root.GetSection("Fathom:Environments:lab");

        Assert.Equal(("00:00:10", "00:00:02", "3", "from-credentials"), (lab["Interval"], lab["Timeout"], lab["Retries"], lab["Community"]));
        Assert.Equal([typeof(YamlConfigurationProvider), typeof(YamlConfigurationProvider), typeof(EnvironmentVariablesConfigurationProvider), typeof(KeyPerFileConfigurationProvider)],
            root.Providers.Take(4).Select(provider => provider.GetType()));
        // And last, holding no key, what releases the files' providers with the configuration.
        Assert.Empty(root.Providers.Skip(4).Single().GetChildKeys([], null));
    }

    [Fact]
    public void A_file_and_its_overlay_are_followed_through_one_file_provider()
    {
        string file = Write("fathom.yaml", "Fathom:\n  Watches:\n    system:\n      Objects: [ sysName ]\n");
        Write("fathom.Production.yaml", "Fathom:\n  Watches:\n    system:\n      Interval: 00:00:30\n");

        IConfigurationRoot root = FathomConfigFile.Read(file);
        try
        {
            // One folder, one provider, one watcher: an inotify instance on Linux, where a user has 128.
            IFileProvider[] providers = [.. root.Providers.OfType<FileConfigurationProvider>().Select(provider => provider.Source.FileProvider!)];
            Assert.Equal(2, providers.Length);
            Assert.Same(providers[0], providers[1]);
            Assert.Equal("00:00:30", root["Fathom:Watches:system:Interval"]);
        }
        finally
        {
            ((IDisposable)root).Dispose();
        }
    }

    [Fact]
    public void Disposing_the_configuration_stops_following_its_files()
    {
        string file = Write("fathom.yaml", "Fathom:\n  Watches:\n    system:\n      Objects: [ sysName ]\n");
        string credentials = Directory.CreateDirectory(Path.Combine(_folder, "credentials")).FullName;
        Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", credentials);

        IConfigurationBuilder builder = new ConfigurationBuilder().AddFathomConfig(file);
        IFileProvider[] followed =
        [
            .. builder.Sources.Select(source => source switch
            {
                FileConfigurationSource each => each.FileProvider,
                KeyPerFileConfigurationSource directory => directory.FileProvider,
                _ => null,
            }).OfType<IFileProvider>().Distinct(),
        ];
        Assert.Equal(2, followed.Length);                                                // the file's folder, and the credentials directory
        IConfigurationRoot root = builder.Build();
        Assert.All(followed, provider => provider.Watch("fathom.yaml"));                 // followed while the configuration lives

        ((IDisposable)root).Dispose();

        // The framework disposes a source's provider but not its file provider, whose watcher would follow the folder for
        // the life of the process; the configuration releases them with it.
        Assert.All(followed, provider => Assert.True(Released(provider)));
    }

    [Fact]
    public void Every_file_is_followed_unless_the_caller_says_otherwise()
    {
        string file = Write("fathom.yaml", "Fathom: { Watches: { system: { Objects: [ sysName ] } } }\n");
        string credentials = Directory.CreateDirectory(Path.Combine(_folder, "credentials")).FullName;
        Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", credentials);

        IList<IConfigurationSource> followed = new ConfigurationBuilder().AddFathomConfig(file).Sources;
        Assert.All(followed.OfType<FileConfigurationSource>(), source => Assert.True(source.ReloadOnChange));
        Assert.True(followed.OfType<KeyPerFileConfigurationSource>().Single().ReloadOnChange);

        IList<IConfigurationSource> once = new ConfigurationBuilder().AddFathomConfig(file, reloadOnChange: false).Sources;
        Assert.All(once.OfType<FileConfigurationSource>(), source => Assert.False(source.ReloadOnChange));
    }

    /// <summary>
    /// A configuration built twice from one builder, or rebuilt -- as a host's <see cref="ConfigurationManager"/> rebuilds
    /// every provider when its sources change, and disposes the old ones after -- reads through the same file providers, so
    /// they are released when the last configuration built over them is, not the first.
    /// </summary>
    [Fact]
    public void The_files_are_followed_until_the_last_configuration_over_them_is_disposed()
    {
        string file = Write("fathom.yaml", "Fathom:\n  Watches:\n    system:\n      Objects: [ sysName ]\n");

        IConfigurationBuilder builder = new ConfigurationBuilder().AddFathomConfig(file);
        IFileProvider followed = builder.Sources.OfType<FileConfigurationSource>().First().FileProvider!;
        IConfigurationRoot first = builder.Build(), second = builder.Build();
        ((IDisposable)first).Dispose();
        followed.Watch("fathom.yaml");                                                   // the second still follows it
        ((IDisposable)second).Dispose();
        Assert.True(Released(followed));

        using var host = new ConfigurationManager();
        host.AddFathomConfig(file);
        IFileProvider hosts = host.Sources.OfType<FileConfigurationSource>().First().FileProvider!;
        host.Sources.Insert(0, new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource());   // every provider rebuilt
        hosts.Watch("fathom.yaml");
        Assert.Equal("sysName", host["Fathom:Watches:system:Objects:0"]);
    }

    [Fact]
    public void Each_format_is_read_by_its_own_provider()
    {
        string json = Write("fathom.json", """{ "Fathom": { "Watches": { "system": { "Objects": [ "sysName" ] } } } }""");
        string ini = Write("fathom.ini", "[Fathom:Watches:system:Objects]\n0=sysName\n");
        string directory = Directory.CreateDirectory(Path.Combine(_folder, "keys")).FullName;
        File.WriteAllText(Path.Combine(directory, "Fathom__Watches__system__Objects__0"), "sysName");

        foreach ((string path, Type provider) in new[] { (json, typeof(JsonConfigurationProvider)), (ini, typeof(IniConfigurationProvider)), (directory, typeof(KeyPerFileConfigurationProvider)) })
        {
            IConfigurationRoot root = FathomConfigFile.Read(path);
            Assert.IsType(provider, root.Providers.First());
            Assert.Equal("sysName", root["Fathom:Watches:system:Objects:0"]);
        }

        Assert.Contains("environment file", Assert.Throws<ArgumentException>(() => new ConfigurationBuilder().AddFathomConfig(Write("fathom.env", "Fathom__Watches__system__Objects__0=sysName\n"))).Message, StringComparison.Ordinal);
        Assert.Contains("no format", Assert.Throws<ArgumentException>(() => new ConfigurationBuilder().AddFathomConfig(Write("fathom.txt", ""))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_without_its_root_is_refused_naming_what_it_holds()
    {
        string file = Write("fathom.yaml", "Environments:\n  lab: { Targets: { core-1: { Address: 10.0.0.1 } } }\n");

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => FathomConfigFile.Read(file));

        Assert.Contains("its root holds: Environments", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A file that does not parse is refused with the parser's reason and where, not the framework's "Failed to load
    /// configuration from file" alone (beta CFG-006, NET-015, SEC-013): the CLI and the module print this message.
    /// </summary>
    [Theory]
    [InlineData("fathom.yaml", "Fathom:\n  Environments:\n    lab:\n      Targets:\n        core-1: { Address: 10.0.0.1 }\n        core-1: { Address: 10.0.0.2 }\n", "line 6")]
    [InlineData("fathom.yaml", "Fathom:\n\tEnvironments: {}\n", "line 2")]
    [InlineData("fathom.json", "{ \"Fathom\": { \"Environments\": [ }\n", "LineNumber: 0")]
    public void A_file_that_does_not_parse_is_refused_saying_why_and_where(string name, string text, string where)
    {
        string file = Write(name, text);

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => FathomConfigFile.Read(file));

        Assert.Contains($"'{file}' does not parse: ", refused.Message, StringComparison.Ordinal);
        Assert.True(refused.Message.Contains(where, StringComparison.Ordinal), refused.Message);
    }

    /// <summary>
    /// A file that does not parse is refused; one saved broken after it was read is not thrown — not on the watcher's
    /// thread, which would end the process, and not on a reload asked for — and a context following it keeps its last
    /// good configuration and says so.
    /// </summary>
    [Fact]
    public void A_broken_save_after_the_first_read_is_not_thrown()
    {
        string file = Write("fathom.yaml", "Fathom: { Watches: { system: { Objects: [ sysName ] } } }\n");
        IConfigurationRoot root = FathomConfigFile.Read(file);

        File.WriteAllText(file, "Fathom: { Watches: [ broken\n");
        root.Reload();

        Assert.Equal("sysName", root["Fathom:Watches:system:Objects:0"]);                        // the last good, kept
        Assert.Throws<InvalidDataException>(() => FathomConfigFile.Read(file));
    }

    /// <summary>
    /// <b>One folder, whichever shell asks.</b> The command line and the PowerShell module looked in two, so a config kept
    /// for one was not there for the other; both now ask here, and take <c>fathom.yaml</c> before <c>fathom.json</c>.
    /// </summary>
    [Fact]
    public void The_users_folder_is_one_and_its_yaml_is_taken_first()
    {
        Assert.Equal("fathom-snmp", Path.GetFileName(FathomConfigFile.UserFolder));

        string json = Write("fathom.json", "{}");
        string folder = Path.GetDirectoryName(json)!;
        Assert.Equal(json, FathomConfigFile.InFolder(folder));
        string yaml = Write("fathom.yaml", "Fathom: {}\n");
        Assert.Equal(yaml, FathomConfigFile.InFolder(folder));
        Assert.Null(FathomConfigFile.InFolder(Path.Combine(folder, "absent")));
    }
}
