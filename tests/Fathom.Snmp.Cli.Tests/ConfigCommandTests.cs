// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom config</c>: what a configuration says once read, and whether it can be.</b> <c>show</c> prints every
/// key in force with the source that supplied it, or one target's settled words with where each came from;
/// <c>validate</c> answers 0 for a configuration that composes and 2 with the validator's own words for one that
/// does not. Neither prints a secret. <c>migrate</c> writes an older file in the current shape -- the file's own keys,
/// secrets included, since it is the file written again -- and says each change on stderr.
/// </summary>
public sealed class ConfigCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-config-command-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string yaml, string name = "fathom.yaml")
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, yaml);
        return path;
    }

    private string Lab => Write("""
        Fathom:
          Environments:
            lab:
              Community: s3cret-ro
              Timeout: 00:00:02
              Scopes:
                dc-a:
                  Timeout: 00:00:04
                  Targets:
                    - Name: core-1
                      Address: 127.0.0.1:1161
                      Retries: 3
        """);

    [Fact]
    public async Task Show_prints_every_key_with_the_file_it_came_from_and_withholds_the_community()
    {
        string path = Lab;

        (int code, string output, _) = await Cli.RunAsync("config", "show", "--config", path);

        Assert.Equal(0, code);
        Assert.Contains($"Environments:lab:Timeout = 00:00:02  (file {path})", output, StringComparison.Ordinal);
        Assert.Contains("Environments:lab:Community = ***", output, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-ro", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Show_with_a_target_prints_its_settled_words_and_their_origins()
    {
        (int code, string output, _) = await Cli.RunAsync("config", "show", "--target", "core-1", "--config", Lab);

        Assert.Equal(0, code);
        Assert.Contains("Timeout = 00:00:04  (scope lab/dc-a)", output, StringComparison.Ordinal);
        Assert.Contains("Retries = 3  (target row)", output, StringComparison.Ordinal);
        Assert.Contains("Community = ***  (environment lab)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-ro", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Show_writes_json_with_the_key_value_and_source_columns()
    {
        (int code, string output, _) = await Cli.RunAsync("config", "show", "--output", "json", "--config", Lab);

        Assert.Equal(0, code);
        using var json = System.Text.Json.JsonDocument.Parse(output);
        Assert.Contains(json.RootElement.EnumerateArray(), row =>
            row.GetProperty("key").GetString() == "Environments:lab:Scopes:dc-a:Targets:0:Retries" && row.GetProperty("value").GetString() == "3");
        Assert.DoesNotContain("s3cret-ro", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Show_needs_a_configuration()
    {
        (int code, _, string error) = await Cli.RunAsync("config", "show");

        Assert.Equal(2, code);
        Assert.Contains("--config", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_answers_zero_for_a_configuration_that_composes()
    {
        (int code, string output, _) = await Cli.RunAsync("config", "validate", "--config", Lab);

        Assert.Equal(0, code);
        Assert.Contains("valid", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_answers_two_with_the_validators_words_for_one_that_does_not()
    {
        string path = Write("""
            Fathom:
              Environments:
                lab:
                  Scopes:
                    dc-a:
                      MaxRepetitions: 0
            """, "broken.yaml");

        (int code, _, string error) = await Cli.RunAsync("config", "validate", "--config", path);

        Assert.Equal(2, code);
        Assert.Contains("Fathom:Environments:lab:Scopes:dc-a:MaxRepetitions", error, StringComparison.Ordinal);
    }

    private string Old => Write("""
        Fathom:
          Environments:
            lab:
              Scopes:
                dc-a:
                  Watches: [system]
                  Targets:
                    - Name: core-1
                      Address: 127.0.0.1:1161
          Watches:
            system:
              Objects: [sysName.0, sysUpTime.0]
              Interval: 00:00:30
        """, "old.yaml");

    [Fact]
    public async Task Migrate_writes_an_older_file_in_the_current_shape_and_says_each_change_on_stderr()
    {
        (int code, string output, string error) = await Cli.RunAsync("config", "migrate", "--config", Old);

        Assert.Equal(0, code);
        Assert.Contains("Variables:", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Watches:", output, StringComparison.Ordinal);
        Assert.Contains("assigned watch 'system'", error, StringComparison.Ordinal);
        Assert.Contains("comments are not carried over", error, StringComparison.Ordinal);

        (int valid, _, _) = await Cli.RunAsync("config", "validate", "--config", Write(output, "migrated.yaml"));
        Assert.Equal(0, valid);                                                                     // what it wrote loads
    }

    [Fact]
    public async Task Migrate_reads_the_file_alone_and_writes_json_where_out_says()
    {
        string old = Old;
        Write("""
            Fathom:
              Environments:
                lab:
                  Community: overlay-secret
            """, "old.Production.yaml");
        string into = Path.Combine(_folder, "migrated.json");

        (int code, string output, _) = await Cli.RunAsync("config", "migrate", "--config", old, "--out", into);

        Assert.Equal(0, code);
        Assert.Empty(output);
        string json = await File.ReadAllTextAsync(into);
        Assert.Contains("\"Variables\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("overlay-secret", json, StringComparison.Ordinal);                    // the machine's overlay is not baked in
    }

    [Fact]
    public async Task Migrate_says_a_file_in_the_current_shape_needs_nothing()
    {
        (int code, _, string error) = await Cli.RunAsync("config", "migrate", "--config", Lab);

        Assert.Equal(0, code);
        Assert.Contains("already in the current shape", error, StringComparison.Ordinal);
    }
}
