// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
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
                "Targets": { "core-1": { "Address": "10.0.0.1" } } } } } }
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

    /// <summary>
    /// A policy's cadence is enforced over a variable's own, and the read-back says the one that runs, naming the policy:
    /// the variable's 15 s was reported while the policy's 2 s polled (beta CFG-003). Both <c>InForce</c> and the
    /// effective settings answer alike.
    /// </summary>
    [Fact]
    public async Task A_cadence_a_policy_enforces_is_the_interval_the_read_back_reports()
    {
        const string Json = """
            { "Fathom": {
                "Policies": { "fast": { "Set": { "Interval": "00:00:02" } } },
                "Environments": { "lab": {
                    "Community": "hq-ro",
                    "Policies": [ "fast" ],
                    "Variables": [ { "Name": "ports", "Objects": [ "ifOperStatus" ], "Interval": "00:00:15" } ],
                    "Targets": { "t1": { "Address": "127.0.0.1:20601" } } } } } }
            """;
        await using FathomContext context = FathomContext.From(FathomConfiguration.Bind(Section(Json)));

        FathomInForce ports = Assert.Single(context.Environments.Targets["t1"].InForce, entry => entry.Name == "ports");
        FathomEffectiveSetting pulled = context.GetEffectiveSettings("t1").Single(setting => setting.Setting == "Variables:ifOperStatus");

        Assert.Equal((TimeSpan.FromSeconds(2), "policy fast"), (ports.Interval, ports.IntervalBy));
        Assert.Equal("every 00:00:02 (policy fast; the variable says every 00:00:15)", pulled.Value);
    }

    /// <summary>
    /// A policy that gives a target a user made it v3, and the read-back says so: Version names the policy rather than
    /// the default, and Community says it is not used (beta CFG-009).
    /// </summary>
    [Fact]
    public async Task A_target_a_policys_user_made_v3_says_so_in_its_version_and_community()
    {
        const string Json = """
            { "Fathom": {
                "Security": { "Users": [ { "Name": "netops", "Auth": "HmacSha256", "AuthPassword": "auth-pass-1234" } ] },
                "Policies": { "cisco-v3": { "When": "Tag(\"vendor\") == \"cisco\"", "Set": { "User": "netops" } } },
                "Environments": { "lab": {
                    "Community": "hq-ro",
                    "Policies": [ "cisco-v3" ],
                    "Targets": { "c1": { "Address": "10.0.0.1", "Tags": { "vendor": "cisco" } } } } } } }
            """;
        await using FathomContext context = FathomContext.From(FathomConfiguration.Bind(Section(Json)));

        Dictionary<string, FathomEffectiveSetting> words = context.GetEffectiveSettings("c1").ToDictionary(setting => setting.Setting, StringComparer.Ordinal);

        Assert.Equal(("V3", "policy cisco-v3"), (words["Version"].Value, words["Version"].Origin));
        Assert.Equal("not used: v3 as netops (policy cisco-v3)", words["Community"].Origin);
    }

    /// <summary>
    /// One name at two sites (beta CFG-005, CFG-017): the composition says so as a warning naming both paths, a lookup
    /// by the bare name refuses rather than answering with whichever came first, and a lookup by path still answers.
    /// </summary>
    [Fact]
    public async Task A_name_declared_at_two_sites_is_said_and_a_lookup_by_it_refuses()
    {
        const string Json = """
            { "Fathom": { "Environments": { "corp": {
                "Community": "hq-ro",
                "Scopes": {
                    "hq":  { "Targets": { "rtr-1": { "Address": "10.0.0.1" } } },
                    "nyc": { "Targets": { "rtr-1": { "Address": "10.0.1.1" } } } } } } } }
            """;
        await using FathomContext context = FathomContext.From(FathomConfiguration.Bind(Section(Json)), services => services.AddLogging(logging => logging.AddFakeLogging()));

        InvalidOperationException indexed = Assert.Throws<InvalidOperationException>(() => context.Environments.Targets["rtr-1"]);
        Assert.Contains("hq", indexed.Message, StringComparison.Ordinal);
        Assert.Contains("nyc", indexed.Message, StringComparison.Ordinal);
        Assert.False(context.Environments.Targets.TryGetValue("rtr-1", out _));

        KeyNotFoundException asked = Assert.Throws<KeyNotFoundException>(() => context.GetEffectiveSettings("rtr-1").ToList());
        Assert.Contains("corp/nyc/rtr-1", asked.Message, StringComparison.Ordinal);
        Assert.Equal("10.0.1.1:161", context.GetEffectiveSettings("corp/nyc/rtr-1").Single(setting => setting.Setting == "Address").Value);

        FakeLogRecord said = Assert.Single(context.Services.GetRequiredService<FakeLogCollector>().GetSnapshot(), r => r.Id.Id == 1039);
        Assert.Equal(LogLevel.Warning, said.Level);
        Assert.Contains("corp/hq/rtr-1 and corp/nyc/rtr-1", said.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A word that cannot be used is refused at the key that holds it (beta CFG-012): an object no MIB defines in a policy's
    /// Add, a rule that does not compile, a user nobody declares said at the environment. Each said only its own words --
    /// "no loaded MIB defines 'cpmCPUTotal5minRev'", the expression library's, the target by its address.
    /// </summary>
    [Theory]
    [InlineData("""
        { "Fathom": {
            "Policies": { "cisco-cpu": { "Add": { "Variables": [ { "Name": "cpu", "Objects": [ "cpmCPUTotal5minRev" ] } ] } } },
            "Environments": { "lab": { "Community": "hq-ro", "Policies": [ "cisco-cpu" ], "Targets": { "core-1": { "Address": "10.0.0.1" } } } } } }
        """, "Fathom:Policies:cisco-cpu")]
    [InlineData("""
        { "Fathom": {
            "Watches": { "ports": { "Rules": [ { "When": "Value == \"down\"", "Level": "Warning", "Message": "down" } ] } },
            "Environments": { "lab": { "Community": "hq-ro", "Variables": [ { "Name": "p", "Objects": [ "ifOperStatus" ] } ], "Targets": { "core-1": { "Address": "10.0.0.1" } } } } } }
        """, "Fathom:Watches:ports:Rules:0:When")]
    [InlineData("""
        { "Fathom": { "Environments": { "dc": { "Version": "V3", "User": "net-ops", "Targets": { "core-1": { "Address": "10.0.0.1" } } } } } }
        """, "the environment dc names USM user 'net-ops' for target 'core-1'")]
    public async Task A_word_that_cannot_be_used_is_refused_at_its_key(string json, string said)
    {
        Exception refused = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using FathomContext context = FathomContext.From(FathomConfiguration.Bind(Section(json)));
            _ = context.Environments.Targets.Count;
        });

        Assert.True(refused.Message.Contains(said, StringComparison.Ordinal), refused.ToString());
    }

    private static IConfigurationSection Section(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("Fathom");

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

    /// <summary>
    /// <b>What another source supplies is not saved into the file</b> (beta PSX-003): a secret the environment hands the
    /// process stays there, an overlay's word stays in the overlay, and the file keeps its own of both. A list written in
    /// place is written whole, and the secret copied with it is still the environment's.
    /// </summary>
    [Fact]
    public async Task What_is_saved_is_the_files_own_and_what_was_written_in_place()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-save-").FullName;
        try
        {
            System.IO.File.WriteAllText(Path.Combine(folder, "fathom.json"), """
                { "Fathom": {
                    "Security": { "Users": [ { "Name": "ops", "Auth": "HmacSha256" } ] },
                    "Environments": { "lab": { "Retries": 1, "Targets": { "core-1": { "Address": "10.0.0.1" }, "core-2": { "Address": "10.0.0.2" } } } } } }
                """);
            System.IO.File.WriteAllText(Path.Combine(folder, "fathom.Production.json"), """{ "Fathom": { "Environments": { "lab": { "Retries": 0, "Timeout": "00:00:03" } } } }""");
            IConfigurationRoot root = new ConfigurationBuilder().SetBasePath(folder).AddJsonFile("fathom.json").AddJsonFile("fathom.Production.json")
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Fathom:Environments:lab:Targets:core-1:Community"] = "from-the-environment",
                    ["Fathom:Security:Users:0:AuthPassword"] = "a-passphrase-from-the-environment",
                }).Build();
            await using FathomContext context = FathomContext.From(root);
            context.Set(new Dictionary<string, object?>
            {
                ["Environments:lab:Targets:core-2:Community"] = "written-here",
                ["Environments:lab:Interval"] = "00:00:30",
                ["Security:Users:1:Name"] = "second",
            });

            FathomConfiguration view = context.GetConfigurationToSave(out IReadOnlyList<FathomEffectiveValue> elsewhere);
            string saved = FathomConfiguration.ToJson(view);

            Assert.DoesNotContain("from-the-environment", saved, StringComparison.Ordinal);
            Assert.Contains("written-here", saved, StringComparison.Ordinal);
            FathomEnvironmentOptions lab = view.Environments["lab"];
            Assert.Equal((1, null, TimeSpan.FromSeconds(30)), (lab.Retries, lab.Timeout, lab.Interval!.Value));
            Assert.Equal("***", lab.Targets["core-2"].Community);                          // a view: it shows no secret
            Assert.Equal(["ops", "second"], view.Security!.Users.Select(user => user.Name));
            Assert.Equal(
                [("Environments:lab:Targets:core-1:Community", "***", "memory"), ("Environments:lab:Timeout", "00:00:03", $"file {Path.Combine(folder, "fathom.Production.json")}"), ("Security:Users:0:AuthPassword", "***", "memory")],
                elsewhere.Select(left => (left.Key, left.Value!, left.Source)).Order());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A context made from code follows nothing: it is its own source, and saves whole.</summary>
    [Fact]
    public async Task A_context_that_follows_nothing_saves_whole()
    {
        await using FathomContext context = FathomContext.From(new Dictionary<string, object?>
        {
            ["Targets"] = new Dictionary<string, object?> { ["core-1"] = new Dictionary<string, object?> { ["Address"] = "10.0.0.1", ["Community"] = "mine" } },
        });

        Assert.Contains("\"mine\"", FathomConfiguration.ToJson(context.GetConfigurationToSave(out IReadOnlyList<FathomEffectiveValue> elsewhere)), StringComparison.Ordinal);
        Assert.Empty(elsewhere);
    }

    /// <summary>A whole number leaves as one: as a double it was written 1.0, which no integer key reads back (beta PSX-004).</summary>
    [Fact]
    public void A_whole_number_is_a_whole_number_in_the_dictionary()
    {
        var configuration = new FathomConfiguration();
        configuration.Environments["lab"] = new FathomEnvironmentOptions { Retries = 1 };

        var lab = (IReadOnlyDictionary<string, object?>)((IReadOnlyDictionary<string, object?>)FathomConfiguration.ToDictionary(configuration)["Environments"]!)["lab"]!;

        Assert.Equal(1L, Assert.IsType<long>(lab["Retries"]));
    }
}
