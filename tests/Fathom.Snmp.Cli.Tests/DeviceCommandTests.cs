// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary><b>What an operator asks of one device without writing it down first</b>: a few columns, a watch, what changed, and what it is.</summary>
public sealed class DeviceCommandTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-device-").FullName;
    private ISnmpListener _switch = null!;
    private string _at = null!, _config = null!;

    private static Varbind Number(string oid, long value) => new(Oid.Parse(oid), SnmpValue.Integer(value));

    private static Varbind Text(string oid, string value) => new(Oid.Parse(oid), SnmpValue.OctetString(value));

    private static SnmpVariableSet Said(long second = 2, uint octets = 100) => SnmpVariableSet.From(
    [
        Text("1.3.6.1.2.1.1.1.0", "Example OS, Version 15.2(7)E8, RELEASE"),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.2.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.9.1.1208"))),
        Text("1.3.6.1.2.1.1.5.0", "sw-1"),
        Number("1.3.6.1.2.1.2.2.1.1.1", 1), Number("1.3.6.1.2.1.2.2.1.1.2", 2),
        Text("1.3.6.1.2.1.2.2.1.2.1", "Gi1/0/1"), Text("1.3.6.1.2.1.2.2.1.2.2", "Gi1/0/2"),
        Number("1.3.6.1.2.1.2.2.1.8.1", 1), Number("1.3.6.1.2.1.2.2.1.8.2", second),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(octets)),
        Number("1.3.6.1.2.1.47.1.1.1.1.5.1", 3),
        Text("1.3.6.1.2.1.47.1.1.1.1.10.1", ""), Text("1.3.6.1.2.1.47.1.1.1.1.11.1", "FOC1234X0AB"),
        Text("1.3.6.1.2.1.47.1.1.1.1.12.1", "Example Systems"), Text("1.3.6.1.2.1.47.1.1.1.1.13.1", "EX-2960-24"),
    ]);

    public ValueTask InitializeAsync()
    {
        _switch = Said().Serve();
        _at = $"127.0.0.1:{_switch.EndPoint.Port}";
        _config = Path.Combine(_folder, "fathom.yaml");
        File.WriteAllText(_config, $$"""
            Fathom:
              Environments:
                campus:
                  Targets:
                    sw-1: { Address: "{{_at}}" }
            """);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _switch.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private string Recording(string name, SnmpVariableSet said)
    {
        string path = Path.Combine(_folder, name);
        said.SaveSnmprec(path);
        return path;
    }

    [Theory]
    [InlineData("ifOperStatus,ifDescr")]
    [InlineData("8,2")]
    public async Task A_table_of_some_columns_has_those_in_the_order_asked(string columns)
    {
        (int code, string output, string error) = await Cli.RunAsync("table", _at, "ifTable", "--columns", columns, "--output", "csv");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal(["index,ifOperStatus,ifDescr", "1,up,Gi1/0/1", "2,down,Gi1/0/2"], output.ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public async Task A_scopes_table_takes_columns_too_and_a_column_it_lacks_is_refused_naming_the_ones_it_has()
    {
        (int code, string output, _) = await Cli.RunAsync("table", "campus", "ifTable", "--columns", "ifDescr", "--output", "csv", "--config", _config);
        Assert.Equal(0, code);
        Assert.StartsWith("target,index,ifDescr", output, StringComparison.Ordinal);
        Assert.Contains("sw-1,2,Gi1/0/2", output, StringComparison.Ordinal);

        (code, _, string error) = await Cli.RunAsync("table", _at, "ifTable", "--columns", "ifNope");
        Assert.Equal(CliExit.Usage, code);
        Assert.Contains("ifTable has no column 'ifNope'; it has ifIndex, ifDescr,", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Watch_reads_a_devices_objects_over_and_over_without_a_config()
    {
        (int code, string output, string error) = await Cli.RunAsync("watch", _at, "sysName.0", "ifOperStatus.2", "--interval", "50ms", "--first", "4");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal(["sysName.0 = sw-1", "ifOperStatus.2 = down", "sysName.0 = sw-1", "ifOperStatus.2 = down"], output.ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public async Task Watch_reads_a_scope_whose_config_polls_nothing()
    {
        (int code, string output, _) = await Cli.RunAsync("watch", "campus", "sysName.0", "--interval", "50ms", "--first", "2", "--config", _config);

        Assert.Equal(0, code);
        Assert.Equal(["sw-1\tsysName.0 = sw-1", "sw-1\tsysName.0 = sw-1"], output.ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Theory]
    [InlineData("say what to read from sw-1, as fathom watch sw-1 ifOperStatus", "watch", "sw-1")]
    [InlineData("--interval says how often to read a target's objects", "watch", "--interval", "1s")]
    [InlineData("give one or the other", "watch", "sw-1", "sysName.0", "--watch", "ports")]
    [InlineData("no loaded MIB defines", "watch", "sw-1", "notAnObject")]
    public async Task A_watch_that_does_not_say_what_it_watches_is_refused(string said, params string[] args)
    {
        (int code, _, string error) = await Cli.RunAsync([.. args, "--config", _config]);

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compare_says_what_changed_between_a_recording_and_the_device()
    {
        string before = Recording("before.snmprec", Said(second: 1, octets: 7));

        (int code, string output, string error) = await Cli.RunAsync("compare", before, "sw-1", "--exclude-counters", "--config", _config);
        Assert.Equal((0, ""), (code, error));
        Assert.Equal("~ ifOperStatus.2: up -> down", output.Trim());

        (_, output, _) = await Cli.RunAsync("compare", before, _at, "--output", "jsonl");
        string[] rows = output.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        Assert.Equal(2, rows.Length);
        using var counter = JsonDocument.Parse(rows[1]);
        Assert.Equal(("changed", "ifInOctets.1", "7", "100"),
            (counter.RootElement.GetProperty("change").GetString(), counter.RootElement.GetProperty("object").GetString(), counter.RootElement.GetProperty("before").GetString(), counter.RootElement.GetProperty("after").GetString()));
    }

    /// <summary>A recording of one table is set against that much of the device: the rest of it is not new.</summary>
    [Fact]
    public async Task A_recording_of_a_branch_is_compared_with_that_branch()
    {
        string before = Recording("ports.snmprec", Said().Subtree("ifTable"));

        (int code, string output, string error) = await Cli.RunAsync("compare", before, _at);

        Assert.Equal((0, ""), (code, output));
        Assert.Contains("are the same", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compare_marks_what_is_only_on_one_side()
    {
        string before = Recording("one.snmprec", SnmpVariableSet.From([Text("1.3.6.1.2.1.1.5.0", "a"), Text("1.3.6.1.2.1.1.6.0", "here")]));
        string after = Recording("two.snmprec", SnmpVariableSet.From([Text("1.3.6.1.2.1.1.4.0", "me"), Text("1.3.6.1.2.1.1.5.0", "a")]));

        (_, string output, _) = await Cli.RunAsync("compare", before, after);
        Assert.Equal(["+ sysContact.0 = me", "- sysLocation.0 = here"], output.ReplaceLineEndings("\n").TrimEnd().Split('\n'));

        (_, output, _) = await Cli.RunAsync("compare", before, after, "--subtree", "sysContact");
        Assert.Equal("+ sysContact.0 = me", output.Trim());
    }

    [Theory]
    [InlineData("campus", "is a scope; compare sets one device or recording against another")]
    [InlineData("gone.snmprec", "the recording 'gone.snmprec' does not exist")]
    public async Task Compare_refuses_what_is_no_side(string side, string said)
    {
        (int code, _, string error) = await Cli.RunAsync("compare", side, "sw-1", "--config", _config);

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identify_leads_with_the_vendor_the_model_the_version_and_the_serial_number()
    {
        (int code, string output, string error) = await Cli.RunAsync("identify", "--config", _config);
        Assert.Equal((0, ""), (code, error));
        Assert.StartsWith("sw-1\tExample Systems\tEX-2960-24\t15.2(7)E8\tFOC1234X0AB", output, StringComparison.Ordinal);

        (_, output, _) = await Cli.RunAsync("identify", "--config", _config, "--output", "json");
        using var json = JsonDocument.Parse(output);
        Assert.Equal("FOC1234X0AB", Assert.Single(json.RootElement.EnumerateArray()).GetProperty("serial").GetString());
    }
}
