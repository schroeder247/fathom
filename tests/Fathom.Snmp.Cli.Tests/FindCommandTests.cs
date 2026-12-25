// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary><b><c>fathom find</c></b>: the switch and port a machine is on, by its MAC or IP address.</summary>
public sealed class FindCommandTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-find-").FullName;
    private ISnmpListener _switch = null!;
    private string _config = null!;

    private static Varbind Mac(string oid) => new(Oid.Parse(oid), SnmpValue.OctetString((byte[])[0xA4, 0x5E, 0x60, 1, 0, 0x0C]));

    public ValueTask InitializeAsync()
    {
        _switch = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.17.1.4.1.2.7"), SnmpValue.Integer(107)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.17.4.3.1.2.164.94.96.1.0.12"), SnmpValue.Integer(7)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.1.107"), SnmpValue.OctetString("Gi1/0/7"u8.ToArray())),
            Mac("1.3.6.1.2.1.4.22.1.2.3.10.0.1.12"),
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.22.1.2.3.10.0.1.13"), SnmpValue.OctetString((byte[])[2, 0, 0, 0, 0, 1])),
        ]).Serve();
        _config = Path.Combine(_folder, "fathom.yaml");
        File.WriteAllText(_config, $$"""
            Fathom:
              Environments:
                campus:
                  Targets:
                    sw-1: { Address: "127.0.0.1:{{_switch.EndPoint.Port}}" }
            """);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _switch.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("a45e.6001.000c")]
    [InlineData("10.0.1.12")]
    public async Task Find_says_the_switch_and_the_port(string machine)
    {
        (int code, string output, string error) = await Cli.RunAsync("find", machine, "--config", _config);

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("sw-1    Gi1/0/7", output, StringComparison.Ordinal);
        Assert.Contains("A4:5E:60:01:00:0C", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Find_with_path_says_which_port_it_is_on()
    {
        (int code, string output, _) = await Cli.RunAsync("find", "10.0.1.12", "campus", "--path", "--output", "json", "--config", _config);

        Assert.Equal(0, code);
        using var json = JsonDocument.Parse(output);
        JsonElement seen = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(("10.0.1.12", true), (seen.GetProperty("address").GetString(), seen.GetProperty("here").GetBoolean()));
    }

    [Theory]
    [InlineData("10.0.1.99", "ARP table", CliExit.Failed)]
    [InlineData("10.0.1.13", "sw-1 has '02:00:00:00:00:01' for it, but no switch here has that on a port", CliExit.Failed)]
    [InlineData("02:00:00:00:00:02", "no switch here has it on a port", CliExit.Failed)]
    [InlineData("core-1", "neither a MAC address nor an IP address", CliExit.Usage)]
    public async Task What_is_not_found_says_how_far_it_got(string machine, string said, int exit)
    {
        (int code, _, string error) = await Cli.RunAsync("find", machine, "--config", _config);

        Assert.Equal(exit, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }
}
