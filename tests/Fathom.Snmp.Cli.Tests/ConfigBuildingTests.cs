// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary><b>A config built from the command line</b>: <c>config init</c> starts it and <c>config add</c> puts devices in it.</summary>
public sealed class ConfigBuildingTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-config-build-").FullName;
    private ISnmpListener _core = null!;
    private ISnmpListener _edge = null!;

    private static ISnmpListener Called(string name) => SnmpVariableSet.From(
        [new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(100)), new Varbind(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString(name))]).Serve();

    public ValueTask InitializeAsync()
    {
        _core = Called("core-1.example.net");
        _edge = Called("edge-1");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _core.DisposeAsync();
        await _edge.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private string File => Path.Combine(_folder, "fathom.yaml");

    private static string At(ISnmpListener device) => $"127.0.0.1:{device.EndPoint.Port}";

    private Task<(int Code, string Output, string Error)> AddAsync(params string[] words) => Cli.RunAsync(["config", "add", .. words, "--config", File]);

    private async Task StartAsync() => Assert.Equal(0, (await Cli.RunAsync("config", "init", "campus", "--config", File)).Code);

    [Fact]
    public async Task A_config_is_started_filled_and_read_by_name()
    {
        await StartAsync();

        (int code, string output, string error) = await AddAsync(At(_core), At(_edge));

        Assert.Equal((0, $"fathom: {File}: 2 device(s) added to campus"), (code, error.Trim()));
        Assert.Contains("core-1", output, StringComparison.Ordinal);
        Assert.Contains($"core-1: {{ Address: \"{At(_core)}\" }}", await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal((0, "edge-1\tsysName.0 = edge-1"), await Read("edge-1"));

        async Task<(int, string)> Read(string name)
        {
            (int read, string value, _) = await Cli.RunAsync("get", name, "sysName", "--config", File);
            return (read, value.Trim());
        }
    }

    [Fact]
    public async Task Init_never_writes_over_a_file_and_keeps_its_own_to_its_owner()
    {
        await StartAsync();
        string before = await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken);

        (int code, _, string error) = await Cli.RunAsync("config", "init", "other", "--config", File);

        Assert.NotEqual(0, code);
        Assert.Contains("is already there", error, StringComparison.Ordinal);
        Assert.Equal(before, await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(File));
    }

    [Fact]
    public async Task A_device_the_config_has_is_said_and_not_added_twice()
    {
        await StartAsync();
        await AddAsync(At(_core));
        string before = await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken);

        (int code, string output, _) = await AddAsync(At(_core), "--to", "campus/hq");

        Assert.Equal(0, code);
        Assert.Contains("already there", output, StringComparison.Ordinal);
        Assert.Equal(before, await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_silent_address_is_said_and_left_out_unless_it_is_not_asked()
    {
        await StartAsync();
        string gone = At(_edge);
        await _edge.DisposeAsync();

        (int code, _, string error) = await AddAsync(At(_core), gone, "--timeout", "200ms", "--retries", "0");

        Assert.Equal(CliExit.Partial, code);
        Assert.Contains($"'{gone}' did not answer", error, StringComparison.Ordinal);
        Assert.DoesNotContain(gone, await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken), StringComparison.Ordinal);

        Assert.Equal(0, (await AddAsync(gone, "--name", "spare", "--no-probe", "--to", "campus/hq")).Code);
        Assert.Contains($"spare: {{ Address: \"{gone}\" }}", await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_if_says_what_it_would_add_and_writes_nothing()
    {
        await StartAsync();
        string before = await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken);

        (int code, string output, _) = await AddAsync(At(_core), "--what-if");

        Assert.Equal(0, code);
        Assert.Contains("would be added", output, StringComparison.Ordinal);
        Assert.Equal(before, await System.IO.File.ReadAllTextAsync(File, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("--name names one device", "10.0.0.0/30", "--name", "x")]
    [InlineData("is a network", "10.0.0.0/30", "--no-probe")]
    [InlineData("not an address or an IPv4 network", "10.0.0.0/99")]
    [InlineData("cannot be a name", "10.0.0.7", "--name", "a:b")]
    [InlineData("declares no user", "10.0.0.7", "--user", "nobody")]
    public async Task What_cannot_be_added_is_refused_before_anything_is_asked(string said, params string[] words)
    {
        await StartAsync();

        (int code, _, string error) = await AddAsync(words);

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }
}
