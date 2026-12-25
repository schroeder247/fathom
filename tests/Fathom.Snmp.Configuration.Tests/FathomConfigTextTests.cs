// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Configuration.Tests;

/// <summary><b>Targets added to a person's file</b>: the lines go where the scope's others are, and nothing else in the file moves.</summary>
public sealed class FathomConfigTextTests
{
    private static KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>> Device(string name, params (string Word, string Value)[] words)
        => new(name, [.. words.Select(word => new KeyValuePair<string, string>(word.Word, word.Value))]);

    private static string Add(string text, string scope, string name = "sw-9", string address = "10.0.0.9")
        => FathomConfigText.AddTargets(text.ReplaceLineEndings("\n"), scope, [Device(name, ("Address", address))]);

    [Fact]
    public void A_target_goes_beneath_the_others_and_every_comment_stays()
    {
        string added = Add("""
            # the campus
            Fathom:
              Environments:
                campus:
                  Targets:
                    sw-1: { Address: 10.0.0.1 }   # the core
                    # more to come

                  Community: ro
              # the end

            """, "campus");

        Assert.Equal("""
            # the campus
            Fathom:
              Environments:
                campus:
                  Targets:
                    sw-1: { Address: 10.0.0.1 }   # the core
                    sw-9: { Address: 10.0.0.9 }
                    # more to come

                  Community: ro
              # the end

            """.ReplaceLineEndings("\n"), added);
    }

    [Theory]
    [InlineData("Fathom:\n  Environments:\n    campus:\n      Community: ro\n", "campus", "Fathom:\n  Environments:\n    campus:\n      Community: ro\n      Targets:\n        sw-9: { Address: 10.0.0.9 }\n")]
    [InlineData("Fathom:\n  Environments:\n    campus:\n      Targets:\n", "campus", "Fathom:\n  Environments:\n    campus:\n      Targets:\n        sw-9: { Address: 10.0.0.9 }\n")]
    [InlineData("Fathom:\n  Environments:\n    campus:\n      Community: ro", "campus/hq", "Fathom:\n  Environments:\n    campus:\n      Community: ro\n      Scopes:\n        hq:\n          Targets:\n            sw-9: { Address: 10.0.0.9 }\n")]
    [InlineData("Fathom:\n  Environments:\n    campus:\n      Targets:\n        sw-1:\n          Address: 10.0.0.1\nOther: 1\n", "campus", "Fathom:\n  Environments:\n    campus:\n      Targets:\n        sw-1:\n          Address: 10.0.0.1\n        sw-9: { Address: 10.0.0.9 }\nOther: 1\n")]
    [InlineData("", "campus", "Fathom:\n  Environments:\n    campus:\n      Targets:\n        sw-9: { Address: 10.0.0.9 }\n")]
    public void What_the_way_to_the_scope_lacks_is_made(string text, string scope, string expected) => Assert.Equal(expected, Add(text, scope));

    [Fact]
    public void A_scope_is_found_however_its_letters_are_cased()
        => Assert.Equal("fathom:\n  environments:\n    Campus:\n      targets:\n        sw-1: { Address: 10.0.0.1 }\n        sw-9: { Address: 10.0.0.9 }\n",
            Add("fathom:\n  environments:\n    Campus:\n      targets:\n        sw-1: { Address: 10.0.0.1 }\n", "campus"));

    [Fact]
    public void A_file_written_on_Windows_keeps_its_line_ends()
    {
        string added = FathomConfigText.AddTargets("Fathom:\r\n  Environments:\r\n    campus:\r\n      Community: ro\r\n", "campus", [Device("sw-9", ("Address", "10.0.0.9"))]);

        Assert.Equal("Fathom:\r\n  Environments:\r\n    campus:\r\n      Community: ro\r\n      Targets:\r\n        sw-9: { Address: 10.0.0.9 }\r\n", added);
    }

    [Fact]
    public void A_json_file_stays_json()
    {
        string added = Add("""
            {
              "Fathom": {
                "Environments": {
                  "campus": {
                    "Community": "ro",
                    "Targets": {
                      "sw-1": { "Address": "10.0.0.1" }
                    }
                  }
                }
              }
            }
            """, "campus");

        using var json = System.Text.Json.JsonDocument.Parse(added);
        System.Text.Json.JsonElement targets = json.RootElement.GetProperty("Fathom").GetProperty("Environments").GetProperty("campus").GetProperty("Targets");
        Assert.Equal("10.0.0.1", targets.GetProperty("sw-1").GetProperty("Address").GetString());
        Assert.Equal("10.0.0.9", targets.GetProperty("sw-9").GetProperty("Address").GetString());
    }

    [Theory]
    [InlineData("{ \"Fathom\": { \"Environments\": { \"campus\": {} } } }")]
    [InlineData("{}")]
    public void An_empty_json_object_on_the_way_is_filled(string text)
    {
        using var json = System.Text.Json.JsonDocument.Parse(Add(text, "campus/hq"));

        Assert.Equal("10.0.0.9", json.RootElement.GetProperty("Fathom").GetProperty("Environments").GetProperty("campus")
            .GetProperty("Scopes").GetProperty("hq").GetProperty("Targets").GetProperty("sw-9").GetProperty("Address").GetString());
    }

    /// <summary>A value is written so that it reads back as itself: a colon, a leading zero, a word YAML would take for a truth value.</summary>
    [Theory]
    [InlineData("[2001:db8::1]:161")]
    [InlineData("true")]
    [InlineData("a # b")]
    [InlineData("it's \"quoted\" \\ here")]
    [InlineData("secret://files/campus")]
    public void A_value_reads_back_as_it_was_given(string value)
    {
        string added = FathomConfigText.AddTargets("Fathom:\n  Environments:\n    campus:\n", "campus", [Device("sw 9", ("Address", "10.0.0.9"), ("Community", value))]);

        Assert.Equal(value, new ConfigurationBuilder().AddYamlStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(added))).Build()["Fathom:Environments:campus:Targets:sw 9:Community"]);
    }

    [Fact]
    public void A_name_the_scope_already_has_is_refused()
        => Assert.Contains("'SW-1' is already in campus", Assert.Throws<InvalidOperationException>(() =>
            Add("Fathom:\n  Environments:\n    campus:\n      Targets:\n        sw-1: { Address: 10.0.0.1 }\n", "campus", name: "SW-1")).Message, StringComparison.Ordinal);

    /// <summary>One environment's targets lent to another by an anchor: a line there would add the device to both.</summary>
    [Theory]
    [InlineData("Fathom:\n  Environments:\n    a: &a\n      Targets:\n        sw-1: { Address: 10.0.0.1 }\n    campus: *a\n")]
    [InlineData("Fathom:\n  Environments:\n    campus: &a\n      Targets:\n        sw-1: { Address: 10.0.0.1 }\n    b: *a\n")]
    [InlineData("Fathom:\n  Environments:\n    campus:\n      Targets: 5\n")]
    public void A_file_where_a_line_would_change_something_else_is_refused(string text)
        => Assert.Contains("Add the targets by hand", Assert.Throws<InvalidOperationException>(() => Add(text, "campus")).Message, StringComparison.Ordinal);

    [Fact]
    public void Braces_over_several_lines_are_passed_whole()
        => Assert.Equal("Fathom:\n  Environments:\n    campus:\n      Targets:\n        sw-1: {\n          Address: 10.0.0.1\n        }\n        sw-9: { Address: 10.0.0.9 }\n",
            Add("Fathom:\n  Environments:\n    campus:\n      Targets:\n        sw-1: {\n          Address: 10.0.0.1\n        }\n", "campus"));

    [Fact]
    public void An_environment_is_added_with_its_community()
        => Assert.Equal("Fathom:\n  Environments:\n    campus:\n      Community: \"secret://files/campus\"\n",
            FathomConfigText.AddEnvironment("Fathom:\n  Environments:\n", "campus", "secret://files/campus"));

    [Theory]
    [InlineData("a:b")]
    [InlineData("a/b")]
    public void An_environment_whose_name_is_a_path_is_refused(string name)
        => Assert.Throws<ArgumentException>(() => FathomConfigText.AddEnvironment("Fathom:\n  Environments:\n", name, "ro"));
}
