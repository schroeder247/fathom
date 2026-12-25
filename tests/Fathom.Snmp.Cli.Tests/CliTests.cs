// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>The command line's reads, against a device the test serves.</b> Commands are named for the task and
/// mirror the module (<c>get</c> is <c>Get-SnmpValue</c>, <c>walk</c> is <c>Invoke-SnmpWalk</c>, <c>table</c>
/// is <c>Get-SnmpTable</c>), every option is a long, self-describing word, and the run is in-process, so the
/// surface under test is the one the binary runs rather than a parallel implementation.
/// </summary>
public sealed class CliTests : IAsyncLifetime
{
    private ISnmpListener _device = null!;

    public ValueTask InitializeAsync()
    {
        _device = Served().Serve();

        return ValueTask.CompletedTask;
    }

    private static SnmpVariableSet Served() => SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a served switch"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.6.1"), SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E])),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.1"), SnmpValue.Integer(2)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.25.2.3.1.2.1"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.2.1.25.2.1.2"))),
        ], SnmpMib.Default);

    public ValueTask DisposeAsync() => _device.DisposeAsync();

    private string Address => $"127.0.0.1:{_device.EndPoint.Port}";

    // ── the verbs ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Get_reads_by_name()
    {
        (int code, string output, _) = await Cli.RunAsync("get", Address, "sysDescr.0", "sysName.0");

        Assert.Equal(0, code);
        Assert.Contains("sysDescr.0 = a served switch", output, StringComparison.Ordinal);
        Assert.Contains("sysName.0 = core-1", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Walk_streams_a_subtree()
    {
        (int code, string output, _) = await Cli.RunAsync("walk", Address, "system");

        Assert.Equal(0, code);
        Assert.Equal(2, output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    /// <summary><c>snmpwalk host sysName.0</c> prints sysName.0, and so does <c>fathom walk</c>.</summary>
    [Fact]
    public async Task Walk_of_an_instance_prints_the_instance()
    {
        (int code, string output, _) = await Cli.RunAsync("walk", Address, "sysName.0");

        Assert.Equal(0, code);
        Assert.Equal("sysName.0 = core-1", output.Trim());
    }

    /// <summary><c>get --next</c> reads each object's successor, in one GETNEXT (<c>Get-SnmpValue -Next</c>).</summary>
    [Fact]
    public async Task Get_next_prints_each_object_s_successor()
    {
        (int code, string output, _) = await Cli.RunAsync("get", Address, "sysDescr.0", "ifIndex", "--next");

        Assert.Equal(0, code);
        Assert.Equal(["sysName.0 = core-1", "ifIndex.1 = 1"], output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// <c>walk --page-size</c> is how many objects each GETBULK of the walk asks for; it changes the round trips,
    /// never the answer.
    /// </summary>
    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("50")]
    public async Task Walk_with_a_page_size_reads_the_same_subtree(string pageSize)
    {
        (int code, string output, string error) = await Cli.RunAsync("walk", Address, "ifTable", "--list", "--page-size", pageSize);

        Assert.True(code == 0, error);
        Assert.Equal(
            ["ifIndex.1 = 1", "ifDescr.1 = eth0", "ifPhysAddress.1 = 00:1A:2B:3C:4D:5E", "ifAdminStatus.1 = down", "ifInOctets.1 = 500"],
            Cli.Lines(output));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("many")]
    public async Task A_page_size_that_is_not_a_positive_count_is_a_usage_error(string pageSize)
    {
        (int code, string output, string error) = await Cli.RunAsync("walk", Address, "ifTable", "--page-size", pageSize);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("--page-size", error, StringComparison.Ordinal);
    }

    /// <summary>A v1 walk has no GETBULK and steps with GETNEXT; a page size is then simply not used.</summary>
    [Fact]
    public async Task A_v1_walk_steps_with_getnext_whatever_the_page_size()
    {
        (int code, string output, string error) = await Cli.RunAsync("walk", Address, "system", "--snmp-version", "1", "--page-size", "5");

        Assert.True(code == 0, error);
        Assert.Contains("sysName.0 = core-1", output, StringComparison.Ordinal);
    }

    /// <summary>A table prints as a table — one row per row, columns aligned.</summary>
    [Fact]
    public async Task Table_prints_columns_and_one_line_per_row()
    {
        (int code, string output, _) = await Cli.RunAsync("table", Address, "ifTable");
        Assert.Equal(0, code);

        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);                        // a header, and one interface
        Assert.StartsWith("index  ifIndex  ifDescr", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("1      1        eth0", lines[1], StringComparison.Ordinal);
    }

    /// <summary>A table asked for is a table, whichever command asks, by its name, its row's or its OID.</summary>
    [Theory]
    [InlineData("get", "ifTable")]
    [InlineData("walk", "ifTable")]
    [InlineData("walk", "ifEntry")]
    [InlineData("walk", "1.3.6.1.2.1.2.2")]
    public async Task A_table_asked_for_by_any_command_is_the_same_table(string command, string asked)
    {
        (_, string table, _) = await Cli.RunAsync("table", Address, "ifTable");
        (_, string csv, _) = await Cli.RunAsync("table", Address, "ifTable", "--output", "csv");

        Assert.Equal((0, table, ""), await Cli.RunAsync(command, Address, asked));
        Assert.Equal((0, csv, ""), await Cli.RunAsync(command, Address, asked, "--output", "csv"));
    }

    /// <summary><c>--list</c> is each object on its own, and in a format for programs it carries its OID and type.</summary>
    [Theory]
    [InlineData("get")]
    [InlineData("walk")]
    public async Task With_list_a_table_is_its_objects(string command)
    {
        (int code, string output, _) = await Cli.RunAsync(command, Address, "ifTable", "--list");
        Assert.Equal(0, code);
        Assert.Contains("ifDescr.1 = eth0", Cli.Lines(output));

        (_, output, _) = await Cli.RunAsync(command, Address, "ifTable", "--list", "--output", "jsonl");
        Assert.Contains("\"oid\":\"1.3.6.1.2.1.2.2.1.10.1\",\"type\":\"Counter32\",\"value\":500", output, StringComparison.Ordinal);
    }

    /// <summary>What only holds tables, a column, and a table beside other objects are lists of objects: none of them is one table.</summary>
    [Theory]
    [InlineData("walk", "interfaces")]
    [InlineData("walk", "ifDescr")]
    [InlineData("get", "ifDescr")]
    [InlineData("get", "sysName", "ifTable")]
    public async Task What_is_not_one_table_is_a_list(string command, params string[] asked)
    {
        (int code, string output, _) = await Cli.RunAsync([command, Address, .. asked]);

        Assert.Equal(0, code);
        Assert.Contains("ifDescr.1 = eth0", Cli.Lines(output));
    }

    /// <summary>A table wider than the screen is written in parts, each starting with the row's index, as snmptable -Cw does.</summary>
    [Fact]
    public async Task A_table_wider_than_the_screen_is_written_in_parts()
    {
        (int code, string output, _) = await Cli.RunAsync(CliTerminal.None with { Width = 40 }, new Dictionary<string, string>(), "table", Address, "ifTable");

        Assert.Equal(0, code);
        string[] parts = output.ReplaceLineEndings("\n").TrimEnd().Split("\n\n");
        Assert.True(parts.Length > 1);
        Assert.All(parts, part => Assert.StartsWith("index  ", part, StringComparison.Ordinal));
        Assert.All(output.Split('\n'), line => Assert.True(line.TrimEnd().Length <= 40, line));
        Assert.Equal(["ifIndex", "ifDescr", "ifPhysAddress", "ifAdminStatus", "ifInOctets"], parts.SelectMany(part => part.Split('\n')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)));
    }

    /// <summary>A device without the table says so, rather than a header over nothing; a program is given its empty array.</summary>
    [Fact]
    public async Task A_table_with_no_rows_says_so()
    {
        (int code, string output, string error) = await Cli.RunAsync("walk", Address, "ipAddrTable");
        Assert.Equal((0, ""), (code, output));
        Assert.Contains("ipAddrTable has no rows", error, StringComparison.Ordinal);

        Assert.Equal((0, "[]", ""), await Cli.RunAsync("walk", Address, "ipAddrTable", "--output", "json") is var (c, o, e) ? (c, o.Trim(), e) : default);
    }

    /// <summary>
    /// <b>L1.</b> A value reads the way its MIB says, on every verb: a PhysAddress by its DISPLAY-HINT, an
    /// enumeration by its label, an OID value by its name — the rule Get-SnmpTable already followed.
    /// </summary>
    [Theory]
    [InlineData("ifPhysAddress.1", "ifPhysAddress.1 = 00:1A:2B:3C:4D:5E")]
    [InlineData("ifAdminStatus.1", "ifAdminStatus.1 = down")]
    [InlineData("hrStorageType.1", "hrStorageType.1 = hrStorageRam")]
    public async Task Get_renders_a_value_by_its_definition(string asked, string expected)
    {
        (int code, string output, _) = await Cli.RunAsync("get", Address, asked);

        Assert.Equal(0, code);
        Assert.Equal(expected, output.Trim());
    }

    [Fact]
    public async Task Walk_renders_a_value_by_its_definition()
    {
        (_, string output, _) = await Cli.RunAsync("walk", Address, "ifPhysAddress");

        Assert.Equal("ifPhysAddress.1 = 00:1A:2B:3C:4D:5E", output.Trim());
    }

    [Fact]
    public async Task Table_renders_cells_by_their_definitions()
    {
        (_, string output, _) = await Cli.RunAsync("table", Address, "ifTable", "--output", "text");

        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] header = lines[0].Trim().Split('\t');
        string[] cells = lines[1].Trim().Split('\t');
        Assert.Equal("down", cells[Array.IndexOf(header, "ifAdminStatus")]);
        Assert.Equal("00:1A:2B:3C:4D:5E", cells[Array.IndexOf(header, "ifPhysAddress")]);
    }

    /// <summary><c>resolve</c> turns a name into its OID and an OID into its name (<c>Resolve-SnmpName</c>).</summary>
    [Fact]
    public async Task Resolve_goes_both_ways()
    {
        Assert.Equal("1.3.6.1.2.1.1.5", (await Cli.RunAsync("resolve", "sysName")).Out.Trim());
        Assert.Equal("sysName.0", (await Cli.RunAsync("resolve", "1.3.6.1.2.1.1.5.0")).Out.Trim());
    }

    [Fact]
    public async Task Export_writes_a_template()
    {
        (int code, string output, _) = await Cli.RunAsync("template", Address, "system");

        Assert.Equal(0, code);
        Assert.Contains("zabbix_export", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_honours_the_format_flag()
    {
        (int code, string output, _) = await Cli.RunAsync("template", Address, "--format", "prometheus");

        Assert.Equal(0, code);
        Assert.Contains("modules:", output, StringComparison.Ordinal);
    }

    /// <summary>A device's Prometheus module is named for what it is — its sysName, or --template-name — never for its address.</summary>
    [Theory]
    [InlineData(null, "core-1")]
    [InlineData("edge", "edge")]
    public async Task A_device_s_prometheus_module_is_named_for_the_device_not_its_address(string? template, string module)
    {
        (int code, string output, _) = await Cli.RunAsync(["template", Address, "--format", "prometheus", .. template is null ? Array.Empty<string>() : ["--template-name", template]]);

        Assert.Equal(0, code);
        Assert.Contains($"  {module}:", output, StringComparison.Ordinal);
        Assert.DoesNotContain(Address, output, StringComparison.Ordinal);
    }

    // ── how a target is written ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>A host name resolves, for every verb that reads a device</b> (H6). The CLI mints its channel through
    /// the SDK's channel factory, which is the one place the SDK looks a name up on a caller's behalf — the
    /// path the PowerShell module takes — rather than handing the wire an endpoint nothing resolved.
    /// </summary>
    [Theory]
    [InlineData("get", "sysName.0", "sysName.0 = core-1")]
    [InlineData("walk", "system", "sysName.0 = core-1")]
    [InlineData("table", "ifTable", "eth0")]
    [InlineData("template", "system", "zabbix_export")]
    public async Task A_host_name_and_port_resolve(string verb, string what, string expected)
    {
        (int code, string output, string error) = await Cli.RunAsync(verb, $"localhost:{_device.EndPoint.Port}", what);

        Assert.Equal("", error);
        Assert.Equal(0, code);
        Assert.Contains(expected, output, StringComparison.Ordinal);
    }

    /// <summary>
    /// A bare host name takes port 161 and is resolved before anything is sent: nothing answers there in a
    /// test, so the device's fault (1) — never the command's (2), which is what an unresolved name was.
    /// </summary>
    [Fact]
    public async Task A_bare_host_name_resolves_to_the_default_port()
    {
        (int code, _, string error) = await Cli.RunAsync("get", "localhost", "sysName.0", "--timeout", "1s", "--retries", "0");

        Assert.DoesNotContain("unresolved", error, StringComparison.Ordinal);
        Assert.NotEqual(2, code);
    }

    /// <summary>An IPv6 literal is written in brackets, with its port after them.</summary>
    [Theory]
    [InlineData("get", "sysName.0", "sysName.0 = core-1")]
    [InlineData("walk", "system", "sysName.0 = core-1")]
    [InlineData("table", "ifTable", "eth0")]
    [InlineData("template", "system", "zabbix_export")]
    public async Task An_IPv6_literal_in_brackets_is_a_target(string verb, string what, string expected)
    {
        Assert.SkipWhen(!System.Net.Sockets.Socket.OSSupportsIPv6, "this host has no IPv6");
        ISnmpListener six;
        try { six = Served().Serve(new System.Net.IPEndPoint(System.Net.IPAddress.IPv6Loopback, 0)); }
        catch (System.Net.Sockets.SocketException) { Assert.Skip("this host has no IPv6 loopback"); return; }
        await using (six)
        {
            (int code, string output, string error) = await Cli.RunAsync(verb, $"[::1]:{six.EndPoint.Port}", what);

            Assert.Equal("", error);
            Assert.Equal(0, code);
            Assert.Contains(expected, output, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A name that resolves to nothing is the command's fault (2), said with the name — RFC 6761 reserves
    /// <c>.invalid</c> so it never resolves — and nothing is sent.
    /// </summary>
    [Theory]
    [InlineData("get", "sysName.0")]
    [InlineData("walk", "system")]
    [InlineData("table", "ifTable")]
    [InlineData("template", "system")]
    public async Task An_unknown_host_name_exits_two_and_says_which(string verb, string what)
    {
        (int code, string output, string error) = await Cli.RunAsync(verb, "no-such-host.invalid", what);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("could not resolve host 'no-such-host.invalid'", error, StringComparison.Ordinal);
    }

    // ── the shell's contract ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A script has to tell "the switch is down" from "I typed it wrong". Collapsing those into one exit
    /// code is what makes CLI error handling guesswork.
    /// </summary>
    [Fact]
    public async Task A_target_that_does_not_answer_exits_with_the_no_answer_code()
    {
        // A port nothing is listening on, and a short wait so the test does not.
        (int code, _, string error) = await Cli.RunAsync("get", "127.0.0.1:9", "sysName.0", "--timeout", "500ms", "--retries", "0");

        Assert.Equal(3, code);
        Assert.Contains("did not answer", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_that_is_wrong_exits_two()
    {
        Assert.Equal(2, (await Cli.RunAsync("frobnicate", Address)).Code);
        Assert.Equal(2, (await Cli.RunAsync("get")).Code);
        Assert.Equal(2, (await Cli.RunAsync("resolve", "thereIsNoSuchObject")).Code);
        Assert.Equal(2, (await Cli.RunAsync()).Code);
    }

    /// <summary>
    /// A name no loaded MIB defines is the caller's typo, whichever verb it was given to (M11b): 2, as
    /// <c>resolve</c> already says — not 1, which would send a script to retry a command that cannot work.
    /// </summary>
    [Theory]
    [InlineData("get", "thereIsNoSuchObject.0")]
    [InlineData("walk", "thereIsNoSuchObject")]
    [InlineData("table", "thereIsNoSuchTable")]
    [InlineData("template", "thereIsNoSuchObject")]
    public async Task An_unknown_object_name_exits_two(string verb, string name)
    {
        (int code, _, string error) = await Cli.RunAsync(verb, Address, name);

        Assert.Equal(2, code);
        Assert.Contains($"no loaded MIB defines", error, StringComparison.Ordinal);
        Assert.Contains(name, error, StringComparison.Ordinal);
    }

    /// <summary><b>L4.</b> <c>table</c> takes a table's OID as well as its name.</summary>
    [Fact]
    public async Task Table_takes_a_table_oid()
    {
        (int code, string output, _) = await Cli.RunAsync("table", Address, "1.3.6.1.2.1.2.2");

        Assert.Equal(0, code);
        Assert.Contains("eth0", output, StringComparison.Ordinal);
    }

    /// <summary><b>L4.</b> A scalar is not a table: refused as the caller's mistake (2), saying what it is — not an empty success.</summary>
    [Fact]
    public async Task Table_refuses_a_name_that_is_not_a_table()
    {
        (int code, string output, string error) = await Cli.RunAsync("table", Address, "sysName");

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("'sysName' is not a table", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_version_is_refused_before_anything_is_sent()
    {
        (int code, _, string error) = await Cli.RunAsync("get", Address, "sysName.0", "--snmp-version", "4");

        Assert.Equal(2, code);
        Assert.Contains("unknown SNMP version", error, StringComparison.Ordinal);
    }

    // ── how long, how often ────────────────────────────────────────────────────────────────────────

    /// <summary><c>--timeout</c> takes a duration the way the module binds one: a unit, a timespan, or bare seconds.</summary>
    [Theory]
    [InlineData("2s")]
    [InlineData("500ms")]
    [InlineData("00:00:03")]
    [InlineData("4")]
    public async Task A_timeout_is_a_duration_with_its_unit(string timeout)
    {
        (int code, string output, string error) = await Cli.RunAsync("get", Address, "sysName.0", "--timeout", timeout);

        Assert.True(code == 0, error);
        Assert.Equal("sysName.0 = core-1", output.Trim());
    }

    [Theory]
    [InlineData("--timeout", "soon")]
    [InlineData("--timeout", "0s")]
    [InlineData("--retries", "-1")]
    [InlineData("--retries", "twice")]
    public async Task A_timeout_or_retries_that_cannot_be_read_is_a_usage_error(string option, string value)
    {
        (int code, string output, string error) = await Cli.RunAsync("get", Address, "sysName.0", option, value);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains(option, error, StringComparison.Ordinal);
    }

    // ── help and version ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Help_exits_zero_and_lists_every_command()
    {
        (int code, string output, _) = await Cli.RunAsync("--help");

        Assert.Equal(0, code);
        foreach (string command in new[] { "get", "walk", "table", "set", "probe", "describe", "resolve", "identify", "watch", "template", "compare", "help" })
            Assert.Contains($"  {command} ", output, StringComparison.Ordinal);
    }

    /// <summary>No command at all is the command's fault, and says what the commands are — on stderr, so a pipe stays clean.</summary>
    [Fact]
    public async Task No_command_prints_the_help_on_stderr_and_exits_two()
    {
        (int code, string output, string error) = await Cli.RunAsync();

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("walk", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every command explains itself with examples — <c>fathom &lt;command&gt; --help</c>, <c>-h</c>, or
    /// <c>fathom help &lt;command&gt;</c> — and help is help wherever it is asked, never a target named <c>--help</c>.
    /// </summary>
    [Theory]
    [InlineData("get", "get", "--help")]
    [InlineData("get", "get", "-h")]
    [InlineData("walk", "walk", "127.0.0.1", "--help")]
    [InlineData("walk", "help", "walk")]
    [InlineData("table", "help", "table")]
    [InlineData("set", "set", "--help")]
    [InlineData("probe", "help", "probe")]
    [InlineData("describe", "help", "describe")]
    [InlineData("resolve", "help", "resolve")]
    [InlineData("identify", "help", "identify")]
    [InlineData("watch", "help", "watch")]
    [InlineData("compare", "help", "compare")]
    [InlineData("template", "template", "--help")]
    [InlineData("trap send", "help", "trap", "send")]
    [InlineData("trap listen", "trap", "listen", "--help")]
    public async Task Each_command_s_help_shows_its_usage_and_examples(string command, params string[] args)
    {
        (int code, string output, string error) = await Cli.RunAsync(args);

        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.Contains($"fathom {command}", output, StringComparison.Ordinal);
        Assert.Contains("Examples:", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>config add</c> on a network is a network scan, and its help says so, <c>--what-if</c> included: that asks every
    /// address too, and only leaves the file alone.
    /// </summary>
    [Fact]
    public async Task Config_add_s_help_says_it_scans_a_network()
    {
        (_, string output, _) = await Cli.RunAsync("config", "add", "--help");

        string said = string.Join(' ', output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("Given a network, it scans it.", said, StringComparison.Ordinal);
        Assert.Contains("a network is still scanned", said, StringComparison.Ordinal);
        Assert.DoesNotContain("send nothing", said, StringComparison.Ordinal);
    }

    /// <summary><c>fathom help</c> alone is the overview, as <c>fathom --help</c> is.</summary>
    [Fact]
    public async Task Help_with_no_command_is_the_overview()
    {
        (int code, string output, _) = await Cli.RunAsync("help");

        Assert.Equal(0, code);
        Assert.Contains("describe", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_for_a_command_that_does_not_exist_is_a_usage_error()
    {
        (int code, _, string error) = await Cli.RunAsync("help", "frobnicate");

        Assert.Equal(2, code);
        Assert.Contains("frobnicate", error, StringComparison.Ordinal);
    }

    /// <summary><c>--version</c> prints the build's informational version and exits 0.</summary>
    [Fact]
    public async Task Version_prints_the_informational_version()
    {
        string expected = typeof(CliApp).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;

        (int code, string output, string error) = await Cli.RunAsync("--version");

        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.Equal(expected, output.Trim());
        Assert.StartsWith("0.1.0-alpha", output, StringComparison.Ordinal);
    }
}
