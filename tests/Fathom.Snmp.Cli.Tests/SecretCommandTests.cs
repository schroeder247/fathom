// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Secrets.Tests;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary><b><c>fathom secret</c></b> over the real store of the system the suite runs on, and what a careless or a hostile use of it says.</summary>
public sealed class SecretCommandTests : IDisposable
{
    private const string Secret = "find-me-2026";
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-secret-").FullName;
    private readonly string _file;

    public SecretCommandTests(SystemStore system)
    {
        _file = Path.Combine(_folder, "fathom.yaml");
        string settings = string.Join(", ", system.Fresh().Select(said => $"{said.Key}: '{said.Value}'"));
        File.WriteAllText(_file, $$"""
            Fathom:
              Secrets:
                ops: { Kind: {{FathomSystemSecrets.Kind}}, Allow: [ campus, core/* ], Settings: { {{settings}} } }
                vault: { Kind: environment }
              Environments:
                campus: { Community: "secret://ops/campus" }

            """);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task<(int Code, string Out, string Error)> PipeAsync(string input, params string[] words) => Cli.RunWithInputAsync(input, ["secret", .. words, "--config", _file]);

    private Task<(int Code, string Out, string Error)> RunAsync(params string[] words) => PipeAsync("", words);

    private Task<(int Code, string Out, string Error)> TypeAsync(string[] answers, params string[] words)
        => Cli.RunAsync(Cli.Answering(answers), new Dictionary<string, string>(), ["secret", .. words, "--config", _file]);

    private async Task<int> ResolveAsync() => (await Cli.RunAsync("config", "validate", "--resolve", "--config", _file)).Code;

    [Fact]
    public async Task A_secret_is_missing_then_saved_then_removed()
    {
        Assert.Contains("missing", (await RunAsync("list")).Out, StringComparison.Ordinal);
        Assert.Equal(2, await ResolveAsync());

        (int code, string output, string error) = await PipeAsync($"{Secret}\n", "set", "ops/campus");
        Assert.Equal((0, $"saved secret://ops/campus ({FathomSystemSecrets.Kind})", ""), (code, output.Trim(), error));
        Assert.Equal(0, await ResolveAsync());

        (code, output, error) = await RunAsync("list", "--output", "jsonl");
        Assert.Equal((0, $$"""{"secret":"secret://ops/campus","kind":"{{FathomSystemSecrets.Kind}}","state":"in use"}"""), (code, output.Trim()));
        Assert.DoesNotContain(Secret, output + error, StringComparison.Ordinal);

        (code, output, _) = await RunAsync("remove", "secret://ops/campus", "--what-if");
        Assert.Equal((0, "what if: remove secret://ops/campus, which the config refers to and will not start without"), (code, output.Trim()));
        Assert.Equal(0, await ResolveAsync());
        Assert.Equal(0, (await RunAsync("remove", "ops/campus", "--yes")).Code);
        Assert.Equal(2, await ResolveAsync());
        Assert.Equal(2, (await RunAsync("remove", "ops/campus", "--yes")).Code);
    }

    [Fact]
    public async Task A_secret_is_typed_twice_and_never_shown()
    {
        (int code, string output, string error) = await TypeAsync([Secret, Secret + "x"], "set", "ops/campus");
        Assert.Equal(2, code);
        Assert.Contains("not the same", error, StringComparison.Ordinal);
        Assert.Equal(2, await ResolveAsync());
        Assert.DoesNotContain(Secret, output + error, StringComparison.Ordinal);

        (code, output, error) = await TypeAsync([Secret, Secret], "set", "ops/campus");
        Assert.Equal(0, code);
        Assert.DoesNotContain(Secret, output + error, StringComparison.Ordinal);
        Assert.Equal(0, await ResolveAsync());
    }

    [Theory]
    [InlineData("ops/campus", Secret)]
    [InlineData("ops/campus", "--value", Secret)]
    [InlineData("ops/campus", $"--value={Secret}")]
    [InlineData($"--secret={Secret}", "ops/campus")]
    [InlineData("ops/campus", "--", Secret)]
    [InlineData(Secret)]
    public async Task A_secret_on_the_command_line_is_refused_and_not_repeated(params string[] words)
    {
        (int code, string output, string error) = await Cli.RunWithInputAsync("another", ["secret", "set", "--config", _file, .. words]);
        Assert.Equal(2, code);
        Assert.Contains("secret set takes", error, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, output + error, StringComparison.Ordinal);
        Assert.Equal(2, await ResolveAsync());
    }

    [Theory]
    [InlineData("", "is empty")]
    [InlineData("\n", "is empty")]
    [InlineData($"{Secret}\nsecond\n", "more than one line")]
    [InlineData($"{Secret}\0", "holds a null")]
    [InlineData($"{Secret}\uFFFD", "not UTF-8")]
    [InlineData("secret://ops/core/x", "is itself a reference")]
    public async Task What_is_piped_is_refused_when_it_would_not_be_the_secret(string input, string why)
    {
        (int code, _, string error) = await PipeAsync(input, "set", "ops/campus");
        Assert.Equal(2, code);
        Assert.Contains(why, error, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter", error, StringComparison.Ordinal);
        Assert.Equal(2, await ResolveAsync());
    }

    [Theory]
    [InlineData("ops/servers/auth", "Allow")]
    [InlineData("nowhere/campus", "declares no store 'nowhere'")]
    [InlineData("vault/campus", "its own tool")]
    [InlineData("ops/core:auth", "is not a secret reference")]
    [InlineData("ops/\u001b[2J", "control character")]
    public async Task A_secret_that_could_not_be_kept_there_is_refused_before_it_is_asked_for(string name, string why)
    {
        (int code, _, string error) = await TypeAsync([], "set", name);
        Assert.Equal(2, code);
        Assert.Contains(why, error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret for", error, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', error);
    }

    [Fact]
    public async Task Removing_asks_and_a_script_must_say_so()
    {
        await PipeAsync(Secret, "set", "ops/core/auth");

        Assert.Contains("--yes", (await RunAsync("remove", "ops/core/auth")).Error, StringComparison.Ordinal);
        (int code, _, string error) = await TypeAsync(["n"], "remove", "ops/core/auth");
        Assert.Equal((0, true), (code, error.Contains("nothing removed", StringComparison.Ordinal)));
        Assert.Contains("not referred to", (await RunAsync("list", "ops")).Out, StringComparison.Ordinal);
        Assert.Equal(0, (await TypeAsync(["y"], "remove", "ops/core/auth")).Code);
        Assert.DoesNotContain("core/auth", (await RunAsync("list")).Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_is_declared_in_a_config_that_refers_to_it_already()
    {
        string path = Path.Combine(_folder, "new.yaml");
        Assert.Equal(0, (await Cli.RunAsync("config", "init", "campus", "--community", "secret://keys/campus", "--config", path)).Code);
        Assert.Equal(2, (await Cli.RunAsync("config", "validate", "--config", path)).Code);

        Assert.Equal(0, (await Cli.RunAsync("secret", "init", "keys", "--config", path)).Code);

        Assert.EndsWith($"  Secrets:\n    keys: {{ Kind: {FathomSystemSecrets.Kind} }}\n", (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal(0, (await Cli.RunAsync("config", "validate", "--config", path)).Code);
        Assert.Contains("already in Secrets", (await Cli.RunAsync("secret", "init", "keys", "--config", path)).Error, StringComparison.Ordinal);
    }

    /// <summary>What is wrong is said: that the file is missing, that there is none at all, or that it is not one to put a line in.</summary>
    [Fact]
    public async Task A_store_needs_a_config_file_and_a_missing_one_is_said_to_be_missing()
    {
        string missing = Path.Combine(_folder, "missing.yaml");
        (int code, _, string error) = await Cli.RunAsync("secret", "init", "keys", "--config", missing);
        Assert.Equal(2, code);
        Assert.Contains($"the config '{missing}' does not exist; fathom config init starts one", error, StringComparison.Ordinal);
        Assert.False(File.Exists(missing));

        foreach (string command in (string[])["secret init keys", "config add 127.0.0.1 --no-probe"])
        {
            (code, _, error) = await Cli.RunAsync(command.Split(' '));
            Assert.Equal(2, code);
            Assert.Contains("there is no config to put a line in", error, StringComparison.Ordinal);
        }

        (code, _, error) = await Cli.RunAsync("secret", "init", "keys", "--config", _folder);
        Assert.Equal(2, code);
        Assert.Contains("puts a line in a YAML or a JSON file", error, StringComparison.Ordinal);
    }
}
