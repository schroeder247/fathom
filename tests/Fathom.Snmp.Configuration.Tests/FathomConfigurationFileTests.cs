// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Ini;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Configuration.KeyPerFile;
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
public sealed class FathomConfigurationFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-file-").FullName;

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

        IConfigurationRoot root = FathomConfigurationFile.Read(file);
        IConfigurationSection lab = root.GetSection("Fathom:Environments:lab");

        Assert.Equal(("00:00:10", "00:00:02", "3", "from-credentials"), (lab["Interval"], lab["Timeout"], lab["Retries"], lab["Community"]));
        Assert.Equal([typeof(YamlConfigurationProvider), typeof(YamlConfigurationProvider), typeof(EnvironmentVariablesConfigurationProvider), typeof(KeyPerFileConfigurationProvider)],
            root.Providers.Select(provider => provider.GetType()));
    }

    [Fact]
    public void Every_file_is_followed_unless_the_caller_says_otherwise()
    {
        string file = Write("fathom.yaml", "Fathom: { Watches: { system: { Objects: [ sysName ] } } }\n");
        string credentials = Directory.CreateDirectory(Path.Combine(_folder, "credentials")).FullName;
        Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", credentials);

        IList<IConfigurationSource> followed = new ConfigurationBuilder().AddFathomConfiguration(file).Sources;
        Assert.All(followed.OfType<FileConfigurationSource>(), source => Assert.True(source.ReloadOnChange));
        Assert.True(followed.OfType<KeyPerFileConfigurationSource>().Single().ReloadOnChange);

        IList<IConfigurationSource> once = new ConfigurationBuilder().AddFathomConfiguration(file, reloadOnChange: false).Sources;
        Assert.All(once.OfType<FileConfigurationSource>(), source => Assert.False(source.ReloadOnChange));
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
            IConfigurationRoot root = FathomConfigurationFile.Read(path);
            Assert.IsType(provider, root.Providers.First());
            Assert.Equal("sysName", root["Fathom:Watches:system:Objects:0"]);
        }

        Assert.Contains("environment file", Assert.Throws<ArgumentException>(() => new ConfigurationBuilder().AddFathomConfiguration(Write("fathom.env", "Fathom__Watches__system__Objects__0=sysName\n"))).Message, StringComparison.Ordinal);
        Assert.Contains("no format", Assert.Throws<ArgumentException>(() => new ConfigurationBuilder().AddFathomConfiguration(Write("fathom.txt", ""))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_without_its_root_is_refused_naming_what_it_holds()
    {
        string file = Write("fathom.yaml", "Environments:\n  lab: { Targets: [ { Name: core-1, Address: 10.0.0.1 } ] }\n");

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => FathomConfigurationFile.Read(file));

        Assert.Contains("its root holds: Environments", refused.Message, StringComparison.Ordinal);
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
        IConfigurationRoot root = FathomConfigurationFile.Read(file);

        File.WriteAllText(file, "Fathom: { Watches: [ broken\n");
        root.Reload();

        Assert.Equal("sysName", root["Fathom:Watches:system:Objects:0"]);                        // the last good, kept
        Assert.Throws<InvalidDataException>(() => FathomConfigurationFile.Read(file));
    }
}
