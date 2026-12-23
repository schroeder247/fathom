// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// One configuration, four forms — a fluent chain, YAML, JSON, a hashtable — and the proof that they are one and
/// the same: each binds to the options graph, and the graph exports to one dictionary. The dictionary is the
/// pivot: what a file parses to, what a PowerShell hashtable is, what the binder reads.
/// </summary>
public class FathomConfigurationTests
{
    // ── the configuration, fluently: every section the graph has, every level speaking ────────────────

    private static FathomConfiguration Fluent() => new FathomConfiguration()
        .WithLogging(log => log.WithLevel(LogLevel.Information))
        .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
        .Policy("core-ro", p => p.Where("Name.StartsWith(\"core-\")").Modify(s => s.Community = "public"))
        .Environment("lab", lab => lab
            .WithInterval(TimeSpan.FromSeconds(2)).WithTimeout(TimeSpan.FromSeconds(1)).WithRetries(1).WithStagger(TimeSpan.FromSeconds(1))
            .Assign("core-ro")
            .Scope("dc-a", dcA => dcA
                .WithInterval(TimeSpan.FromSeconds(1)).WithStagger(TimeSpan.FromSeconds(1))
                .Variable("system")
                .Variable("ifTable", counters => counters.WithInterval(TimeSpan.FromMilliseconds(500)))
                .WithTimeout(TimeSpan.FromMilliseconds(500))
                .WithLogging(log => log.WithKind(FathomLogKind.Wire, LogLevel.Debug).WithProvider("Console", LogLevel.Warning))
                .Target("core-1", "127.0.0.1:18161", core1 => core1.Community = "public")
                .Target("core-2", "127.0.0.1:18162", core2 => core2
                    .WithInterval(TimeSpan.FromSeconds(3))
                    .Variable("system")
                    .Variable("ifTable", counters => counters.WithInterval(TimeSpan.FromSeconds(1)))
                    .Variable("1.3.6.1.4.1")
                    .WithChannel(channel => { channel.Timeout = TimeSpan.FromMilliseconds(250); channel.Retries = 0; })
                    .WithCommunity("public")))
            .Scope("west", west => west
                .Variable("sysUpTime.0", counters => counters.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromSeconds(1)))
                .Target("edge-1", "127.0.0.1:18163", edge1 => edge1.Variable("system").WithCommunity("public")))
            .Scope("secure", secure => secure
                .Target("vault-1", "127.0.0.1:18199", vault1 => vault1.WithVersion(SnmpVersion.V3).WithUser("ops")))
            .Target("stray-1", "127.0.0.1:18164", stray1 => stray1.WithCommunity("public")))
        .Target("lab-core-1", "127.0.0.1:18161", target => target.WithChannel(channel => channel.Timeout = TimeSpan.FromSeconds(1)).WithCommunity("public"))
        .Receiver("traps", traps => traps.WithBind("127.0.0.1:0").WithBuffer(100, BoundedChannelFullMode.DropOldest))
        .Agent("sim", sim => { sim.Bind = "127.0.0.1:18170"; sim.Community = "public"; sim.Concurrency = 4; })
        .Watch("counters", watch => watch.Rule("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 19000", LogLevel.Warning, "a busy port"));

    private const string Yaml = """
        Fathom:
          Logging:
            Level: Information
          Security:
            Users:
              - Name: ops
                Auth: HmacSha1
                AuthPassword: ops-auth-passphrase
                Priv: Aes128
                PrivPassword: ops-priv-passphrase
          Policies:
            core-ro:
              When: Name.StartsWith("core-")
              Set:
                Community: public
          Environments:
            lab:
              Interval: 00:00:02
              Timeout: 00:00:01
              Retries: 1
              Stagger: 00:00:01
              Policies:
                - core-ro
              Scopes:
                dc-a:
                  Interval: 00:00:01
                  Stagger: 00:00:01
                  Variables:
                    - Objects: [system]
                    - Objects: [ifTable]
                      Interval: 00:00:00.5
                  Timeout: 00:00:00.5
                  Logging:
                    Kinds:
                      Wire: Debug
                    Providers:
                      Console: Warning
                  Targets:
                    core-1:
                      Address: 127.0.0.1:18161
                      Community: public
                    core-2:
                      Address: 127.0.0.1:18162
                      Community: public
                      Interval: 00:00:03
                      Variables:
                        - Objects: [system]
                        - Objects: [ifTable]
                          Interval: 00:00:01
                        - Objects: [1.3.6.1.4.1]
                      Channel:
                        Timeout: 00:00:00.25
                        Retries: 0
                west:
                  Variables:
                    - Objects: [sysUpTime.0, ifInOctets.1]
                      Interval: 00:00:01
                  Targets:
                    edge-1:
                      Address: 127.0.0.1:18163
                      Community: public
                      Variables:
                        - Objects: [system]
                secure:
                  Targets:
                    vault-1:
                      Address: 127.0.0.1:18199
                      Version: V3
                      User: ops
              Targets:
                stray-1:
                  Address: 127.0.0.1:18164
                  Community: public
          Targets:
            lab-core-1:
              Address: 127.0.0.1:18161
              Community: public
              Channel:
                Timeout: 00:00:01
          Receivers:
            traps:
              Bind: 127.0.0.1:0
              Buffer: 100
              WhenFull: DropOldest
          Agents:
            sim:
              Bind: 127.0.0.1:18170
              Community: public
              Concurrency: 4
          Watches:
            counters:
              Rules:
                - When: Object.Name == "ifInOctets.1" && Value.ToInt64() > 19000
                  Level: Warning
                  Message: a busy port
        """;

    // The hashtable: what a PowerShell operator writes, as .NET sees it -- IDictionary and object[] all the way down.
    private static Hashtable HashtableForm() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Logging"] = new Hashtable { ["Level"] = "Information" },
        ["Security"] = new Hashtable { ["Users"] = new object[] { new Hashtable { ["Name"] = "ops", ["Auth"] = "HmacSha1", ["AuthPassword"] = "ops-auth-passphrase", ["Priv"] = "Aes128", ["PrivPassword"] = "ops-priv-passphrase" } } },
        ["Policies"] = new Hashtable { ["core-ro"] = new Hashtable { ["When"] = "Name.StartsWith(\"core-\")", ["Set"] = new Hashtable { ["Community"] = "public" } } },
        ["Environments"] = new Hashtable
        {
            ["lab"] = new Hashtable
            {
                ["Interval"] = "00:00:02",
                ["Timeout"] = TimeSpan.FromSeconds(1),                                        // a real TimeSpan, as a shell would hand over
                ["Retries"] = 1,
                ["Stagger"] = "00:00:01",
                ["Policies"] = new object[] { "core-ro" },
                ["Scopes"] = new Hashtable
                {
                    ["dc-a"] = new Hashtable
                    {
                        ["Interval"] = "00:00:01",
                        ["Stagger"] = "00:00:01",
                        ["Variables"] = new object[] { new Hashtable { ["Objects"] = new object[] { "system" } }, new Hashtable { ["Objects"] = new object[] { "ifTable" }, ["Interval"] = "00:00:00.5" } },
                        ["Timeout"] = "00:00:00.5",
                        ["Logging"] = new Hashtable { ["Kinds"] = new Hashtable { ["Wire"] = "Debug" }, ["Providers"] = new Hashtable { ["Console"] = "Warning" } },
                        ["Targets"] = new Hashtable
                        {
                            ["core-1"] = new Hashtable { ["Address"] = "127.0.0.1:18161", ["Community"] = "public" },
                            ["core-2"] = new Hashtable
                            {
                                ["Address"] = "127.0.0.1:18162",
                                ["Community"] = "public",
                                ["Interval"] = "00:00:03",
                                ["Variables"] = new object[] { new Hashtable { ["Objects"] = new object[] { "system" } }, new Hashtable { ["Objects"] = new object[] { "ifTable" }, ["Interval"] = "00:00:01" }, new Hashtable { ["Objects"] = new object[] { "1.3.6.1.4.1" } } },
                                ["Channel"] = new Hashtable { ["Timeout"] = "00:00:00.25", ["Retries"] = 0 },
                            },
                        },
                    },
                    ["west"] = new Hashtable { ["Variables"] = new object[] { new Hashtable { ["Objects"] = new object[] { "sysUpTime.0", "ifInOctets.1" }, ["Interval"] = "00:00:01" } }, ["Targets"] = new Hashtable { ["edge-1"] = new Hashtable { ["Address"] = "127.0.0.1:18163", ["Community"] = "public", ["Variables"] = new object[] { new Hashtable { ["Objects"] = new object[] { "system" } } } } } },
                    ["secure"] = new Hashtable { ["Targets"] = new Hashtable { ["vault-1"] = new Hashtable { ["Address"] = "127.0.0.1:18199", ["Version"] = "V3", ["User"] = "ops" } } },
                },
                ["Targets"] = new Hashtable { ["stray-1"] = new Hashtable { ["Address"] = "127.0.0.1:18164", ["Community"] = "public" } },
            },
        },
        ["Targets"] = new Hashtable { ["lab-core-1"] = new Hashtable { ["Address"] = "127.0.0.1:18161", ["Community"] = "public", ["Channel"] = new Hashtable { ["Timeout"] = "00:00:01" } } },
        ["Receivers"] = new Hashtable { ["traps"] = new Hashtable { ["Bind"] = "127.0.0.1:0", ["Buffer"] = 100, ["WhenFull"] = "DropOldest" } },
        ["Agents"] = new Hashtable { ["sim"] = new Hashtable { ["Bind"] = "127.0.0.1:18170", ["Community"] = "public", ["Concurrency"] = 4 } },
        ["Watches"] = new Hashtable
        {
            ["counters"] = new Hashtable
            {
                ["Rules"] = new object[] { new Hashtable { ["When"] = "Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 19000", ["Level"] = "Warning", ["Message"] = "a busy port" } },
            },
        },
    };

    private static IConfigurationSection YamlForm()
    {
        string path = Path.Combine(Path.GetTempPath(), $"fathom-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, Yaml);
        return new ConfigurationBuilder().SetBasePath(Path.GetDirectoryName(path)!).AddYamlFile(Path.GetFileName(path)).Build().GetSection("Fathom");
    }

    private static IConfigurationSection JsonForm(FathomConfiguration from)
        => new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{ \"Fathom\": " + FathomConfiguration.ToJson(from) + " }")))
            .Build().GetSection("Fathom");

    private static JsonNode Canonical(FathomConfiguration configuration) => JsonNode.Parse(FathomConfiguration.ToJson(configuration))!;

    [Fact]
    public void A_configuration_written_fluently_in_yaml_in_json_and_as_a_hashtable_is_one_configuration()
    {
        FathomConfiguration fluent = Fluent();
        FathomConfiguration yaml = FathomConfiguration.Bind(YamlForm());
        FathomConfiguration json = FathomConfiguration.Bind(JsonForm(fluent));
        FathomConfiguration hashtable = FathomConfiguration.Bind(HashtableForm());

        JsonNode expected = Canonical(fluent);
        Assert.True(JsonNode.DeepEquals(expected, Canonical(yaml)), "YAML differs:\n" + FathomConfiguration.ToJson(yaml));
        Assert.True(JsonNode.DeepEquals(expected, Canonical(json)), "JSON differs:\n" + FathomConfiguration.ToJson(json));
        Assert.True(JsonNode.DeepEquals(expected, Canonical(hashtable)), "hashtable differs:\n" + FathomConfiguration.ToJson(hashtable));
    }

    [Fact]
    public void The_dictionary_is_the_pivot_and_round_trips()
    {
        FathomConfiguration fluent = Fluent();

        IReadOnlyDictionary<string, object?> dictionary = FathomConfiguration.ToDictionary(fluent);
        FathomConfiguration back = FathomConfiguration.Bind((IDictionary)dictionary);

        Assert.True(JsonNode.DeepEquals(Canonical(fluent), Canonical(back)));
        Assert.Equal(3, ((IDictionary)((IDictionary)((IDictionary)dictionary["Environments"]!)["lab"]!)["Scopes"]!).Count);
        Assert.DoesNotContain("Mibs", dictionary.Keys);                                              // unset words are not written
    }

    [Fact]
    public async Task A_context_realises_the_configuration_whichever_form_it_arrives_in()
    {
        await using FathomContext fromFluent = FathomContext.From(Fluent());
        await using FathomContext fromHashtable = FathomContext.From(HashtableForm());

        foreach (FathomContext context in new[] { fromFluent, fromHashtable })
        {
            FathomEnvironment lab = context.Environments["lab"];
            Assert.Equal("lab", lab.Name);
            Assert.Equal(["dc-a", "secure", "west"], lab.Scopes.Select(s => s.Name).Order());
            Assert.Equal("core-2", lab.Targets["core-2"].Target.Name);
            Assert.Equal(TimeSpan.FromMilliseconds(250), lab.Targets["core-2"].Target.Timeout);
            Assert.Equal("ops", lab.Targets["vault-1"].Target.User?.UserName);
            Assert.Equal(3, lab.Targets["core-2"].Variables.Count);
            Assert.Contains(lab.Targets["edge-1"].Pulls, pull => pull.Name == "sysUpTime.0");          // declared at west, so pulled there alone
            Assert.DoesNotContain(lab.Targets["core-1"].Pulls, pull => pull.Name == "sysUpTime.0");
            Assert.NotNull(context.Plane);
            Assert.Equal("127.0.0.1", context.Channels.Create("lab-core-1").Target.ResolvedEndPoint.Address.ToString());
        }
    }

    [Fact]
    public void A_context_refuses_a_configuration_with_a_typo_before_anything_starts()
    {
        FathomConfiguration broken = new FathomConfiguration().Environment("lab", lab => lab.Scope("dc-a", scope => scope.Target("core-1", "not an address at all")));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(broken));
        Assert.Contains("not an address", refused.Message, StringComparison.Ordinal);
    }

    // ── the context is writable ────────────────────────────────────────────────────────────────────

    /// <summary>A write goes into the configuration, re-binds the options, and raises the reload token.</summary>
    [Fact]
    public async Task A_write_to_the_context_re_binds_its_options_and_raises_its_token()
    {
        await using FathomContext context = FathomContext.From(Fluent());
        bool raised = false;
        context.GetReloadToken().RegisterChangeCallback(_ => raised = true, null);

        context.Set("Environments:lab:Interval", TimeSpan.FromSeconds(30));

        Assert.True(raised);
        Assert.Equal("00:00:30", context["Environments:lab:Interval"]);
        Assert.Equal(TimeSpan.FromSeconds(30), context.Options.Environments["lab"].Interval);
    }

    /// <summary>A whole section written as a dictionary replaces that section and nothing else.</summary>
    [Fact]
    public async Task A_section_written_as_a_dictionary_replaces_that_section()
    {
        await using FathomContext context = FathomContext.From(Fluent());
        string name = context.Environments["lab"].Name;

        context.Set("Watches", new Dictionary<string, object?> { ["counters"] = new Dictionary<string, object?> { ["Where"] = "Object.Name == \"sysUpTime.0\"" } });

        Assert.Equal("Object.Name == \"sysUpTime.0\"", context.Options.Watches["counters"].Where);
        Assert.Empty(context.Options.Watches["counters"].Rules);
        Assert.Equal(name, context.Environments["lab"].Name);
        Assert.Null(context["Watches:counters:Rules:0:When"]);
    }

    /// <summary>A refused write — a typo, a bad value — throws naming it and leaves the configuration exactly as it was.</summary>
    [Fact]
    public async Task A_refused_write_changes_nothing()
    {
        await using FathomContext context = FathomContext.From(Fluent());
        string before = FathomConfiguration.ToJson(context.Options);
        bool raised = false;
        context.GetReloadToken().RegisterChangeCallback(_ => raised = true, null);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => context.Set("Watches:counters:Objcets", "sysUpTime.0"));

        Assert.Contains("Objcets", refused.Message, StringComparison.Ordinal);
        Assert.Null(context["Watches:counters:Objcets"]);
        Assert.Equal(before, FathomConfiguration.ToJson(context.Options));
        Assert.False(raised);
    }

    /// <summary>
    /// A stray key is refused by its path, every one at once, with the word it most likely meant (beta CFG-001, PS-013): the
    /// binder named only the type -- "not found on the instance of Fathom.SnmpVariableOptions: 'Objcets'" -- so nobody could
    /// tell which of a hundred variables, and a word moved to another level was refused with no word of where it went.
    /// </summary>
    [Fact]
    public void Every_stray_key_is_refused_by_its_path_with_the_word_it_meant()
    {
        IConfiguration section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Community"] = "public",
            ["Fathom:Environments:lab:Scopes:hq:Variables:0:Objects:0"] = "sysName",
            ["Fathom:Environments:lab:Scopes:nyc:Variables:0:Objcets:0"] = "sysName",
            ["Fathom:Environments:lab:Watches:0:Objects:0"] = "sysName",
        }).Build().GetSection(FathomConfiguration.Section);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind(section));

        Assert.Contains("Fathom:Environments:lab:Scopes:nyc:Variables:0:Objcets: 'Objcets' is not a word of a variable; did you mean 'Objects'?", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fathom:Environments:lab:Watches: 'Watches' is not a word of an environment; 'Watches' is said at Fathom:Watches, not here", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ErrorOnUnknownConfiguration", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>What holds an options monitor follows a write: a target written into the configuration can be minted at once.</summary>
    [Fact]
    public async Task A_write_reaches_what_follows_the_configuration()
    {
        await using FathomContext context = FathomContext.From(Fluent());
        Assert.Throws<InvalidOperationException>(() => context.Channels.Create("spare"));

        context.Set("Targets:spare", new Dictionary<string, object?> { ["Address"] = "10.0.0.99", ["Community"] = "private" });

        Assert.Equal("10.0.0.99", context.Channels.Create("spare").Target.ResolvedEndPoint.Address.ToString());
    }

    /// <summary>A context built from a file is as writable as one built from a hashtable: its own layer shadows the file's key.</summary>
    [Fact]
    public async Task A_context_built_from_a_file_is_writable()
    {
        await using FathomContext context = FathomContext.From(JsonForm(Fluent()));

        context.Set("Environments:lab:Interval", "00:00:09");

        Assert.Equal(TimeSpan.FromSeconds(9), context.Options.Environments["lab"].Interval);
        Assert.Equal("lab", context.Environments["lab"].Name);
    }

    // ── a section written in place: replaced, never merged item by item ────────────────────────────

    private static Dictionary<string, object?> User(string name, params (string Key, object? Value)[] words)
    {
        var user = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Name"] = name };
        foreach ((string key, object? value) in words) user[key] = value;
        return user;
    }

    private static Dictionary<string, object?> TwoUsers() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Security"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Users"] = new List<object?>
            {
                User("a", ("Auth", "HmacMd5"), ("AuthKey", "00112233445566778899AABBCCDDEEFF"), ("Priv", "Des"), ("PrivKey", "FFEEDDCCBBAA99887766554433221100")),
                User("b", ("Auth", "HmacSha1"), ("AuthPassword", "bbbbbbbbbb")),
            },
        },
    };

    private static Dictionary<string, object?> OneUser() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Users"] = new List<object?> { User("c", ("Auth", "HmacSha256"), ("AuthPassword", "cccccccccc")) },
    };

    /// <summary>
    /// <b>A section written over a configuration replaces it.</b> The configuration a hashtable is was the base and the
    /// write a layer over it, so the framework merged the two key by key — and a list's keys are its indices,
    /// so user <c>c</c> took user <c>a</c>'s keys and <c>b</c> survived. Credentials attached to the wrong user.
    /// </summary>
    [Fact]
    public async Task A_section_written_over_a_configuration_replaces_it_and_carries_nothing_of_the_old_items()
    {
        await using FathomContext context = FathomContext.From(FathomConfiguration.ToConfiguration(TwoUsers()));

        context.Set("Security", OneUser());

        SnmpUserOptions user = Assert.Single(context.Options.Security!.Users);
        Assert.Equal("c", user.Name);
        Assert.Null(user.AuthKey);
        Assert.Null(user.PrivKey);
        Assert.Equal(PrivProtocol.None, user.Priv);
    }

    /// <summary>The same for the tree: a target removed stays removed, and writing another environment does not bring it back.</summary>
    [Fact]
    public async Task Environments_written_over_a_configuration_replace_the_environments()
    {
        IConfiguration configuration = FathomConfiguration.ToConfiguration((IDictionary)FathomConfiguration.ToDictionary(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1").Target("core-2", "10.0.0.2"))));
        await using FathomContext context = FathomContext.From(configuration);

        context.Set("Environments", new Dictionary<string, object?> { ["lab"] = new Dictionary<string, object?> { ["Targets"] = new Dictionary<string, object?> { ["edge-1"] = new Dictionary<string, object?> { ["Address"] = "10.0.0.9" } } } });
        Assert.Equal(["edge-1"], context.Environments.Targets.Select(node => node.Name));

        context.Set("Environments", new Dictionary<string, object?> { ["other"] = new Dictionary<string, object?> { ["Targets"] = new Dictionary<string, object?> { ["far-1"] = new Dictionary<string, object?> { ["Address"] = "10.9.0.1" } } } });
        Assert.Equal(["far-1"], context.Environments.Targets.Select(node => node.Name));
    }

    /// <summary>
    /// <b>Over a live source — a followed file — a key layers, but a list is never merged by position.</b> A
    /// list's items have no names to layer by, so the layer that writes a list owns the whole list: the
    /// file's users are hidden, not merged into the one written.
    /// </summary>
    [Fact]
    public async Task A_list_written_over_a_followed_source_replaces_the_sources_list_whole()
    {
        IConfiguration file = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "{ \"Fathom\": " + System.Text.Json.JsonSerializer.Serialize(TwoUsers()) + " }"))).Build().GetSection("Fathom");
        await using FathomContext context = FathomContext.From(file);

        context.Set("Security", OneUser());

        SnmpUserOptions user = Assert.Single(context.Options.Security!.Users);
        Assert.Equal("c", user.Name);
        Assert.Null(user.AuthKey);
        Assert.Null(user.PrivKey);
        Assert.Null(context["Security:Users:0:AuthKey"]);
        Assert.Null(context["Security:Users:1:Name"]);
    }

    /// <summary>
    /// And a key written into one item of a followed source's list edits that item, whole: the layer takes the
    /// list as it stands and changes the one key, so later items are not lost and no other item's words mix in.
    /// </summary>
    [Fact]
    public async Task A_key_written_into_one_item_of_a_followed_sources_list_edits_that_item()
    {
        await using FathomContext context = FathomContext.From(JsonForm(Fluent()));

        context.Set("Environments:lab:Scopes:dc-a:Targets:core-2:Variables:1:Interval", "00:00:02");

        IList<SnmpVariableOptions> variables = context.Options.Environments["lab"].Scopes["dc-a"].Targets["core-2"].Variables;
        Assert.Equal(["system", "ifTable", "1.3.6.1.4.1"], variables.Select(variable => variable.Objects[0]));
        Assert.Equal(TimeSpan.FromSeconds(2), variables[1].Interval);
        Assert.Equal(["ifTable"], variables[1].Objects);
    }

    /// <summary>
    /// <b>A key removed over a followed source is gone, not shown through again.</b> The layer holds the removal, so
    /// a target the file declares can be taken out of the context without editing the file, the way one written in
    /// place can.
    /// </summary>
    [Fact]
    public async Task A_key_removed_over_a_followed_source_hides_the_sources_key()
    {
        await using FathomContext context = FathomContext.From(JsonForm(Fluent()));

        context.Set("Environments:lab:Scopes:dc-a:Targets:core-2", null);

        Assert.Equal(["core-1"], context.Options.Environments["lab"].Scopes["dc-a"].Targets.Keys);
        Assert.DoesNotContain(context.Environments.Targets, node => node.Name == "core-2");
        Assert.True(context.IsModified);
    }

    /// <summary>
    /// <b>Reload drops what was written in place and reads the followed file again</b> — what a caller does after
    /// saving those keys into the file, so the file is the whole configuration once more.
    /// </summary>
    [Fact]
    public async Task Reload_reads_the_followed_file_again_and_drops_the_keys_written_over_it()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-reload-").FullName;
        try
        {
            string file = Path.Combine(folder, "fathom.json");
            File.WriteAllText(file, """{ "Fathom": { "Environments": { "lab": { "Targets": { "core-1": { "Address": "10.0.0.1" } } } } } }""");
            IConfigurationRoot root = new ConfigurationBuilder().AddJsonFile(file, optional: false, reloadOnChange: false).Build();
            await using FathomContext context = FathomContext.From(root);
            Assert.False(context.IsModified);

            context.Set("Environments:lab:Targets:core-2:Address", "10.0.0.2");
            Assert.True(context.IsModified);
            File.WriteAllText(file, """{ "Fathom": { "Environments": { "lab": { "Targets": { "core-1": { "Address": "10.0.0.1" }, "core-3": { "Address": "10.0.0.3" } } } } } }""");

            context.Reload();

            Assert.False(context.IsModified);
            Assert.Equal(["core-1", "core-3"], context.Options.Environments["lab"].Targets.Keys);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_fluent_word_is_the_property_it_names()
    {
        var target = new SnmpTargetOptions { Name = "t", Address = "10.0.0.1" }.WithInterval(TimeSpan.FromSeconds(9)).WithCommunity("private");

        Assert.Equal(TimeSpan.FromSeconds(9), target.Interval);
        Assert.Equal("private", target.Community);
    }

    /// <summary>
    /// The keys beneath a section are the framework's own answer, in its order: the provider keeps an index of them where
    /// the framework reads every key for each question (beta PSB-005). Cases that meet, indexes past nine and a key that is
    /// both a value and a section are where an index of one's own could differ.
    /// </summary>
    [Fact]
    public void The_keys_beneath_a_section_are_the_ones_the_framework_finds()
    {
        var tree = new Dictionary<string, object?>
        {
            ["Environments"] = new Dictionary<string, object?>
            {
                ["lab"] = new Dictionary<string, object?> { ["Community"] = "x", ["Targets"] = Enumerable.Range(0, 12).ToDictionary(n => $"t{n}", object? (n) => new Dictionary<string, object?> { ["Address"] = $"192.0.2.{n}" }) },
                ["Edge:west"] = new Dictionary<string, object?> { ["Community"] = "y" },
                ["EDGE"] = new Dictionary<string, object?> { ["East"] = "z" },
            },
            ["Mibs"] = new Dictionary<string, object?> { ["Modules"] = Enumerable.Range(0, 12).Select(object? (n) => $"m{n}").ToList() },
        };
        IConfiguration ours = FathomConfiguration.ToConfiguration(tree);
        IConfiguration framework = new ConfigurationBuilder().AddInMemoryCollection(ours.AsEnumerable().Where(pair => pair.Value is not null)).Build();

        Assert.Equal(Paths(framework), Paths(ours));
        ours["Environments:lab:Targets:late:Address"] = "192.0.2.99";                            // asked once already: the index follows a write
        framework["Environments:lab:Targets:late:Address"] = "192.0.2.99";
        Assert.Equal(Paths(framework), Paths(ours));

        static List<string> Paths(IConfiguration of) => [.. of.GetChildren().SelectMany(section => (string[])[section.Path.ToUpperInvariant(), .. Paths(section)])];
    }
}
