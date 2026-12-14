// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>--output</c>: the same records, in the form the reader needs.</b> <c>text</c> is the command's own lines
/// (<c>name = value</c>, rendered by the MIB); <c>table</c> aligned columns; <c>json</c> one array of objects a
/// program parses — target, object, OID, type, the rendered value and the raw value where they differ;
/// <c>csv</c> the same columns with a header, quoted as RFC 4180 says.
/// </summary>
public sealed class OutputTests : IAsyncLifetime
{
    private ISnmpListener _device = null!;

    public ValueTask InitializeAsync()
    {
        _device = SnmpVariableSet.From(
            [
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Linux core-1, \"edge\""u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(360000)),
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.6.1"), SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E])),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.1"), SnmpValue.Integer(2)),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.2"), SnmpValue.Integer(2)),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.2"), SnmpValue.OctetString("eth1"u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.2"), SnmpValue.Integer(1)),
            ], SnmpMib.Default).Serve();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _device.DisposeAsync();

    private string Address => $"127.0.0.1:{_device.EndPoint.Port}";

    private static JsonElement[] Json(string output)
    {
        using JsonDocument configuration = JsonDocument.Parse(output);
        Assert.Equal(JsonValueKind.Array, configuration.RootElement.ValueKind);
        return [.. configuration.RootElement.EnumerateArray().Select(element => element.Clone())];
    }

    // ── json ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A read as JSON: one array, an object a sample, the value as the MIB renders it and the raw value beside it.</summary>
    [Fact]
    public async Task Get_as_json_is_one_array_of_samples_with_rendered_and_raw_values()
    {
        (int code, string output, string error) = await Cli.RunAsync("get", Address, "sysName.0", "ifAdminStatus.1", "ifPhysAddress.1", "sysUpTime.0", "--output", "json");

        Assert.True(code == 0, error);
        JsonElement[] samples = Json(output);
        Assert.Equal(4, samples.Length);

        JsonElement name = samples[0];
        Assert.Equal(Address, name.GetProperty("target").GetString());
        Assert.Equal("sysName.0", name.GetProperty("object").GetString());
        Assert.Equal("1.3.6.1.2.1.1.5.0", name.GetProperty("oid").GetString());
        Assert.Equal("OctetString", name.GetProperty("type").GetString());
        Assert.Equal("core-1", name.GetProperty("value").GetString());
        Assert.Equal(JsonValueKind.Null, name.GetProperty("raw").ValueKind);        // the rendering is the value

        Assert.Equal("down", samples[1].GetProperty("value").GetString());           // an enumeration by its label ...
        Assert.Equal(2, samples[1].GetProperty("raw").GetInt64());                    // ... and its number
        Assert.Equal("00:1A:2B:3C:4D:5E", samples[2].GetProperty("value").GetString());
        Assert.Equal("Integer", samples[1].GetProperty("type").GetString());
        Assert.Equal(360000, samples[3].GetProperty("raw").GetInt64());               // TimeTicks, as counted
    }

    [Theory]
    [InlineData("walk", "ifDescr")]
    [InlineData("get", "sysDescr.0", "--next")]
    public async Task Walk_and_next_as_json_parse(params string[] command)
    {
        (int code, string output, string error) = await Cli.RunAsync([command[0], Address, .. command[1..], "--output", "json"]);

        Assert.True(code == 0, error);
        Assert.NotEmpty(Json(output));
    }

    /// <summary>Nothing found is an empty array, still JSON a program can parse.</summary>
    [Fact]
    public async Task A_walk_that_finds_nothing_is_an_empty_array()
    {
        (int code, string output, string error) = await Cli.RunAsync("walk", Address, "1.3.6.1.4.1.99999", "--output", "json");

        Assert.True(code == 0, error);
        Assert.Empty(Json(output));
    }

    /// <summary>A table as JSON: an object a row, its index and its columns rendered by the MIB.</summary>
    [Fact]
    public async Task Table_as_json_is_one_object_per_row()
    {
        (int code, string output, string error) = await Cli.RunAsync("table", Address, "ifTable", "--output", "json");

        Assert.True(code == 0, error);
        JsonElement[] rows = Json(output);
        Assert.Equal(2, rows.Length);
        Assert.Equal("1", rows[0].GetProperty("index").GetString());
        Assert.Equal("eth0", rows[0].GetProperty("ifDescr").GetString());
        Assert.Equal("down", rows[0].GetProperty("ifAdminStatus").GetString());
        Assert.Equal("", rows[1].GetProperty("ifPhysAddress").GetString());          // a cell the row lacks is empty
    }

    [Fact]
    public async Task Probe_as_json_carries_booleans_and_round_trips()
    {
        (int code, string output, string error) = await Cli.RunAsync("probe", Address, "--output", "json");

        Assert.True(code == 0, error);
        JsonElement probe = Assert.Single(Json(output));
        Assert.True(probe.GetProperty("answers").GetBoolean());
        Assert.Equal("core-1", probe.GetProperty("sys_name").GetString());
        Assert.Equal(JsonValueKind.Number, probe.GetProperty("round_trip_ms").ValueKind);
    }

    [Fact]
    public async Task Describe_and_resolve_as_json_parse()
    {
        JsonElement node = Assert.Single(Json((await Cli.RunAsync("describe", "ifAdminStatus", "--output", "json")).Out));
        Assert.Equal("1.3.6.1.2.1.2.2.1.7", node.GetProperty("oid").GetString());
        Assert.Contains("down(2)", node.GetProperty("enumeration").GetString(), StringComparison.Ordinal);

        JsonElement resolved = Assert.Single(Json((await Cli.RunAsync("resolve", "sysName", "--output", "json")).Out));
        Assert.Equal("sysName", resolved.GetProperty("name").GetString());
        Assert.Equal("1.3.6.1.2.1.1.5", resolved.GetProperty("oid").GetString());
    }

    /// <summary>A set's answer as JSON stays JSON: the question goes to stderr, never into the array.</summary>
    [Fact]
    public async Task A_set_s_answer_as_json_parses()
    {
        await using ISnmpListener writable = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("rack 4"u8.ToArray()))], SnmpMib.Default)
            .Serve(community: "public", writeCommunity: "private");

        (int code, string output, string error) = await Cli.RunAsync(
            Cli.Answering("y"), new Dictionary<string, string>(), "set", $"127.0.0.1:{writable.EndPoint.Port}", "sysLocation.0", "rack 9", "--community", "private", "--output", "json");

        Assert.True(code == 0, error);
        Assert.Equal("rack 9", Assert.Single(Json(output)).GetProperty("value").GetString());
    }

    // ── csv ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>CSV has a header and one line a sample; a value with a comma or a quote is quoted, its quotes doubled.</summary>
    [Fact]
    public async Task Get_as_csv_has_a_header_and_quotes_what_needs_quoting()
    {
        (int code, string output, string error) = await Cli.RunAsync("get", Address, "sysName.0", "sysDescr.0", "--output", "csv");

        Assert.True(code == 0, error);
        string[] lines = Cli.Lines(output);
        Assert.Equal("target,object,oid,type,value,raw,at", lines[0]);
        Assert.StartsWith($"{Address},sysName.0,1.3.6.1.2.1.1.5.0,OctetString,core-1,,", lines[1], StringComparison.Ordinal);
        Assert.StartsWith($"{Address},sysDescr.0,1.3.6.1.2.1.1.1.0,OctetString,\"Linux core-1, \"\"edge\"\"\",,", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Table_as_csv_has_the_columns_as_its_header()
    {
        (int code, string output, string error) = await Cli.RunAsync("table", Address, "ifTable", "--output", "csv");

        Assert.True(code == 0, error);
        string[] lines = Cli.Lines(output);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("index,ifIndex,ifDescr", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("1,1,eth0", lines[1], StringComparison.Ordinal);
    }

    /// <summary>Nothing found is the header alone: a CSV with no rows, not an empty file.</summary>
    [Fact]
    public async Task A_walk_that_finds_nothing_as_csv_is_the_header_alone()
    {
        (int code, string output, _) = await Cli.RunAsync("walk", Address, "1.3.6.1.4.1.99999", "--output", "csv");

        Assert.Equal(0, code);
        Assert.Equal("target,object,oid,type,value,raw,at", output.Trim());
    }

    // ── table and text ─────────────────────────────────────────────────────────────────────────────

    /// <summary>A table is aligned: every column starts where its header does.</summary>
    [Fact]
    public async Task Get_as_a_table_aligns_its_columns_under_a_header()
    {
        (int code, string output, string error) = await Cli.RunAsync("get", Address, "sysName.0", "ifAdminStatus.1", "--output", "table");

        Assert.True(code == 0, error);
        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
        Assert.Equal(3, lines.Length);
        int value = lines[0].IndexOf("value", StringComparison.Ordinal);
        Assert.True(value > 0);
        Assert.Equal("core-1", lines[1][value..].Split(' ')[0]);
        Assert.Equal("down", lines[2][value..].Split(' ')[0]);
    }

    [Fact]
    public async Task Text_is_the_default_and_can_be_asked_for()
    {
        (_, string asked, _) = await Cli.RunAsync("get", Address, "sysName.0", "--output", "text");
        (_, string defaulted, _) = await Cli.RunAsync("get", Address, "sysName.0");

        Assert.Equal("sysName.0 = core-1", asked.Trim());
        Assert.Equal(asked, defaulted);
    }

    [Theory]
    [InlineData("yaml")]
    [InlineData("")]
    public async Task An_output_format_nobody_has_is_a_usage_error(string format)
    {
        (int code, string output, string error) = await Cli.RunAsync("get", Address, "sysName.0", "--output", format);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("--output", error, StringComparison.Ordinal);
    }
}
