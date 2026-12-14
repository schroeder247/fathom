// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>SNMPv3 as the module speaks it.</b> <c>--user</c> names the user and implies v3. A user the configuration's
/// <c>Security</c> section declares is used as declared; otherwise <c>--auth-protocol</c> and
/// <c>--priv-protocol</c> say the security level, and the passphrases come only from
/// <c>FATHOM_AUTH_PASSPHRASE</c>/<c>FATHOM_PRIV_PASSPHRASE</c> or a hidden prompt on a terminal — never from an
/// argument, which shell history and the process list would keep.
/// </summary>
public sealed class V3Tests : IAsyncLifetime
{
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0c, 0x0a, 0x0f, 0x0e];
    private static readonly Dictionary<string, string> Passphrases = new()
    {
        ["FATHOM_AUTH_PASSPHRASE"] = "auth-pass-1234",
        ["FATHOM_PRIV_PASSPHRASE"] = "priv-pass-1234",
    };

    private UdpSnmpListener _v3 = null!;
    private string _folder = null!;

    public ValueTask InitializeAsync()
    {
        SnmpVariableSet served = SnmpVariableSet.From(
            [
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("rack 4"u8.ToArray())),
            ], SnmpMib.Default);
        _v3 = new UdpSnmpListener(
            new SnmpAgent(served, writeUsers: ["ops"]), new IPEndPoint(IPAddress.Loopback, 0), new BerSnmpCodec(),
            usm: new UsmEngine(EngineId,
            [
                UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234")),
                UsmUsers.Define("reader", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")),
                UsmUsers.Define("guest", _ => { }),
            ]));
        _folder = Directory.CreateTempSubdirectory("fathom-v3-").FullName;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _v3.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private string V3 => $"127.0.0.1:{_v3.EndPoint.Port}";

    private static readonly string[] Ops = ["--user", "ops", "--auth-protocol", "SHA-256", "--priv-protocol", "AES"];

    [Theory]
    [InlineData("sysName.0 = core-1", "get", "sysName.0")]
    [InlineData("sysLocation.0 = rack 4", "get", "sysName.0", "--next")]
    [InlineData("sysName.0 = core-1", "walk", "system")]
    public async Task Every_read_speaks_v3_as_a_user_with_passphrases_from_the_environment(string expected, params string[] command)
    {
        (int code, string output, string error) = await Cli.RunAsync(CliTerminal.None, Passphrases, [command[0], V3, .. command[1..], .. Ops]);

        Assert.True(code == 0, error);
        Assert.Contains(expected, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_writes_as_a_v3_user()
    {
        (int code, string output, string error) = await Cli.RunAsync(CliTerminal.None, Passphrases, ["set", V3, "sysLocation.0", "rack 9", "--yes", .. Ops]);

        Assert.True(code == 0, error);
        Assert.Equal("sysLocation.0 = rack 9", output.Trim());
    }

    /// <summary>The level follows from what is given: no protocol is noAuthNoPriv, an authentication protocol alone authNoPriv.</summary>
    [Theory]
    [InlineData("guest")]
    [InlineData("reader", "--auth-protocol", "HmacSha256")]
    public async Task The_security_level_follows_from_the_protocols_given(string user, params string[] protocols)
    {
        (int code, string output, string error) = await Cli.RunAsync(CliTerminal.None, Passphrases, ["get", V3, "sysName.0", "--user", user, .. protocols]);

        Assert.True(code == 0, error);
        Assert.Equal("sysName.0 = core-1", output.Trim());
    }

    [Fact]
    public async Task A_known_engine_id_is_used_as_given()
    {
        (int code, string output, string error) = await Cli.RunAsync(
            CliTerminal.None, Passphrases, ["get", V3, "sysName.0", "--engine-id", "0x" + Convert.ToHexString(EngineId), .. Ops]);

        Assert.True(code == 0, error);
        Assert.Equal("sysName.0 = core-1", output.Trim());
    }

    /// <summary>A user the configuration's Security section declares is used as declared: no protocols, no passphrases on this side.</summary>
    [Fact]
    public async Task A_user_the_configuration_declares_is_used_as_declared()
    {
        string configuration = Path.Combine(_folder, "secure.yaml");
        await File.WriteAllTextAsync(configuration, """
            Fathom:
              Security:
                Users:
                  - { Name: ops, Auth: HmacSha256, AuthPassword: auth-pass-1234, Priv: Aes128, PrivPassword: priv-pass-1234 }
            """, TestContext.Current.CancellationToken);

        (int code, string output, string error) = await Cli.RunAsync("get", V3, "sysName.0", "--config", configuration, "--user", "ops");

        Assert.True(code == 0, error);
        Assert.Equal($"{V3}\tsysName.0 = core-1", output.Trim());           // with a configuration, every line names its target
    }

    /// <summary>On a terminal with no passphrase in the environment, fathom asks for each one — hidden — and uses it.</summary>
    [Fact]
    public async Task On_a_terminal_a_missing_passphrase_is_asked_for()
    {
        (int code, string output, string error) = await Cli.RunAsync(
            Cli.Answering("auth-pass-1234", "priv-pass-1234"), new Dictionary<string, string>(), ["get", V3, "sysName.0", .. Ops]);

        Assert.True(code == 0, error);
        Assert.Equal("sysName.0 = core-1", output.Trim());
        Assert.Contains("authentication passphrase for ops", error, StringComparison.Ordinal);
        Assert.Contains("privacy passphrase for ops", error, StringComparison.Ordinal);
        Assert.DoesNotContain("auth-pass-1234", error, StringComparison.Ordinal);
    }

    /// <summary>Without a terminal, a missing passphrase is the command's fault, naming the variable it is read from.</summary>
    [Fact]
    public async Task Without_a_terminal_a_missing_passphrase_names_its_environment_variable()
    {
        (int code, _, string error) = await Cli.RunAsync(["get", V3, "sysName.0", .. Ops]);

        Assert.Equal(2, code);
        Assert.Contains("FATHOM_AUTH_PASSPHRASE", error, StringComparison.Ordinal);
    }

    /// <summary>The reviewer's case: v3 with no user timed out instead of saying what was missing.</summary>
    [Fact]
    public async Task V3_without_a_user_is_a_usage_error_naming_user()
    {
        (int code, string output, string error) = await Cli.RunAsync("get", V3, "sysName.0", "--snmp-version", "3", "--timeout", "1s");

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("--user", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--auth-protocol", "SHA-1024")]                                   // a protocol nobody has
    [InlineData("--priv-protocol", "AES")]                                        // privacy without authentication
    [InlineData("--engine-id", "not-hex")]                                        // an engine id that is not hex
    [InlineData("--snmp-version", "2c")]                                          // a user, at a version that has none
    public async Task A_v3_request_that_cannot_work_is_a_usage_error(params string[] words)
    {
        (int code, string output, string error) = await Cli.RunAsync(CliTerminal.None, Passphrases, ["get", V3, "sysName.0", "--user", "ops", "--timeout", "1s", .. words]);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.StartsWith("fathom:", error.TrimStart(), StringComparison.Ordinal);
    }

    /// <summary>A passphrase shorter than RFC 3414 §11.2 allows is refused before anything is sent.</summary>
    [Fact]
    public async Task A_passphrase_too_short_to_localize_is_a_usage_error()
    {
        (int code, _, string error) = await Cli.RunAsync(
            CliTerminal.None, new Dictionary<string, string> { ["FATHOM_AUTH_PASSPHRASE"] = "short" }, "get", V3, "sysName.0", "--user", "reader", "--auth-protocol", "SHA-256");

        Assert.Equal(2, code);
        Assert.StartsWith("fathom:", error.TrimStart(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_configuration_with_no_Fathom_root_is_a_usage_error_naming_the_file()
    {
        string configuration = Path.Combine(_folder, "noroot.yaml");
        await File.WriteAllTextAsync(configuration, "Environments:\n  lab: {}\n", TestContext.Current.CancellationToken);

        (int code, _, string error) = await Cli.RunAsync("get", "core-1", "sysName.0", "--config", configuration);

        Assert.Equal(2, code);
        Assert.Contains(configuration, error, StringComparison.Ordinal);
    }
}
