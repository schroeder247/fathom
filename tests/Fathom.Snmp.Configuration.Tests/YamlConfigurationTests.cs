// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Configuration.Tests;

/// <summary>
/// <b>YAML is read as JSON is.</b> Every JSON document is a YAML 1.2 document, so <c>fathom.yaml</c> is JSON-compliant
/// when any JSON document, read as YAML, gives exactly the <c>Section:Key</c> map Microsoft's JSON provider gives —
/// values, nulls, empty objects and arrays, booleans, escapes, and what each refuses. The YAML forms a person writes
/// (blocks, plain scalars, comments) then mean what their JSON spelling means, and YAML 1.1's implicit types never
/// turn a word into something else.
/// </summary>
public sealed class YamlConfigurationTests
{
    public static TheoryData<string, string> JsonDocuments => new()
    {
        { "objects and arrays", """{"a": "x", "b": {"c": 1, "d": [1, 2, {"e": "f"}]}}""" },
        { "booleans", """{"t": true, "f": false}""" },
        { "numbers", """{"i": 42, "n": -7, "e": 1.5e3, "z": -0.0, "big": 1e400}""" },
        { "null, and the word null", """{"a": null, "b": "null"}""" },
        { "empty object and array", """{"o": {}, "a": [], "k": 1}""" },
        { "nested empties", """{"a": [{}, [], null]}""" },
        { "escapes", """{"s": "café \"q\" \\ \/ tab\tnl\n"}""" },
        { "a surrogate pair", """{"emoji": "😀"}""" },
        { "compact", """{"a":1,"b":[2,3],"c":{"d":"e"}}""" },
        { "tabs between tokens", "{\t\"a\":\t1,\n\t\"b\": 2}" },
        { "YAML 1.1 words, quoted", """{"yes": "yes", "on": "on", "octal": "0123", "sexagesimal": "1:30", "tilde": "~", "true": "true"}""" },
        { "keys differing only in case", """{"a": {"b": 1}, "A": {"c": 2}}""" },
        { "a duplicate key", """{"a": 1, "a": 2}""" },
        { "a duplicate key in another case", """{"a": 1, "A": 2}""" },
        { "a top-level array", """[1, 2]""" },
        { "an empty object", """{}""" },
    };

    [Theory]
    [MemberData(nameof(JsonDocuments))]
    public void A_JSON_document_read_as_YAML_is_what_the_JSON_provider_reads(string document, string json)
    {
        _ = document;
        Assert.Equal(Read(builder => builder.AddJsonStream(Utf8(json))), Read(builder => builder.AddYamlStream(Utf8(json))));
    }

    /// <summary>The block form a person writes is the JSON it spells: the lab's own configuration, both ways.</summary>
    [Fact]
    public void The_block_form_is_the_JSON_it_spells()
    {
        const string yaml = """
            # the lab: one environment, its words, two switches
            Fathom:
              Environments:
                lab:
                  Community: public
                  Timeout: 00:00:02
                  Retries: 1
                  Scopes:
                    dc-a:
                      Targets:
                        core-1:
                          Address: 127.0.0.1:1161
                        core-2: { Address: 127.0.0.1:1162 }
              Watches:
                ports:
                  Objects: [ sysUpTime, ifOperStatus ]
                  Rules:
                    - When: 'Object.Name == "ifOperStatus.2" && Value.ToInt64() == 2'
                      Level: Warning
            """;
        const string json = """
            { "Fathom": {
                "Environments": { "lab": { "Community": "public", "Timeout": "00:00:02", "Retries": 1, "Scopes": { "dc-a": { "Targets": {
                  "core-1": { "Address": "127.0.0.1:1161" }, "core-2": { "Address": "127.0.0.1:1162" } } } } } },
                "Watches": { "ports": { "Objects": [ "sysUpTime", "ifOperStatus" ],
                  "Rules": [ { "When": "Object.Name == \"ifOperStatus.2\" && Value.ToInt64() == 2", "Level": "Warning" } ] } } } }
            """;

        Assert.Equal(Read(builder => builder.AddJsonStream(Utf8(json))), Read(builder => builder.AddYamlStream(Utf8(yaml))));
    }

    /// <summary>
    /// A plain scalar means what the YAML 1.2 core schema says, the schema JSON's types are drawn from: its null and bool
    /// spellings are JSON's null and booleans, and nothing else is typed — YAML 1.1's <c>on</c>, <c>yes</c>, octal and
    /// base-60 forms stay the words they are, so a community called <c>on</c> or a timeout of <c>1:30</c> is never
    /// quietly something else.
    /// </summary>
    [Fact]
    public void A_plain_scalar_means_what_the_YAML_1_2_core_schema_says()
    {
        Assert.Equal(
            [
                "a", "b", "c", "d", "e",                                          // null: a key with no value
                "f=True", "g=True", "h=True", "i=False", "j=False", "k=False",
                "l=on", "m=yes", "n=0123", "o=1:30", "p=true", "q=null", "r=~",
            ],
            Read(builder => builder.AddYamlStream(Utf8("""
                a:
                b: ~
                c: null
                d: Null
                e: NULL
                f: true
                g: True
                h: TRUE
                i: false
                j: False
                k: FALSE
                l: on
                m: yes
                n: 0123
                o: 1:30
                p: 'true'
                q: "null"
                r: '~'
                """))));
    }

    /// <summary>The file overloads keep <c>AddJsonFile</c>'s defaults: required and read once, unless the call says otherwise.</summary>
    [Fact]
    public void A_file_is_added_with_the_JSON_providers_defaults()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-yaml-").FullName;
        try
        {
            string file = Path.Combine(folder, "fathom.yaml");
            File.WriteAllText(file, "Fathom:\n  Watches:\n    system: { Objects: [ sysName ] }\n");

            Assert.Equal(["Fathom", "Fathom:Watches", "Fathom:Watches:system", "Fathom:Watches:system:Objects", "Fathom:Watches:system:Objects:0=sysName"],
                Read(builder => builder.AddYamlFile(file)));                                   // an absolute path, as AddJsonFile takes one
            Assert.Equal(Read(builder => builder.AddYamlFile(file)), Read(builder => builder.SetBasePath(folder).AddYamlFile("fathom.yaml")));

            var added = new ConfigurationBuilder();
            added.AddYamlFile(file).AddYamlFile(file, optional: true).AddYamlFile(file, optional: false, reloadOnChange: true);
            Assert.Equal([(false, false), (true, false), (false, true)],
                added.Sources.Cast<YamlConfigurationSource>().Select(source => (source.Optional, source.ReloadOnChange)));

            Assert.Throws<FileNotFoundException>(() => new ConfigurationBuilder().AddYamlFile(Path.Combine(folder, "missing.yaml")).Build());
            Assert.Empty(Read(builder => builder.AddYamlFile(Path.Combine(folder, "missing.yaml"), optional: true)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A file that is not YAML is refused naming the file, as a malformed JSON file is, with the line it broke on.</summary>
    [Fact]
    public void A_malformed_file_is_refused_naming_the_file_and_the_line()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-yaml-").FullName;
        try
        {
            string file = Path.Combine(folder, "broken.yaml");
            File.WriteAllText(file, "Fathom:\n  Watches: [ sysName\n");

            InvalidDataException refused = Assert.Throws<InvalidDataException>(() => new ConfigurationBuilder().AddYamlFile(file).Build());

            Assert.Contains("broken.yaml", refused.Message, StringComparison.Ordinal);
            Assert.StartsWith("Could not parse the YAML at line", Assert.IsType<FormatException>(refused.InnerException).Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A flow mapping never closed (beta CFG-006, PS-005) came out as "Operation is not valid due to the current state of the
    /// object", with no line: it says where the file ended inside it.
    /// </summary>
    [Fact]
    public void An_unclosed_brace_says_the_line_it_was_left_open_at()
    {
        FormatException refused = Assert.Throws<FormatException>(() => new ConfigurationBuilder()
            .AddYamlStream(Utf8("Fathom:\n  Environments:\n    lab:\n      Targets:\n        a: { Address: 10.0.0.1\n"))
            .Build());

        Assert.Matches(@"^Could not parse the YAML at line [56], column \d+: ", refused.Message);
    }

    /// <summary>
    /// Nine lines of anchors, each naming the one before ten times, read as a hundred million keys: memory without bound
    /// (beta SEC-006). The file is refused as soon as its aliases have repeated past the budget, naming why.
    /// </summary>
    [Fact]
    public void Aliases_that_repeat_past_the_budget_are_refused_rather_than_expanded()
    {
        var text = new StringBuilder("a0: &a0 [\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\"]\n");
        for (int level = 1; level < 9; level++)
            text.Append(CultureInfo.InvariantCulture, $"a{level}: &a{level} [{string.Join(",", Enumerable.Repeat($"*a{level - 1}", 10))}]\n");
        text.Append("Fathom:\n  Environments:\n    lab:\n      Tags: *a8\n");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        FormatException refused = Assert.Throws<FormatException>(() => new ConfigurationBuilder().AddYamlStream(Utf8(text.ToString())).Build());

        Assert.Contains("aliases repeat nodes", refused.Message, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }

    /// <summary>Anchors that share a list, as a file shares a set of objects between levels, are read as written.</summary>
    [Fact]
    public void An_anchor_shared_a_few_times_is_read_as_written()
    {
        List<string> read = Read(builder => builder.AddYamlStream(Utf8("objects: &o [ sysName, sysUpTime ]\nFathom:\n  a: *o\n  b: *o\n")));

        Assert.Contains("Fathom:b:1=sysUpTime", read);
    }

    /// <summary>
    /// An alias of what it is inside has no end: it was followed until the process ran out of stack, which nothing can
    /// catch (beta PSX-001). It is refused where it stands, as any YAML that does not parse is.
    /// </summary>
    [Theory]
    [InlineData("Fathom: &a\n  Environments: *a\n", "Fathom:Environments")]
    [InlineData("&a\nFathom: *a\n", "Fathom")]
    [InlineData("Fathom:\n  Watches: &w [ sysName, *w ]\n", "Fathom:Watches:1")]
    [InlineData("Fathom: &a\n  lab: { Scopes: [ { x: *a } ] }\n", "Fathom:lab:Scopes:0:x")]
    public void An_alias_of_what_it_is_inside_is_refused_naming_the_key(string yaml, string key)
    {
        FormatException refused = Assert.Throws<FormatException>(() => new ConfigurationBuilder().AddYamlStream(Utf8(yaml)).Build());

        Assert.Contains($"'{key}'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("would never end", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A key that is an alias of the mapping it is a key of is no key either, and is refused as quietly.</summary>
    [Theory]
    [InlineData("Fathom: &a\n  ? *a\n  : x\n")]
    [InlineData("Fathom: &a\n  ? [ *a ]\n  : x\n")]
    public void An_alias_of_a_mapping_as_its_own_key_is_refused(string yaml)
        => Assert.Throws<FormatException>(() => new ConfigurationBuilder().AddYamlStream(Utf8(yaml)).Build());

    // The map a builder reads, as its own enumeration reports it, or the type of what it refused.
    private static List<string> Read(Action<IConfigurationBuilder> add)
    {
        var builder = new ConfigurationBuilder();
        add(builder);
        try
        {
            return [.. builder.Build().AsEnumerable().OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value is null ? pair.Key : $"{pair.Key}={pair.Value}")];
        }
        catch (FormatException refused)
        {
            return [$"refused: {refused.GetType().Name}"];
        }
    }

    private static MemoryStream Utf8(string text) => new(Encoding.UTF8.GetBytes(text));
}
