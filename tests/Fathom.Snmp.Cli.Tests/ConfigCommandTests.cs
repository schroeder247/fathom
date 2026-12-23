// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom config</c>: what a configuration says once read, and whether it can be.</b> <c>show</c> prints every
/// key in force with the source that supplied it, or one target's settled words with where each came from;
/// <c>validate</c> answers 0 for a configuration that composes and 2 with the validator's own words for one that
/// does not. Neither prints a secret.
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
                    core-1:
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
            row.GetProperty("key").GetString() == "Environments:lab:Scopes:dc-a:Targets:core-1:Retries" && row.GetProperty("value").GetString() == "3");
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

    /// <summary>
    /// A sink's kind is the host's to register, and a file is checked here for the host it is for: what could not be checked
    /// is said, by key, and does not fail the file. It said <c>valid</c> and no more, and <c>fathom watch</c> then refused it.
    /// </summary>
    [Fact]
    public async Task Validate_says_which_sinks_it_could_not_check()
    {
        string path = Write("""
            Fathom:
              Sinks:
                history: { Kind: store }
                console: { Kind: log }
              Watches:
                ports: { Sinks: [history, console] }
              Environments:
                lab:
                  Community: public
                  Variables:
                    - { Name: ports, Objects: [ifOperStatus], Interval: 00:00:30 }
                  Targets:
                    core-1: { Address: 127.0.0.1 }
            """, "sinks.yaml");

        (int code, string output, string error) = await Cli.RunAsync("config", "validate", "--config", path);

        Assert.True(code == 0, error);
        Assert.Contains("1 sink(s) only a host that registers their kind can run", output, StringComparison.Ordinal);
        Assert.Contains("Fathom:Sinks:history:Kind: 'store' is not a registered sink kind; the host registers file, log, webhook", error, StringComparison.Ordinal);
        Assert.DoesNotContain("console", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// A command reads what the config's <c>Discover</c> finds, as a running host does. Nothing starts the host for one
    /// read, so nothing had discovered: every command over a network printed nothing and exited 0.
    /// </summary>
    [Fact]
    public async Task A_command_reads_the_devices_a_network_holds()
    {
        await using ISnmpListener device = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default).Serve();
        string path = Write($$"""
            Fathom:
              Environments:
                campus:
                  Discover: { Service: 127.0.0.1/32, Community: public, Channel: { Port: {{device.EndPoint.Port}} } }
            """, "campus.yaml");

        foreach (string scope in (string[])["campus", "*"])
        {
            (int code, string output, string error) = await Cli.RunAsync("get", scope, "sysName.0", "--config", path);
            Assert.True(code == 0, error);
            Assert.Contains("sysName.0 = core-1", output, StringComparison.Ordinal);
        }

        (int shown, string settled, string refused) = await Cli.RunAsync("config", "show", "--target", "127.0.0.1", "--config", path);
        Assert.True(shown == 0, refused);
        Assert.Contains("discovery 127.0.0.1/32", settled, StringComparison.Ordinal);
        Assert.Contains("what its Discover finds is not counted", (await Cli.RunAsync("config", "validate", "--config", path)).Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// A build has no way into the vault a file names, and this command need not know its kind: a reference is checked for
    /// its form and its store, and read only when asked to be.
    /// </summary>
    [Fact]
    public async Task Validate_reads_the_secrets_only_when_told_to()
    {
        static string Referring(string store, string reference) => $$"""
            Fathom:
              Secrets:
                ops: {{store}}
              Environments:
                lab:
                  Community: {{reference}}
                  Targets:
                    core-1: { Address: 127.0.0.1 }
            """;
        string secrets = Directory.CreateTempSubdirectory("fathom-secrets-").FullName;
        await File.WriteAllTextAsync(Path.Combine(secrets, "lab"), "community-from-the-file");
        string vault = Write(Referring("{ Kind: azure-key-vault, Settings: { Uri: https://example.vault.azure.net } }", "secret://ops/lab"), "vault.yaml");
        string files = Write(Referring($"{{ Kind: files, Settings: {{ Path: '{secrets}' }} }}", "secret://ops/lab"), "files.yaml");
        string absent = Write(Referring($"{{ Kind: files, Settings: {{ Path: '{secrets}' }} }}", "secret://ops/absent"), "absent.yaml");
        string undeclared = Write(Referring($"{{ Kind: files, Settings: {{ Path: '{secrets}' }} }}", "secret://elsewhere/lab"), "undeclared.yaml");

        (int code, string output, _) = await Cli.RunAsync("config", "validate", "--config", vault);
        Assert.Equal(0, code);
        Assert.Contains("were not read (--resolve reads them)", output, StringComparison.Ordinal);
        (code, output, _) = await Cli.RunAsync("config", "show", "--config", vault);
        Assert.Equal(0, code);
        Assert.Contains("secret://ops/lab", output, StringComparison.Ordinal);

        (code, output, _) = await Cli.RunAsync("config", "validate", "--resolve", "--config", files);
        Assert.Equal(0, code);
        Assert.Contains("every secret it refers to was read", output, StringComparison.Ordinal);
        Assert.DoesNotContain("community-from-the-file", output, StringComparison.Ordinal);

        Assert.Equal(0, (await Cli.RunAsync("config", "validate", "--config", absent)).Code);
        (code, _, string error) = await Cli.RunAsync("config", "validate", "--resolve", "--config", absent);
        Assert.Equal(2, code);
        Assert.Contains("the store 'ops' (files) has no secret 'absent'", error, StringComparison.Ordinal);
        (code, _, error) = await Cli.RunAsync("config", "validate", "--config", undeclared);
        Assert.Equal(2, code);
        Assert.Contains("which Fathom:Secrets does not declare", error, StringComparison.Ordinal);
    }
}
