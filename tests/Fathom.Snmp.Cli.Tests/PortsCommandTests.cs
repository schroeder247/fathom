// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary><b><c>fathom ports</c></b>: a device's ports in one list, by address or over a scope, and the ones that are down, losing packets or busy.</summary>
public sealed class PortsCommandTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-ports-").FullName;
    private ISnmpListener _switch = null!;

    public ValueTask InitializeAsync()
    {
        static IfMib.IfEntry Port(int index, IfMib.IfAdminStatusValue admin, IfMib.IfOperStatusValue oper, uint errors) => new()
        {
            Index = [(uint)index],
            IfIndex = index,
            IfDescr = $"Gi1/0/{index}",
            IfSpeed = 1_000_000_000,
            IfAdminStatus = admin,
            IfOperStatus = oper,
            IfLastChange = TimeSpan.FromHours(20),
            IfInErrors = new Counter32(errors),
            IfOutErrors = new Counter32(0),
            IfInDiscards = new Counter32(0),
            IfOutDiscards = new Counter32(0),
            IfInOctets = new Counter32(1_000),
            IfOutOctets = new Counter32(1_000),
        };
        _switch = SnmpVariableSet.From([new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(24 * 360_000))])
            .With(SnmpVariableSet.From(
            [
                Port(1, IfMib.IfAdminStatusValue.Up, IfMib.IfOperStatusValue.Up, 0),
                Port(2, IfMib.IfAdminStatusValue.Up, IfMib.IfOperStatusValue.Down, 0),
                Port(3, IfMib.IfAdminStatusValue.Down, IfMib.IfOperStatusValue.Down, 0),
                Port(4, IfMib.IfAdminStatusValue.Up, IfMib.IfOperStatusValue.Up, 12),
            ])).Serve();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _switch.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private string Address => $"127.0.0.1:{_switch.EndPoint.Port}";

    [Fact]
    public async Task Ports_of_an_address_are_each_a_line_a_person_reads()
    {
        (int code, string output, string error) = await Cli.RunAsync("ports", Address);

        Assert.Equal(("", 0), (error, code));
        string[] lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal(5, lines.Length);
        Assert.Equal("target\tport\tstatus\tsince\tspeed\terrors\tdiscards\talias", lines[0]);
        Assert.EndsWith("\tGi1/0/1\tup\t4h 0m\t1 Gbps\t0\t0\t", lines[1], StringComparison.Ordinal);
        Assert.Contains("\tGi1/0/3\tdisabled\t", lines[3], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--down", "Gi1/0/2")]
    [InlineData("--errors", "Gi1/0/4")]
    public async Task A_filter_leaves_the_ports_it_names(string filter, string expected)
    {
        (int code, string output, _) = await Cli.RunAsync("ports", Address, filter, "--output", "json");

        Assert.Equal(0, code);
        using var ports = JsonDocument.Parse(output);
        Assert.Equal(expected, Assert.Single(ports.RootElement.EnumerateArray()).GetProperty("port").GetString());
    }

    /// <summary>A program reads the numbers, not <c>1 Gbps</c>; and an idle port watched is 0, not unknown.</summary>
    [Fact]
    public async Task Ports_watched_as_json_are_numbers()
    {
        (int code, string output, string error) = await Cli.RunAsync("ports", Address, "--over", "100ms", "--output", "json");

        Assert.True(code == 0, error);
        using var ports = JsonDocument.Parse(output);
        JsonElement first = ports.RootElement[0];
        Assert.Equal((1, 1_000_000_000, 14_400, 0), (first.GetProperty("index").GetInt32(), first.GetProperty("speed_bps").GetInt64(), first.GetProperty("since_seconds").GetInt32(), first.GetProperty("in_bps").GetDouble()));
        Assert.Equal("up", first.GetProperty("oper_status").GetString());
        Assert.Equal(0, first.GetProperty("busy_percent").GetDouble());

        (code, output, _) = await Cli.RunAsync("ports", Address, "--busy", "1", "--over", "100ms", "--output", "json");
        Assert.Equal(0, code);
        using var busy = JsonDocument.Parse(output);
        Assert.Empty(busy.RootElement.EnumerateArray());
    }

    /// <summary>A scope lists each device's ports under its name; the one that does not answer is named, and the exit code says some did.</summary>
    [Fact]
    public async Task Ports_of_a_scope_are_every_device_s_and_a_dark_one_is_named()
    {
        string configuration = Path.Combine(_folder, "fathom.yaml");
        File.WriteAllText(configuration, $$"""
            Fathom:
              Environments:
                lab:
                  Timeout: 00:00:00.300
                  Retries: 0
                  Targets:
                    core-1: { Address: "{{Address}}", Timeout: "00:00:05" }
                    core-2: { Address: "127.0.0.1:1" }
            """);

        (int code, string output, string error) = await Cli.RunAsync("ports", "lab", "--down", "--config", configuration);

        Assert.Equal(6, code);                                                                // some answered, not all
        Assert.Contains("core-1\tGi1/0/2\tdown", output, StringComparison.Ordinal);
        Assert.Contains("core-2", error, StringComparison.Ordinal);
        Assert.DoesNotContain("core-2", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--over", "soon")]
    [InlineData("--busy", "-1")]
    public async Task What_cannot_be_read_is_a_usage_error_naming_the_option(string option, string value)
    {
        (int code, _, string error) = await Cli.RunAsync("ports", Address, option, value);

        Assert.Equal(2, code);
        Assert.Contains(option, error, StringComparison.Ordinal);
    }
}
