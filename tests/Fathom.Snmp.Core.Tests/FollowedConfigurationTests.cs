// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A followed config keeps its last good self live (M8).</b> A host built over a live config -- a
/// followed file -- takes each saved change only when the config would then validate. A bad edit
/// (<c>Interval: banana</c>) leaves the last good config running, says what is wrong naming the key, and
/// the next good save is taken. A config that goes empty -- its file deleted, unreadable, or without a
/// <c>Fathom</c> root -- is a lost config, not an order to drop every target: the last good one stays.
/// </summary>
/// <remarks>
/// The config here is a dictionary held by its own provider, edited and then reloaded with the framework's
/// own <c>Reload()</c>: the path a saved file takes, without a file watcher's timing in the test.
/// </remarks>
public sealed class FollowedConfigurationTests
{
    private static Dictionary<string, object?> Lab(object interval) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Environments"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["lab"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Interval"] = interval,
                ["Targets"] = new Dictionary<string, object?> { ["core-1"] = new Dictionary<string, object?> { ["Address"] = "10.0.0.1" } },
            },
        },
    };

    private sealed class Followed : IAsyncDisposable
    {
        public required Dictionary<string, object?> File { get; init; }
        public required IConfigurationRoot Root { get; init; }
        public required FathomHost Context { get; init; }
        public required FakeLogCollector Log { get; init; }

        public void Save(Dictionary<string, object?>? configuration)
        {
            File.Clear();
            if (configuration is not null) File["Fathom"] = configuration;
            Root.Reload();
        }

        public async ValueTask DisposeAsync() => await Context.DisposeAsync();
    }

    private static Followed Follow(Dictionary<string, object?> configuration)
    {
        var file = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Fathom"] = configuration };
        IConfigurationRoot root = new ConfigurationBuilder().Add(new FathomConfigSource(file)).Build();
        FathomHost fathom = FathomHost.From(root.GetSection("Fathom"), services => services.AddLogging(logging => logging.AddFakeLogging()));
        return new Followed { File = file, Root = root, Context = fathom, Log = fathom.Services.GetRequiredService<FakeLogCollector>() };
    }

    [Fact]
    public async Task An_invalid_edit_keeps_the_last_good_configuration_live_and_says_which_key()
    {
        await using Followed followed = Follow(Lab("00:00:05"));

        followed.Save(Lab("banana"));

        Assert.Equal(TimeSpan.FromSeconds(5), followed.Context.Options.Environments["lab"].Interval);   // the last good config
        Assert.Equal("core-1", followed.Context.Environments.Targets["core-1"].Target.Name);
        Assert.Contains("Environments:lab:Interval", followed.Context.ConfigError?.Message, StringComparison.Ordinal);
        FakeLogRecord said = Assert.Single(followed.Log.GetSnapshot(), record => record.Id.Id == 1027);
        Assert.Equal(LogLevel.Warning, said.Level);
        Assert.Contains("Environments:lab:Interval", said.Message, StringComparison.Ordinal);
    }

    /// <summary>What binds can still name a user nobody declares: taken, the tree stopped following anything (beta PSX-019).</summary>
    [Fact]
    public async Task An_edit_the_tree_could_not_follow_is_refused_and_so_is_the_same_write()
    {
        await using Followed followed = Follow(Lab("00:00:05"));
        Dictionary<string, object?> edited = Lab("00:00:07");
        ((Dictionary<string, object?>)((Dictionary<string, object?>)edited["Environments"]!)["lab"]!)["User"] = "nobody";

        followed.Save(edited);

        Assert.Contains("nobody", followed.Context.ConfigError?.Message, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(5), followed.Context.Options.Environments["lab"].Interval);
        Assert.Contains("nobody", Assert.Throws<InvalidOperationException>(() => followed.Context.Set("Environments:lab:User", "nobody")).Message, StringComparison.Ordinal);
        Assert.False(followed.Context.IsModified);
    }

    /// <summary>A key written in place that the file has changed too since is a conflict; what only one side changed is not (beta PSX-002).</summary>
    [Fact]
    public async Task A_key_both_sides_changed_is_a_conflict()
    {
        await using Followed followed = Follow(Lab("00:00:05"));
        followed.Context.Set("Environments:lab:Retries", 4);
        Assert.Empty(followed.Context.GetConflicts());
        followed.Context.Set("Environments:lab:Interval", "00:00:06");

        followed.Save(Lab("00:00:07"));
        Assert.Equal(["Environments:lab:Interval"], followed.Context.GetConflicts());

        followed.Save(Lab("00:00:06"));                                                           // the two agree again
        Assert.Empty(followed.Context.GetConflicts());
    }

    [Fact]
    public async Task A_good_save_after_a_bad_one_is_taken_and_the_error_clears()
    {
        await using Followed followed = Follow(Lab("00:00:05"));
        followed.Save(Lab("banana"));

        followed.Save(Lab("00:00:07"));

        Assert.Equal(TimeSpan.FromSeconds(7), followed.Context.Options.Environments["lab"].Interval);
        Assert.Null(followed.Context.ConfigError);
        Assert.Contains(followed.Log.GetSnapshot(), record => record.Id.Id == 1028);
    }

    /// <summary>
    /// The error is over when what mends it is in force, and not before: whoever waits for it to clear reads the new config
    /// next. A change still being announced is held here, where a slow machine held it by chance.
    /// </summary>
    [Fact]
    public async Task The_error_clears_only_once_the_good_configuration_is_in_force()
    {
        await using Followed followed = Follow(Lab("00:00:05"));
        followed.Save(Lab("banana"));
        using var announcing = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        using IDisposable _ = followed.Context.GetReloadToken().RegisterChangeCallback(_ =>
        {
            announcing.Set();
            held.Wait(TimeSpan.FromSeconds(30));
        }, null);

        Task saving = Task.Run(() => followed.Save(Lab("00:00:07")), TestContext.Current.CancellationToken);
        Assert.True(announcing.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Exception? meanwhile = followed.Context.ConfigError;
        held.Set();
        await saving;

        Assert.NotNull(meanwhile);
        Assert.Null(followed.Context.ConfigError);
        Assert.Equal(TimeSpan.FromSeconds(7), followed.Context.Options.Environments["lab"].Interval);
    }

    [Fact]
    public async Task A_configuration_that_goes_empty_keeps_its_targets_and_says_so()
    {
        await using Followed followed = Follow(Lab("00:00:05"));

        followed.Save(null);                                                                         // the file deleted: its provider reloads to nothing

        Assert.Equal("core-1", followed.Context.Environments.Targets["core-1"].Target.Name);
        Assert.NotNull(followed.Context.ConfigError);
        Assert.Contains(followed.Log.GetSnapshot(), record => record.Id.Id == 1027);
    }

    /// <summary>
    /// A file deleted under a layer that still says a key -- a <c>Fathom__…</c> environment variable, which a followed file's
    /// config reads over it -- is still a lost file. The guard asked whether the whole config went empty, so one
    /// variable made the deletion an order to drop every target: a parallel test's variable did it to another test's host.
    /// </summary>
    /// <summary>
    /// <b>A host says which files it reads.</b> Get-FathomConfig shows them, and code can ask: the file a host was
    /// made from, as a full path; none for one given in code.
    /// </summary>
    [Fact]
    public async Task A_host_names_the_files_its_configuration_is_read_from()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-followed-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            File.WriteAllText(path, "Fathom:\n  Environments:\n    lab:\n      Targets:\n      - { Name: core-1, Address: 10.0.0.1 }\n");
            IConfigurationRoot root = new ConfigurationBuilder()
                .AddYamlFile(path, optional: false, reloadOnChange: false)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Fathom:Environments:lab:Timeout"] = "00:00:07" })
                .Build();
            await using FathomHost fromFile = FathomHost.From(root);
            await using FathomHost inCode = FathomHost.From(new FathomConfig().Environment("lab", lab => lab.Scope("dc-a", scope => scope.Target("core-1", "10.0.0.1"))));

            Assert.Equal([Path.GetFullPath(path)], fromFile.Files);
            Assert.Empty(inCode.Files);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A followed file saved so that it does not parse keeps the last good config, and says why with the parser's
    /// line, not that the file is "now empty" (beta PS-005).
    /// </summary>
    [Fact]
    public async Task A_followed_file_saved_broken_says_why_it_does_not_parse()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-followed-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            File.WriteAllText(path, "Fathom:\n  Environments:\n    lab:\n      Targets:\n      - { Name: core-1, Address: 10.0.0.1 }\n");
            bool loaded = false;
            using var root = (ConfigurationRoot)new ConfigurationBuilder()
                .SetFileLoadExceptionHandler(failure => failure.Ignore = loaded)                 // as FathomConfigFile.Read sets it
                .AddYamlFile(path, optional: false, reloadOnChange: true)
                .Build();
            loaded = true;
            await using FathomHost fathom = FathomHost.From(root);

            File.WriteAllText(path, "Fathom:\n  Environments:\n    lab:\n      Retries: [1\n");
            for (var waited = System.Diagnostics.Stopwatch.StartNew(); fathom.ConfigError is null && waited.Elapsed < TimeSpan.FromSeconds(30);)
                await Task.Delay(50, TestContext.Current.CancellationToken);

            Assert.Equal("core-1", fathom.Environments.Targets["core-1"].Target.Name);
            Assert.Contains("does not parse: Could not parse the YAML at line", fathom.ConfigError?.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("now empty", fathom.ConfigError?.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_deleted_file_keeps_its_targets_whatever_the_layers_over_it_still_say()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-followed-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            File.WriteAllText(path, "Fathom:\n  Environments:\n    lab:\n      Interval: 00:00:05\n      Targets:\n      - { Name: core-1, Address: 10.0.0.1 }\n");
            IConfigurationRoot root = new ConfigurationBuilder()
                .AddYamlFile(path, optional: true, reloadOnChange: false)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Fathom:Environments:lab:Timeout"] = "00:00:07" })   // as an environment variable says it
                .Build();
            await using FathomHost fathom = FathomHost.From(root);

            File.Delete(path);
            root.Reload();

            Assert.Equal("core-1", fathom.Environments.Targets["core-1"].Target.Name);
            Assert.Contains("now empty", fathom.ConfigError?.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_valid_edit_is_taken_as_before()
    {
        await using Followed followed = Follow(Lab("00:00:05"));

        followed.Save(Lab("00:00:09"));

        Assert.Equal(TimeSpan.FromSeconds(9), followed.Context.Options.Environments["lab"].Interval);
        Assert.Null(followed.Context.ConfigError);
    }
}
