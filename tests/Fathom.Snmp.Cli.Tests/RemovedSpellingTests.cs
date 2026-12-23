// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>fathom is not a Net-SNMP clone, and says so helpfully.</b> The old net-snmp-shaped spellings are gone —
/// no hidden aliases — and each one is refused as the command's fault (2) with the word that replaced it, before
/// anything is sent. Nothing listens at the address used here, so a spelling that slipped through would show
/// as a timeout (1), not a pass.
/// </summary>
public sealed class RemovedSpellingTests
{
    private const string Nowhere = "127.0.0.1:9";

    [Theory]
    [InlineData("-c", "public", "-c is not an option; use --community")]
    [InlineData("-v", "2c", "-v is not an option; use --snmp-version")]
    [InlineData("-V", null, "-V is not an option; use --version")]
    [InlineData("-t", "5", "-t is not an option; use --timeout")]
    [InlineData("-u", "ops", "-u is not an option; use --user")]
    [InlineData("-l", "authPriv", "-l is not an option; the security level follows from --auth-protocol and --priv-protocol")]
    [InlineData("-a", "SHA", "-a is not an option; use --auth-protocol")]
    [InlineData("-x", "AES", "-x is not an option; use --priv-protocol")]
    [InlineData("-e", "0x80", "-e is not an option; use --engine-id")]
    [InlineData("-Cn", "1", "-Cn is not an option")]
    [InlineData("-Cr", "10", "-Cr is not an option; use fathom walk --page-size")]
    [InlineData("-p", "fathom.yaml", "-p is not an option; use --config")]
    [InlineData("--document", "fathom.yaml", "--document is not an option; use --config")]
    [InlineData("--plan", "fathom.yaml", "--plan is not an option; use --config")]
    [InlineData("-f", "zabbix", "-f is not an option; use --format")]
    [InlineData("-T", "Acme", "-T is not an option; use --template-name")]
    [InlineData("--template", "Acme", "--template is not an option; use --template-name")]
    [InlineData("-m", "mibs", "-m is not an option; use --mibs")]
    public async Task A_removed_option_is_refused_naming_its_replacement(string option, string? value, string expected)
    {
        (int code, string output, string error) = await Cli.RunAsync(["get", Nowhere, "sysName.0", option, .. value is null ? Array.Empty<string>() : [value]]);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    /// <summary>Net-SNMP's joined GETBULK counts (<c>-Cn1</c>, <c>-Cr25</c>) are refused the same way.</summary>
    [Theory]
    [InlineData("-Cn1", "-Cn is not an option")]
    [InlineData("-Cr25", "-Cr is not an option; use fathom walk --page-size")]
    public async Task A_joined_getbulk_count_is_refused_naming_its_replacement(string word, string expected)
    {
        (int code, _, string error) = await Cli.RunAsync("walk", Nowhere, "system", word);

        Assert.Equal(2, code);
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    /// <summary>
    /// A passphrase is never a command-line argument: shell history and the process list keep what is typed
    /// there. The old <c>-A</c>/<c>-X</c> are refused saying where a passphrase comes from instead, and the
    /// passphrase given is not repeated in the error.
    /// </summary>
    [Theory]
    [InlineData("-A", "FATHOM_AUTH_PASSPHRASE")]
    [InlineData("-X", "FATHOM_PRIV_PASSPHRASE")]
    public async Task A_passphrase_on_the_command_line_is_refused_naming_the_environment_variable(string option, string variable)
    {
        const string Secret = "do-not-echo-me-1234";

        (int code, string output, string error) = await Cli.RunAsync("get", Nowhere, "sysName.0", "--user", "ops", option, Secret);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains($"{option} is not an option", error, StringComparison.Ordinal);
        Assert.Contains(variable, error, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("getnext", "getnext is not a command; use fathom get --next")]
    [InlineData("traps", "traps is not a command; use fathom trap listen")]
    [InlineData("export", "export is not a command; use fathom template")]
    [InlineData("snapshot", "snapshot is not a command; use fathom record")]
    [InlineData("bulkget", "bulkget is not a command; use fathom walk --page-size")]
    [InlineData("translate", "translate is not a command; use fathom resolve")]
    public async Task A_removed_command_is_refused_naming_its_replacement(string command, string expected)
    {
        (int code, string output, string error) = await Cli.RunAsync(command, Nowhere, "sysName");

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains(expected, error, StringComparison.Ordinal);
        Assert.Contains("see: fathom --help", error, StringComparison.Ordinal);     // not the help of a command that is gone
    }

    /// <summary>An option nobody has is refused as an option, not looked up as an object name.</summary>
    [Fact]
    public async Task An_unknown_option_is_refused_as_an_option()
    {
        (int code, _, string error) = await Cli.RunAsync("get", Nowhere, "sysName.0", "--frobnicate");

        Assert.Equal(2, code);
        Assert.Contains("'--frobnicate' is not an option", error, StringComparison.Ordinal);
    }

    /// <summary><c>set</c> takes object–value pairs typed by the MIB; a Net-SNMP type letter is refused saying so.</summary>
    [Theory]
    [InlineData("sysContact.0", "s", "noc@example.net")]
    [InlineData("sysLocation.0", "=", "rack 9")]
    public async Task A_set_type_letter_is_refused_saying_the_MIB_types_the_value(params string[] assignment)
    {
        (int code, string output, string error) = await Cli.RunAsync(["set", Nowhere, .. assignment, "--yes"]);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("no type letters", error, StringComparison.Ordinal);
    }
}
