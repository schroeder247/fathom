// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The running configuration, and where each value came from.</b> A context answers two questions an operator
/// asks of a deployment that does not do what they expected: which value is in force for this key, and who said
/// it (a file, the environment, a write in place, a default); and for one target, which level of the tree — or
/// which policy — settled each of its words. Neither answer ever carries a secret.
/// </summary>
public sealed class EffectiveConfigurationTests
{
    private static readonly string[] Secrets = ["file-s3cret", "row-s3cret", "auth-s3cret-pass"];

    private static string File(string json)
    {
        string folder = Path.Combine(Path.GetTempPath(), $"fathom-effective-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "fathom.json");
        System.IO.File.WriteAllText(path, json);
        return path;
    }

    /// <summary>
    /// A file, environment variables over it, and a key written in place over both: every effective key names
    /// the one that supplied it, and the secret the file holds is withheld.
    /// </summary>
    [Fact]
    public async Task Every_effective_key_names_the_source_that_supplied_it()
    {
        string path = File("""
            { "Fathom": { "Environments": { "lab": {
                "Interval": "00:00:10", "Timeout": "00:00:05", "Community": "file-s3cret",
                "Targets": [ { "Name": "core-1", "Address": "10.0.0.1" } ] } } } }
            """);
        string prefix = $"FATHOMTEST{Guid.NewGuid():N}_";
        Environment.SetEnvironmentVariable($"{prefix}Fathom__Environments__lab__Timeout", "00:00:02");
        try
        {
            IConfigurationRoot root = new ConfigurationBuilder().AddJsonFile(path).AddEnvironmentVariables(prefix).Build();
            await using FathomContext context = FathomContext.From(root);
            context.Set("Environments:lab:Retries", 4);

            Dictionary<string, FathomEffectiveValue> keys = context.GetEffectiveConfiguration().ToDictionary(entry => entry.Key, StringComparer.OrdinalIgnoreCase);

            Assert.Equal(("00:00:10", $"file {path}"), (keys["Environments:lab:Interval"].Value, keys["Environments:lab:Interval"].Source));
            Assert.Equal(("00:00:02", "environment variables"), (keys["Environments:lab:Timeout"].Value, keys["Environments:lab:Timeout"].Source));
            Assert.Equal(("4", "set in place"), (keys["Environments:lab:Retries"].Value, keys["Environments:lab:Retries"].Source));
            Assert.Equal("***", keys["Environments:lab:Community"].Value);
            Assert.DoesNotContain(keys.Values, entry => Secrets.Any(secret => entry.Value?.Contains(secret, StringComparison.Ordinal) == true));
        }
        finally
        {
            Environment.SetEnvironmentVariable($"{prefix}Fathom__Environments__lab__Timeout", null);
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>A key nobody said but the graph holds is in force too, and its source is the default.</summary>
    [Fact]
    public async Task A_value_nobody_said_is_named_a_default()
    {
        await using FathomContext context = FathomContext.From(new Hashtable
        {
            ["Policies"] = new Hashtable { ["core"] = new Hashtable { ["When"] = "Tag(\"role\") == \"core\"", ["Set"] = new Hashtable { ["Interval"] = "00:00:30" } } },
            ["Environments"] = new Hashtable { ["lab"] = new Hashtable { ["Policies"] = new object[] { "core" } } },
        });

        FathomEffectiveValue effect = Assert.Single(context.GetEffectiveConfiguration(), entry => entry.Key == "Policies:core:Effect");

        Assert.Equal(("Modify", "default"), (effect.Value, effect.Source));
    }

    /// <summary>A context made from a graph, a dictionary or a hashtable names that as its source.</summary>
    [Fact]
    public async Task A_configuration_given_in_code_is_named_so()
    {
        await using FathomContext context = FathomContext.From(new Hashtable { ["Environments"] = new Hashtable { ["lab"] = new Hashtable { ["Interval"] = "00:00:30" } } });

        FathomEffectiveValue interval = Assert.Single(context.GetEffectiveConfiguration(), entry => entry.Key == "Environments:lab:Interval");

        Assert.Equal("code", interval.Source);
    }

    /// <summary>
    /// <b>One target's settled words, each with the level that settled it.</b> The environment says the interval
    /// and a timeout; a scope says a nearer timeout and the community; the row says its retries and a tag; one
    /// policy appends a tag and another modifies the page size. Every word names where it came from, and a word
    /// nobody said is the default.
    /// </summary>
    [Fact]
    public async Task A_targets_settled_words_name_their_origin_in_the_cascade()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromSeconds(10)).WithTimeout(TimeSpan.FromSeconds(5))
                .Assign("lldp", "pages")
                .Scope("dc-a", scope => scope
                    .WithTimeout(TimeSpan.FromSeconds(2)).WithCommunity("row-s3cret")
                    .Target("core-1", "10.0.0.1", row => row.WithRetries(4).WithTags("role=core"))))
            .Policy("lldp", p => p.Where("Tag(\"role\") == \"core\"").Append(add => add.WithTags("lldp=yes")))
            .Policy("pages", p => p.Where("Tag(\"role\") == \"core\"").Modify(set => set.WithMaxRepetitions(7))));

        Dictionary<string, FathomEffectiveSetting> words = context.GetEffectiveSettings("core-1").ToDictionary(setting => setting.Setting, StringComparer.Ordinal);

        Assert.Equal(("00:00:02", "scope lab/dc-a"), (words["Timeout"].Value, words["Timeout"].Origin));
        Assert.Equal(("***", "scope lab/dc-a"), (words["Community"].Value, words["Community"].Origin));
        Assert.Equal(("4", "target row"), (words["Retries"].Value, words["Retries"].Origin));
        Assert.Equal(("00:00:10", "environment lab"), (words["Interval"].Value, words["Interval"].Origin));
        Assert.Equal(("7", "policy pages"), (words["MaxRepetitions"].Value, words["MaxRepetitions"].Origin));
        Assert.Equal(("core", "target row"), (words["Tags:role"].Value, words["Tags:role"].Origin));
        Assert.Equal(("yes", "policy lldp"), (words["Tags:lldp"].Value, words["Tags:lldp"].Origin));
        Assert.Equal("default", words["Version"].Origin);
        Assert.Equal("default", words["Deadline"].Origin);
        Assert.Contains("Policies:pages", words.Keys);
    }

    /// <summary>
    /// A target nobody declared but a sweep found is settled too, as the running tree settles it: its address and the
    /// words its Discover block gives name the discovery, and the levels above it name themselves as for any row.
    /// </summary>
    [Fact]
    public async Task A_discovered_target_is_settled_with_the_discovery_as_its_origin()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab
            .WithTimeout(TimeSpan.FromSeconds(5))
            .Scope("branch", branch => branch.Discover("10.99.7.0/30", d => { d.Community = "sweep-s3cret"; d.WithTags("candidate"); }))));
        await context.StartAsync();
        Assert.True(await Eventually.TrueAsync(() => context.Environments.Targets.Count == 2), "the sweep did not resolve");

        Dictionary<string, FathomEffectiveSetting> words = context.GetEffectiveSettings("10.99.7.1").ToDictionary(setting => setting.Setting, StringComparer.Ordinal);

        Assert.Equal("lab/branch/10.99.7.1", words["Path"].Value);
        Assert.Equal("discovery 10.99.7.0/30", words["Address"].Origin);
        Assert.Equal(("***", "discovery 10.99.7.0/30"), (words["Community"].Value, words["Community"].Origin));
        Assert.Equal(("00:00:05", "environment lab"), (words["Timeout"].Value, words["Timeout"].Origin));
        Assert.Equal("discovery 10.99.7.0/30", words["Tags:candidate"].Origin);
        await context.StopAsync();
    }

    /// <summary>A target nobody declares is refused naming the ones that are.</summary>
    [Fact]
    public async Task A_target_nobody_declares_is_refused_naming_the_declared_ones()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", "10.0.0.1")));

        KeyNotFoundException refused = Assert.Throws<KeyNotFoundException>(() => context.GetEffectiveSettings("core-9"));

        Assert.Contains("core-1", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Neither view carries a secret: not a community, not a USM passphrase, at any level.</summary>
    [Fact]
    public async Task No_secret_leaves_in_either_view()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .AddUser("ops", Fathom.Snmp.AuthProtocol.HmacSha1, "auth-s3cret-pass")
            .Environment("lab", lab => lab.WithCommunity("file-s3cret").Target("core-1", "10.0.0.1", row => row.WithCommunity("row-s3cret")))
            .Agent("sim", agent => agent.WithBind("127.0.0.1:0").WithWriteCommunity("row-s3cret")));

        IEnumerable<string?> seen = [
            .. context.GetEffectiveConfiguration().Select(entry => entry.Value),
            .. context.GetEffectiveSettings("core-1").Select(setting => setting.Value),
        ];

        Assert.DoesNotContain(seen, value => Secrets.Any(secret => value?.Contains(secret, StringComparison.Ordinal) == true));
    }
}
