// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom set</c> is <c>Set-SnmpValue</c>:</b> object–value pairs, each value typed by the object's MIB
/// (an enumeration's label, an OID's name, text), written in one PDU. A write changes a production device, so
/// it asks on a terminal — the module's High impact — <c>--yes</c> writes without asking, <c>--what-if</c> says
/// what it would write and sends nothing, and a script that gave neither is told about <c>--yes</c>.
/// </summary>
public sealed class SetTests : IAsyncLifetime
{
    private ISnmpListener _writable = null!;

    public ValueTask InitializeAsync()
    {
        _writable = SnmpVariableSet.From(
            [
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.4.0"), SnmpValue.OctetString("nobody"u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("rack 4"u8.ToArray())),
                new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.1"), SnmpValue.Integer(1)),
            ], SnmpMib.Default).Serve(community: "public", writeCommunity: "private");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _writable.DisposeAsync();

    private string Writable => $"127.0.0.1:{_writable.EndPoint.Port}";

    private async Task<string> LocationAsync() => (await Cli.RunAsync("get", Writable, "sysLocation.0")).Out.Trim();

    [Fact]
    public async Task Set_with_yes_writes_a_value_typed_by_the_MIB()
    {
        (int code, string output, string error) = await Cli.RunAsync("set", Writable, "sysLocation.0", "rack 9", "--community", "private", "--yes");

        Assert.True(code == 0, error);
        Assert.Equal("sysLocation.0 = rack 9", output.Trim());
        Assert.Equal("sysLocation.0 = rack 9", await LocationAsync());
    }

    /// <summary>An enumeration takes its label, as <c>Set-SnmpValue</c> does; several pairs are one PDU.</summary>
    [Fact]
    public async Task Set_takes_enumeration_labels_and_several_pairs_in_one_PDU()
    {
        (int code, string output, string error) = await Cli.RunAsync(
            "set", Writable, "sysContact.0", "noc@example.net", "ifAdminStatus.1", "down", "--community", "private", "--yes");

        Assert.True(code == 0, error);
        Assert.Equal(["sysContact.0 = noc@example.net", "ifAdminStatus.1 = down"], Cli.Lines(output));
    }

    [Theory]
    [InlineData("sysLocation.0")]                                          // no value
    [InlineData("ifAdminStatus.1", "sideways")]                            // a label the enumeration does not name
    [InlineData("thereIsNoSuchObject.0", "1")]                             // a name nothing defines
    public async Task Set_with_a_malformed_assignment_is_a_usage_error_and_writes_nothing(params string[] assignment)
    {
        (int code, string output, string error) = await Cli.RunAsync(["set", Writable, .. assignment, "--community", "private", "--yes"]);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.StartsWith("fathom:", error.TrimStart(), StringComparison.Ordinal);
        Assert.Equal("sysLocation.0 = rack 4", await LocationAsync());
    }

    /// <summary>A label the enumeration does not name is refused naming the labels it does.</summary>
    [Fact]
    public async Task A_wrong_label_is_refused_naming_the_labels()
    {
        (_, _, string error) = await Cli.RunAsync("set", Writable, "ifAdminStatus.1", "sideways", "--yes");

        Assert.Contains("down", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_set_is_the_device_s_answer()
    {
        (int code, _, string error) = await Cli.RunAsync("set", Writable, "sysLocation.0", "rack 9", "--yes");    // public reads only

        Assert.Equal(4, code);                                                    // refused: the principal may not write
        Assert.Contains("fathom:", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// A script — no terminal to ask on — that gave neither <c>--yes</c> nor <c>--what-if</c> is the command's
    /// fault (2), told about <c>--yes</c>, and nothing is written.
    /// </summary>
    [Fact]
    public async Task Without_a_terminal_set_needs_yes_and_writes_nothing()
    {
        (int code, string output, string error) = await Cli.RunAsync("set", Writable, "sysLocation.0", "rack 9", "--community", "private");

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("--yes", error, StringComparison.Ordinal);
        Assert.Equal("sysLocation.0 = rack 4", await LocationAsync());
    }

    /// <summary>On a terminal, set asks what it is about to write, and <c>y</c> writes it.</summary>
    [Theory]
    [InlineData("y")]
    [InlineData("yes")]
    [InlineData("Y")]
    public async Task On_a_terminal_set_asks_and_yes_writes(string answer)
    {
        (int code, string output, string error) = await Cli.RunAsync(
            Cli.Answering(answer), new Dictionary<string, string>(), "set", Writable, "sysLocation.0", "rack 9", "--community", "private");

        Assert.True(code == 0, error);
        Assert.Contains("sysLocation.0 = rack 9", error, StringComparison.Ordinal);      // the question names the write
        Assert.Contains("[y/N]", error, StringComparison.Ordinal);
        Assert.Equal("sysLocation.0 = rack 9", output.Trim());
        Assert.Equal("sysLocation.0 = rack 9", await LocationAsync());
    }

    /// <summary>Anything but yes — no, an empty line, the end of input — writes nothing; the operator chose, so it exits 0.</summary>
    [Theory]
    [InlineData("n")]
    [InlineData("")]
    [InlineData(null)]
    public async Task On_a_terminal_anything_but_yes_writes_nothing(string? answer)
    {
        CliTerminal terminal = answer is null ? Cli.Answering() : Cli.Answering(answer);

        (int code, string output, string error) = await Cli.RunAsync(
            terminal, new Dictionary<string, string>(), "set", Writable, "sysLocation.0", "rack 9", "--community", "private");

        Assert.Equal(0, code);
        Assert.Equal("", output);
        Assert.Contains("nothing written", error, StringComparison.Ordinal);
        Assert.Equal("sysLocation.0 = rack 4", await LocationAsync());
    }

    /// <summary><c>--what-if</c> says what it would write — the value as the MIB reads it — and sends nothing, terminal or not.</summary>
    [Fact]
    public async Task What_if_says_what_it_would_write_and_sends_nothing()
    {
        (int code, string output, string error) = await Cli.RunAsync(
            "set", Writable, "sysLocation.0", "rack 9", "ifAdminStatus.1", "2", "--community", "private", "--what-if");

        Assert.True(code == 0, error);
        Assert.Equal(
            [$"what if: set sysLocation.0 = rack 9 on {Writable}", $"what if: set ifAdminStatus.1 = down on {Writable}"],
            Cli.Lines(output));
        Assert.Equal("sysLocation.0 = rack 4", await LocationAsync());
    }

    /// <summary><c>--what-if</c> still refuses what could never be written: it checks the command, it just does not send it.</summary>
    [Fact]
    public async Task What_if_still_refuses_a_value_the_MIB_cannot_hold()
    {
        (int code, _, string error) = await Cli.RunAsync("set", Writable, "ifAdminStatus.1", "sideways", "--what-if");

        Assert.Equal(2, code);
        Assert.Contains("sideways", error, StringComparison.Ordinal);
    }
}
