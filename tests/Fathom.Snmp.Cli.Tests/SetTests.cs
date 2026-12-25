// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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

    // ── a scope: every device beneath it ───────────────────────────────────────────────────────────

    // Two devices that take the write, and dark, which nothing answers for, between them.
    private async Task<(ISnmpListener Second, string File)> ScopeAsync(bool dark)
    {
        ISnmpListener second = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("rack 5"u8.ToArray()))], SnmpMib.Default)
            .Serve(community: "public", writeCommunity: "private");
        string file = Path.Combine(TestFolder.Create("set-scope"), "fathom.yaml");
        await File.WriteAllTextAsync(file, $$"""
            Fathom:
              Environments:
                campus:
                  Community: private
                  Timeout: 300ms
                  Retries: 0
                  Scopes:
                    hq:
                      Targets:
                        a: { Address: "{{Writable}}" }
                        {{(dark ? $"dark: {{ Address: \"127.0.0.1:{FreePort.Next()}\" }}" : "")}}
                        z: { Address: "127.0.0.1:{{second.EndPoint.Port}}" }
            """, TestContext.Current.CancellationToken);
        return (second, file);
    }

    private static async Task<string> LocationAsync(ISnmpListener device)
        => (await Cli.RunAsync("get", $"127.0.0.1:{device.EndPoint.Port}", "sysLocation.0")).Out.Trim();

    [Fact]
    public async Task Set_on_a_scope_writes_every_device_beneath_it()
    {
        (ISnmpListener second, string file) = await ScopeAsync(dark: false);
        await using (second)
        {
            (int code, string output, string error) = await Cli.RunAsync("set", "campus/hq", "sysLocation", "rack 9", "--yes", "--config", file);

            Assert.True(code == 0, error);
            Assert.Equal(["a\tsysLocation.0 = rack 9", "z\tsysLocation.0 = rack 9"], Cli.Lines(output).Order());
            Assert.Equal("sysLocation.0 = rack 9", await LocationAsync());
            Assert.Equal("sysLocation.0 = rack 9", await LocationAsync(second));
        }
    }

    /// <summary>One device that fails stops none of the others, and cannot be missed: its own line, a count, and the partial code, under --quiet too.</summary>
    [Fact]
    public async Task A_device_that_fails_is_named_counted_and_stops_no_other()
    {
        (ISnmpListener second, string file) = await ScopeAsync(dark: true);
        await using (second)
        {
            (int code, string output, string error) = await Cli.RunAsync("set", "campus", "sysLocation", "rack 9", "--yes", "--quiet", "--config", file);

            Assert.Equal(CliExit.Partial, code);
            Assert.Equal(["a\tsysLocation.0 = rack 9", "z\tsysLocation.0 = rack 9"], Cli.Lines(output).Order());
            string[] said = Cli.Lines(error);
            Assert.Equal(2, said.Length);
            Assert.StartsWith("fathom: dark: ", said[0], StringComparison.Ordinal);
            Assert.Contains("read it back", said[0], StringComparison.Ordinal);
            Assert.Equal("fathom: 1 of 3 devices did not take the write: dark", said[1]);
        }
    }

    [Fact]
    public async Task What_if_on_a_scope_names_every_device_and_sends_nothing()
    {
        (ISnmpListener second, string file) = await ScopeAsync(dark: false);
        await using (second)
        {
            (int code, string output, string error) = await Cli.RunAsync("set", "campus", "sysLocation", "rack 9", "--what-if", "--config", file);

            Assert.True(code == 0, error);
            Assert.Equal(["what if: set sysLocation.0 = rack 9 on a", "what if: set sysLocation.0 = rack 9 on z"], Cli.Lines(output).Order());
            Assert.Equal("sysLocation.0 = rack 4", await LocationAsync());
            Assert.Equal("sysLocation.0 = rack 5", await LocationAsync(second));
        }
    }

    /// <summary>A script is told how many devices it was about to change.</summary>
    [Fact]
    public async Task Without_a_terminal_a_scope_needs_yes_and_says_how_many_devices()
    {
        (ISnmpListener second, string file) = await ScopeAsync(dark: false);
        await using (second)
        {
            (int code, _, string error) = await Cli.RunAsync("set", "campus", "sysLocation", "rack 9", "--config", file);

            Assert.Equal(2, code);
            Assert.Contains("set changes 2 devices", error, StringComparison.Ordinal);
            Assert.Equal("sysLocation.0 = rack 4", await LocationAsync());
        }
    }

    /// <summary>Each device is asked about in turn, as the module asks; <c>a</c> is the rest too, and <c>q</c> or no answer none of them.</summary>
    [Theory]
    [InlineData("rack 9", "rack 5", "y", "n")]
    [InlineData("rack 4", "rack 9", "n", "y")]
    [InlineData("rack 9", "rack 9", "a")]
    [InlineData("rack 4", "rack 5", "q")]
    [InlineData("rack 9", "rack 5", "y")]
    [InlineData("rack 4", "rack 5", "", "")]
    public async Task On_a_terminal_each_device_of_a_scope_is_asked_about(string first, string last, params string[] answers)
    {
        (ISnmpListener second, string file) = await ScopeAsync(dark: false);
        await using (second)
        {
            (int code, _, string error) = await Cli.RunAsync(
                Cli.Answering(answers), new Dictionary<string, string>(), "set", "campus", "sysLocation", "rack 9", "--config", file);

            Assert.True(code == 0, error);
            Assert.Contains("on a (1 of 2)?", error, StringComparison.Ordinal);
            Assert.Equal($"sysLocation.0 = {first}", await LocationAsync());
            Assert.Equal($"sysLocation.0 = {last}", await LocationAsync(second));
        }
    }
}
