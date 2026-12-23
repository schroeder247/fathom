// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>A working session</b>: what it holds open while it is changed, what a stranger's trap or an odd device may do to it, and
/// what leaves it (beta PSA-007, PSA-008, PSX-009, PSX-016, PSX-024, PSX-026, PSX-030, PSB-001 to PSB-017).
/// </summary>
public sealed class SessionTests : IAsyncLifetime
{
    private const string Hostile = "a\u001b]0;pwn\u0007\u001b[2Jb\r\nWARNING: x\u009b1m";
    private const string Escaped = @"a\x1B]0;pwn\x07\x1B[2Jb\r\nWARNING: x\x9B1m";

    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-session-").FullName;
    private ISnmpListener _odd = null!;
    private Runspace _runspace = null!;

    public ValueTask InitializeAsync()
    {
        _odd = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.OctetString("yesterday"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(System.Text.Encoding.UTF8.GetBytes(Hostile))),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.16.9.1.1.1.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.16.9.1.1.2.1"), Said(Hostile)),
        ], SnmpMib.Default).Serve();
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        Run("New-FathomContext | Set-FathomContext");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _runspace.Dispose();
        await _odd.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private static SnmpValue Said(string text) => SnmpValue.OctetString(System.Text.Encoding.UTF8.GetBytes(text));

    // A device whose name, interface and LLDP neighbour all say this.
    private static ISnmpListener Device(string text) => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.2.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.9999.1"))),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), Said(text)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), Said(text)),
        new Varbind(Oid.Parse("1.0.8802.1.1.2.1.4.1.1.4.0.1.1"), SnmpValue.Integer(7)),
        new Varbind(Oid.Parse("1.0.8802.1.1.2.1.4.1.1.5.0.1.1"), Said("chassis")),
        new Varbind(Oid.Parse("1.0.8802.1.1.2.1.4.1.1.6.0.1.1"), SnmpValue.Integer(7)),
        new Varbind(Oid.Parse("1.0.8802.1.1.2.1.4.1.1.7.0.1.1"), Said("port")),
        new Varbind(Oid.Parse("1.0.8802.1.1.2.1.4.1.1.9.0.1.1"), Said(text)),
    ], SnmpMib.Default).Serve();

    private string Odd => $"127.0.0.1:{_odd.EndPoint.Port}";

    private (Collection<PSObject> Output, IReadOnlyList<ErrorRecord> Errors) Invoke(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        try
        {
            Collection<PSObject> output = shell.Invoke();
            return (output, [.. shell.Streams.Error]);
        }
        catch (RuntimeException terminating)
        {
            return ([], [terminating.ErrorRecord]);
        }
    }

    private Collection<PSObject> Run(string script)
    {
        (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke(script);
        Assert.True(errors.Count == 0, string.Join("; ", errors.Select(e => e.ToString())));
        return output;
    }

    private static int FreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private string Listening(int receiver, int agent)
    {
        string path = Path.Combine(_folder, "fathom.yaml");
        string served = Path.Combine(_folder, "served.json");
        File.WriteAllText(served, SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("me"u8.ToArray()))], SnmpMib.Default).ToJson());
        File.WriteAllText(path, $$"""
            Fathom:
              Environments: { lab: { Community: public } }
              Receivers: { traps: { Bind: "127.0.0.1:{{receiver}}" } }
              Agents: { me: { Bind: "127.0.0.1:{{agent}}", Community: public, Serves: '{{served}}' } }
            """);
        return path;
    }

    // A trap from a stranger, saying what $text says, to this session's own receiver; and what it received.
    private static string Trapped(int port, string received = "")
        => $"Send-SnmpTrap 127.0.0.1:{port} linkDown -Community ZZTRAPZZ -Payload @{{ 'sysName.0' = $text }}; {received}Receive-SnmpTrap -First 1 -Timeout 10s";

    /// <summary>The port the session holds is its own: a file read again, and a MIB imported, take it over (beta PSA-007).</summary>
    [Fact]
    public void A_session_that_listens_on_a_fixed_port_can_be_set_again_and_import_a_mib()
    {
        int port = FreePort();
        string path = Listening(port, FreePort());
        string mib = Path.Combine(_folder, "ACME-HELD-MIB.mib");
        File.WriteAllText(mib, """
            ACME-HELD-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises FROM SNMPv2-SMI;
            acmeHeld OBJECT IDENTIFIER ::= { enterprises 9971 }
            END
            """);

        Run($"Set-FathomContext '{path}'; Set-FathomContext '{path}'; Import-SnmpMib '{mib}'");

        Assert.Equal("1.3.6.1.4.1.9971", Run("Resolve-SnmpName acmeHeld").Single().BaseObject.ToString());
        Assert.Single(Run("$text = 'x'; " + Trapped(port)));
    }

    private string Mib(string name, int enterprise, string? file = null)
    {
        string path = Path.Combine(_folder, $"{file ?? name}.mib");
        File.WriteAllText(path, $$"""
            {{name.ToUpperInvariant()}}-MIB DEFINITIONS ::= BEGIN
            IMPORTS enterprises FROM SNMPv2-SMI;
            {{name}} OBJECT IDENTIFIER ::= { enterprises {{enterprise}} }
            END
            """);
        return path;
    }

    /// <summary>A MIB imported into a context beside the session's goes into that one, and the session's own stays (beta PSB-001).</summary>
    [Fact]
    public void A_mib_imported_into_another_context_leaves_the_sessions_own()
    {
        Collection<PSObject> said = Run($$"""
            $mine = Get-FathomContext
            $other = New-FathomContext
            Import-SnmpMib '{{Mib("acmeBeside", 9972)}}' -Context $other
            [object]::ReferenceEquals($mine, (Get-FathomContext))
            Resolve-SnmpName acmeBeside -Context $other
            $null -ne $mine.Mib.Find('acmeBeside')
            """);

        Assert.Equal(["True", "1.3.6.1.4.1.9972", "False"], said.Select(item => item.ToString()));
    }

    /// <summary>An import writes the context in place: its file is still followed and saved, and a trap waiting in a receiver still waits (beta PSB-004).</summary>
    [Fact]
    public void An_import_keeps_the_file_and_the_traps_waiting()
    {
        int port = FreePort();
        string path = Listening(port, FreePort());

        Collection<PSObject> said = Run($$"""
            Set-FathomContext '{{path}}'
            Send-SnmpTrap 127.0.0.1:{{port}} coldStart -Community x -Inform
            Import-SnmpMib '{{Mib("acmeKept", 9973)}}'
            (Get-FathomContext).IsModified
            (Receive-SnmpTrap -First 1 -Timeout 10s).Notification
            Save-FathomContext
            (Get-FathomContext).IsModified
            """);

        Assert.Equal(["True", "coldStart", "False"], said.Select(item => item.ToString()));
        Assert.Contains("acmeKept.mib", File.ReadAllText(path), StringComparison.Ordinal);
    }

    /// <summary>A module edited and imported again is read again, though its path is already a word.</summary>
    [Fact]
    public void A_module_imported_again_is_read_again()
    {
        Run($"Import-SnmpMib '{Mib("acmeFirst", 9974, "edited")}'");
        Run($"Import-SnmpMib '{Mib("acmeSecond", 9975, "edited")}'");

        Assert.Equal("1.3.6.1.4.1.9975", Run("Resolve-SnmpName acmeSecond").Single().BaseObject.ToString());
    }

    /// <summary>A receiver open before the first USM user hears that user's traps once declared, on the socket it has (beta PSB-002).</summary>
    [Fact]
    public void A_receiver_open_before_the_first_user_takes_its_v3_traps()
    {
        int port = FreePort();
        Collection<PSObject> said = Run($$"""
            Set-FathomContext '{{Listening(port, FreePort())}}'
            $open = (Get-FathomContext).Receivers.Create('traps')
            $pass = ConvertTo-SecureString 'trap-auth-1' -AsPlainText -Force
            Add-SnmpUser late -Auth HmacSha1 -AuthPassword $pass | Out-Null
            Send-SnmpTrap 127.0.0.1:{{port}} coldStart -User late
            (Receive-SnmpTrap -First 1 -Timeout 10s).Notification
            [object]::ReferenceEquals($open, (Get-FathomContext).Receivers.Create('traps'))
            """);

        Assert.Equal(["coldStart", "True"], said.Select(item => item.ToString()));
    }

    /// <summary>An agent bound before the first USM user answers that user once declared (beta PSB-002).</summary>
    [Fact]
    public void An_agent_open_before_the_first_user_answers_it_over_v3()
    {
        int port = FreePort();
        string recording = Path.Combine(_folder, "served.snmprec");
        File.WriteAllText(recording, "1.3.6.1.2.1.1.5.0|4|me\n");

        Collection<PSObject> said = Run($$"""
            Add-SnmpAgent me -Bind 127.0.0.1:{{port}} -Serves '{{recording}}' -Community public -EngineId 80001F8804FA70E1 | Out-Null
            (Get-SnmpValue 127.0.0.1:{{port}} sysName.0 -Community public).Value
            $pass = ConvertTo-SecureString 'agent-auth-1' -AsPlainText -Force
            Add-SnmpUser late -Auth HmacSha1 -AuthPassword $pass | Out-Null
            (Get-SnmpValue 127.0.0.1:{{port}} sysName.0 -User late).Value
            """);

        Assert.Equal(["me", "me"], said.Select(item => item.ToString()));
    }

    /// <summary>What ends with a context ends when a script disposes it, not only when the module does (beta PSB-003).</summary>
    [Fact]
    public void A_context_a_script_disposes_ends_what_was_made_for_it()
    {
        var context = (FathomContext)Run("$short = New-FathomContext; $short").Single().BaseObject;
        bool ended = false;
        context.Services.GetRequiredService<FathomContextEnding>().Add(() => ended = true);

        Run("$short.Dispose()");

        Assert.True(ended);
    }

    /// <summary>A context disposed by a script lets go of the watchers on its file, of which an account has few on Linux (beta PSB-003).</summary>
    [Fact]
    public void Contexts_disposed_by_a_script_leave_no_file_watchers()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "it counts inotify instances, which only Linux has");
        const int Made = 40;                                                              // far more than the other tests in this process open meanwhile
        string path = Path.Combine(_folder, "short.yaml");
        File.WriteAllText(path, "Fathom:\n  Environments: { lab: { Community: public } }\n");
        int before = Watchers();

        Run($"1..{Made} | ForEach-Object {{ $short = New-FathomContext '{path}'; $short.Dispose() }}");

        Assert.InRange(Watchers() - before, int.MinValue, Made / 2);

        static int Watchers() => new DirectoryInfo("/proc/self/fd").EnumerateFiles().Count(file => Link(file) is { } link && link.Contains("inotify", StringComparison.Ordinal));

        static string? Link(FileInfo file)
        {
            try { return file.LinkTarget; }
            catch (IOException) { return null; }                                          // closed since it was listed
        }
    }

    /// <summary>A port another program holds is named, and the session keeps the context, and the ports, it had.</summary>
    [Fact]
    public void A_port_somebody_else_holds_is_named_and_the_session_listens_on()
    {
        int port = FreePort();
        Run($"Set-FathomContext '{Listening(port, FreePort())}'");
        using var other = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        other.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int taken = ((IPEndPoint)other.LocalEndPoint!).Port;

        ErrorRecord refused = Assert.Single(Invoke($"Set-FathomContext '{Listening(port, taken)}'").Errors);

        Assert.Contains($"127.0.0.1:{taken}", refused.Exception.ToString(), StringComparison.Ordinal);
        Assert.Contains($"127.0.0.1:{taken}", refused.Exception.Message, StringComparison.Ordinal);
        Assert.Single(Run("$text = 'x'; " + Trapped(port)));
    }

    /// <summary>The sender's community is a credential in every view of a trap (beta PSA-008, PSX-030), and there for a script that asks.</summary>
    [Fact]
    public void A_trap_shows_its_community_only_when_asked()
    {
        int port = FreePort();
        Run($"Set-FathomContext '{Listening(port, FreePort())}'; $text = 'x'; {Trapped(port, "$trap = ")}");

        string shown = string.Concat(Run("""
            $trap | Format-List * -Force | Out-String
            $trap | ConvertTo-Json -Depth 5 -WarningAction SilentlyContinue
            $trap | ConvertTo-Csv
            [System.Management.Automation.PSSerializer]::Serialize($trap, 4)
            """));

        Assert.Contains("linkDown", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("ZZTRAPZZ", shown, StringComparison.Ordinal);
        Assert.Equal("ZZTRAPZZ", Run("$trap.Community.Reveal()").Single().BaseObject);
    }

    /// <summary>Anybody can send a trap: what it says never drives the terminal (beta PSX-016), and its value is what was sent.</summary>
    [Fact]
    public void Control_characters_are_escaped_where_text_is_shown()
    {
        int port = FreePort();
        Run($"Set-FathomContext '{Listening(port, FreePort())}'");
        _runspace.SessionStateProxy.SetVariable("text", Hostile);

        string trap = string.Concat(Run($"{Trapped(port)} | Format-List Payload | Out-String -Width 400"));
        string read = string.Concat(Run($"Get-SnmpValue {Odd} sysName.0 | Out-String -Width 400"));

        foreach (string shown in new[] { trap, read })
        {
            Assert.Contains(Escaped, shown, StringComparison.Ordinal);
            Assert.DoesNotContain('\u001b', shown.Replace("\u001b[32;1m", "", StringComparison.Ordinal).Replace("\u001b[0m", "", StringComparison.Ordinal));   // the shell's own colours
        }

        Assert.Equal(Hostile, Run($"(Get-SnmpValue {Odd} sysName.0).Value").Single().BaseObject);
        Assert.Equal(Escaped, Run($"(Get-SnmpValue {Odd} sysName.0).Text").Single().BaseObject);
    }

    /// <summary>
    /// The other views of what a device wrote (beta PSX-016): the rows of a table no module compiled (RMON-MIB's
    /// <c>eventTable</c>) and a comparison have a DisplayString as it came.
    /// </summary>
    [Theory]
    [InlineData("Get-SnmpTable {0} eventTable")]
    [InlineData("Get-SnmpTable {0} eventTable | Format-List *")]
    [InlineData("Get-SnmpTable {0} eventTable | Format-Table -Property eventIndex, eventDescription")]
    [InlineData("Get-SnmpTable {0} eventTable | Select-Object -Property eventDescription")]
    [InlineData("Compare-SnmpValue -ReferenceObject @() -DifferenceObject (Get-SnmpValue {0} sysName.0)")]
    [InlineData("Compare-SnmpValue -ReferenceObject @() -DifferenceObject (Get-SnmpValue {0} sysName.0) | Format-List *")]
    public void A_row_and_a_comparison_print_control_characters_as_escapes(string command)
    {
        string shown = string.Concat(Run($"{string.Format(System.Globalization.CultureInfo.InvariantCulture, command, Odd)} | Out-String -Width 400"));

        Assert.Contains(@"a\x1B]0;pwn\x07\x1B[2Jb", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b]", shown, StringComparison.Ordinal);
        Assert.DoesNotContain('\u0007', shown);
        Assert.DoesNotContain('\u009b', shown);
    }

    /// <summary>
    /// A compiled record's text is hex when it holds a control character, all but a carriage return: alone, it sends
    /// the cursor back to write over what the line said.
    /// </summary>
    [Theory]
    [InlineData("Get-SnmpTable {0} ifTable | Format-List IfDescr")]
    [InlineData("Get-SnmpNeighbor {0}")]
    [InlineData("Test-SnmpTarget {0} | Format-List SysName")]
    public async Task A_record_prints_a_lone_carriage_return_as_an_escape(string command)
    {
        await using ISnmpListener device = Device("good\rbad");

        string shown = string.Concat(Run($"{string.Format(System.Globalization.CultureInfo.InvariantCulture, command, $"127.0.0.1:{device.EndPoint.Port}")} | Out-String -Width 400"));

        Assert.Contains(@"good\rbad", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("good\rbad", shown, StringComparison.Ordinal);
    }

    /// <summary>Escaped where it is printed, never in the value: a comparison, a cast and JSON have the text as it was sent.</summary>
    [Fact]
    public void A_cell_is_still_what_the_device_sent()
    {
        _runspace.SessionStateProxy.SetVariable("text", Hostile);

        Collection<PSObject> told = Run($"$row = Get-SnmpTable {Odd} eventTable; $row.eventDescription -ceq $text; [string]$row.eventDescription -ceq $text; @(Get-SnmpTable {Odd} eventTable | Where-Object eventDescription -CEQ $text).Count; (Get-SnmpTable {Odd} eventTable | Select-Object -Property eventDescription | ConvertTo-Json | ConvertFrom-Json).eventDescription -ceq $text");

        Assert.Equal([true, true, 1, true], told.Select(item => item.BaseObject));
    }

    /// <summary>1 is SNMPv1, as snmpget's -v has it, and not the enumeration's number for v2c (beta BRK-004's other door).</summary>
    [Theory]
    [InlineData("1", SnmpVersion.V1)]
    [InlineData("'1'", SnmpVersion.V1)]
    [InlineData("2c", SnmpVersion.V2c)]
    [InlineData("V2c", SnmpVersion.V2c)]
    public void A_version_is_said_as_snmpget_says_it(string said, SnmpVersion version)
    {
        Run($"Add-SnmpTarget v 192.0.2.1 -Environment lab -Version {said} | Out-Null");

        Assert.Equal(version, Run("(Get-FathomContext).Environments.Targets['v'].Target.Version").Single().BaseObject);
        Assert.Contains("1, 2c or 3", Assert.Single(Invoke("Add-SnmpTarget w 192.0.2.1 -Environment lab -Version 2").Errors).Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>One device's nonsense is one row's (beta PSX-009).</summary>
    [Fact]
    public void A_device_with_an_odd_uptime_does_not_end_the_sweep()
    {
        Collection<PSObject> tested = Run($"'{Odd}', '{Odd}' | Test-SnmpTarget -ThrottleLimit 1");

        Assert.Equal(2, tested.Count);
        Assert.All(tested.Select(row => (SnmpTargetProbe)row.BaseObject), row =>
        {
            Assert.True(row.Answers);
            Assert.Null(row.UpTime);
            Assert.Contains("sysUpTime.0", row.Error, StringComparison.Ordinal);
        });
    }

    /// <summary>The number a sample holds is a number in its JSON (beta PSX-024); its text is beside it.</summary>
    [Fact]
    public void ConvertTo_Json_of_a_sample_carries_its_value()
    {
        string json = string.Concat(Run($"Get-SnmpValue {Odd} ifInOctets.1 | ConvertTo-Json -Depth 3 -WarningAction SilentlyContinue"));

        using System.Text.Json.JsonDocument read = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(500, read.RootElement.GetProperty("Value").GetProperty("Number").GetDecimal());
        Assert.Equal("500", read.RootElement.GetProperty("Text").GetString());
    }

    /// <summary>Sessions that share a context through -Context change it one at a time (beta PSX-026): none loses another's target.</summary>
    [Fact]
    public async Task Targets_added_to_one_context_at_once_are_all_there()
    {
        await using FathomContext shared = FathomContext.From(new FathomConfiguration());
        string module = Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1");

        await Task.WhenAll(Enumerable.Range(0, 4).Select(session => Task.Factory.StartNew(() =>
        {
            InitialSessionState state = InitialSessionState.CreateDefault();
            state.ImportPSModule(module);
            using Runspace runspace = RunspaceFactory.CreateRunspace(state);
            runspace.Open();
            runspace.SessionStateProxy.SetVariable("shared", shared);
            using var shell = System.Management.Automation.PowerShell.Create();
            shell.Runspace = runspace;
            shell.AddScript($"0..9 | ForEach-Object {{ Add-SnmpTarget \"p{session}-$_\" 192.0.2.1 -Environment lab -Context $shared | Out-Null }}");
            shell.Invoke();
            Assert.Empty(shell.Streams.Error);
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

        Assert.Equal(40, shared.Options.Environments["lab"].Targets.Count);
    }

    /// <summary>What a read, a walk of the tree or a watch says beside a name applies to a target the context names too (beta PSB-007).</summary>
    [Theory]
    [InlineData("Get-SnmpNeighbor")]
    [InlineData("Get-SnmpArpEntry")]
    public void The_words_of_a_command_apply_to_a_target_named_in_the_context(string command)
    {
        Run($"Add-FathomEnvironment lab -Community public; Add-SnmpTarget odd {Odd} -Environment lab");

        Assert.Empty(Run($"{command} odd"));
        ErrorRecord refused = Assert.Single(Invoke($"{command} odd -Version V3").Errors);

        Assert.StartsWith("UserRequired", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
    }

    /// <summary>What a read or a search returned pipes on by the object it is of (beta PSB-008).</summary>
    [Theory]
    [InlineData("Get-SnmpValue {0} sysName -Community public | Get-SnmpMibNode | ForEach-Object Name", "sysName")]
    [InlineData("Get-SnmpValue {0} sysName -Community public | Resolve-SnmpName", "sysName.0")]
    [InlineData("Get-SnmpMibNode sysName | Resolve-SnmpName", "sysName")]
    [InlineData("'1.3.6.1.2.1.1.5' | Resolve-SnmpName", "sysName")]
    public void A_sample_and_a_node_pipe_into_the_mib_commands(string command, string expected)
        => Assert.Equal(expected, Run(string.Format(System.Globalization.CultureInfo.InvariantCulture, command, Odd)).Single().BaseObject.ToString());

    /// <summary>A refusal says which one it is and names what was wrong, so a script can tell a typo from an outage (beta PSB-010 to PSB-012, PSB-015, PSB-017).</summary>
    [Theory]
    [InlineData("New-FathomContext ./absent.yaml", "PathNotFound", "absent.yaml")]
    [InlineData("'[Fathom' | Set-Content ./cut.ini; New-FathomContext ./cut.ini", "ConfigurationNotReadable", "[Fathom")]
    [InlineData("'{\"Fathom\":{\"Enviroments\":{}}}' | Set-Content ./word.json; New-FathomContext ./word.json", "ConfigurationRefused", "Enviroments")]
    [InlineData("'{\"Fathom\":{\"Sinks\":{\"s\":{\"Kind\":\"log\",\"Buffer\":0}}}}' | Set-Content ./sink.json; New-FathomContext ./sink.json", "ConfigurationRefused", "Fathom:Sinks:s:Buffer")]
    [InlineData("Add-FathomEnvironment lab -Community x; Add-FathomScope lab hq -Discover 'not a source'", "ConfigurationRefused", "not a source")]
    [InlineData("Add-SnmpAgent me -Bind 127.0.0.1:0 -WriteUsers ghost", "ConfigurationRefused", "ghost")]
    [InlineData("Add-FathomEnvironment lab -Community x; Set-FathomScope lab ' ' -Retries 1", "InvalidScopePath", "' '")]
    [InlineData("Add-FathomEnvironment lab -Community x -Variables @{ Objcts = 'sysName' }", "InvalidVariable", "Objcts")]
    [InlineData("Add-FathomPolicy firm -Set @{ Retries = 'abc' }", "InvalidPolicyWord", "Retries")]
    [InlineData("Add-FathomWatch hot -Where 'Value > 0' -Rules @{ When = 'Value > 0'; Level = 'Wrning' }", "InvalidRule", "Wrning")]
    [InlineData("Add-FathomWatch hot -Where 'Value > 0' -Rules @{ Whn = 'Value > 0' }", "InvalidRule", "Whn")]
    [InlineData("Add-FathomWatch hot -Where 'Value > 0' -Rules @($null)", "InvalidRule", "$null")]
    [InlineData("Get-SnmpValue 127.0.0.1:9 nosuch -Community x", "SnmpUnknownObject", "nosuch")]
    [InlineData("Get-SnmpMibNode nosuch", "SnmpUnknownObject", "nosuch")]
    [InlineData("Get-SnmpValue 127.0.0.1:9 sysName -Version V3", "UserRequired", "-User")]
    [InlineData("Get-SnmpValue 127.0.0.1:9 sysName -User ghost", "UserNotDeclared", "ghost")]
    [InlineData("Get-SnmpValue 127.0.0.1:9 sysName -Timeout (-1)", "ParameterArgumentTransformationError", "-1")]
    [InlineData("Get-SnmpValue 127.0.0.1:9 sysName -Timeout ([timespan]'-00:00:01')", "ParameterArgumentTransformationError", "-00:00:01")]
    [InlineData("Set-SnmpValue 127.0.0.1:9 1.3.6.1.4.1.9999.1.0 4294967296 -Type Gauge32 -Community x -Confirm:$false", "InvalidSnmpValue", "4294967296")]
    [InlineData("Send-SnmpTrap 127.0.0.1:9 coldStart -Inform -Version V1", "InformNotSupported", "RFC 1157")]
    [InlineData("Get-SnmpLink -Scope nowhere", "ScopeNotFound", "nowhere")]
    [InlineData("ConvertTo-SnmpUsmKey (ConvertTo-SecureString 'abcde' -AsPlainText -Force)", "PassphraseTooShort", "RFC 3414")]
    [InlineData("Export-SnmpSnapshot 127.0.0.1:9 ./absent/x.snmprec -Community x", "PathNotFound", "absent")]
    [InlineData("Add-FathomEnvironment lab -Community x; Add-SnmpTarget 'edge ' 127.0.0.9 -Environment lab; Export-FathomConfiguration ./out.ini", "ConfigurationNotWritten", "'edge '")]
    [InlineData("Add-FathomEnvironment lab -Community x; Add-SnmpTarget edge 127.0.0.9 -Environment lab -Tags @{ 'a=b' = 'x' }; Export-FathomConfiguration ./out.ini", "ConfigurationNotWritten", "'a=b'")]
    public void A_refusal_has_its_own_id_and_names_what_was_wrong(string command, string id, string named)
    {
        (_, IReadOnlyList<ErrorRecord> errors) = Invoke($"Set-Location '{_folder}'; $null = & {{ {command} }}");

        ErrorRecord refused = Assert.Single(errors);
        Assert.Equal(id, refused.FullyQualifiedErrorId.Split(',')[0]);
        Assert.Contains(named, refused.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A watch or a predicate that is not one is refused as such, once there is a plane to watch (beta PSB-010).</summary>
    [Theory]
    [InlineData("-Watch nowhere", "WatchNotFound")]
    [InlineData("'Nope == 1'", "InvalidPredicate")]
    public void A_watch_that_is_not_there_is_refused_by_name(string words, string id)
    {
        Run($"Add-FathomEnvironment lab -Community public -Variables 'ifInOctets' -Interval 1; Add-SnmpTarget odd {Odd} -Environment lab");

        Assert.Equal(id, Assert.Single(Invoke($"Watch-SnmpValue {words} -First 1").Errors).FullyQualifiedErrorId.Split(',')[0]);
    }

    /// <summary>A name that is no target does not end the run over the names after it (beta PSB-010).</summary>
    [Fact]
    public async Task An_unknown_name_piped_to_an_identity_leaves_the_rest_to_run()
    {
        await using ISnmpListener device = Device("core-1");
        Run($"Add-FathomEnvironment lab -Community public; Add-SnmpTarget known 127.0.0.1:{device.EndPoint.Port} -Environment lab");

        (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke("'nowhere', 'known' | Get-SnmpIdentity");

        Assert.Equal("TargetNotFound", Assert.Single(errors).FullyQualifiedErrorId.Split(',')[0]);
        Assert.Contains(output, who => who.Properties["Target"].Value?.ToString() == "known");
    }

    /// <summary>A recording that says an object twice is refused naming both lines, and the files after it are still read (beta PSB-009).</summary>
    [Fact]
    public void A_recording_that_repeats_an_object_does_not_end_an_import()
    {
        File.WriteAllText(Path.Combine(_folder, "a.snmprec"), "1.3.6.1.2.1.1.5.0|4|one\n1.3.6.1.2.1.1.5.0|4|two\n");
        File.WriteAllText(Path.Combine(_folder, "b.snmprec"), "1.3.6.1.2.1.1.5.0|4|one\n");

        (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke($"Get-ChildItem '{_folder}/*.snmprec' | Import-SnmpSnapshot");

        ErrorRecord refused = Assert.Single(errors);
        Assert.StartsWith("RecordingNotReadable", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
        Assert.Contains("line 2", refused.ToString(), StringComparison.Ordinal);
        Assert.Single(output);
    }

    /// <summary>What a rule says of the last sample is said by the command that showed it, not by the next one (beta PSB-013).</summary>
    [Fact]
    public void A_rules_warning_arrives_with_the_last_sample()
    {
        Run($$"""
            Add-FathomEnvironment lab -Community public -Variables 'ifInOctets' -Interval 1
            Add-SnmpTarget odd {{Odd}} -Environment lab
            Add-FathomWatch busy -Where 'Value > 0' -Rules @{ When = 'Value > 0'; Level = 'Warning'; Message = 'busy' }
            """);

        for (int i = 0; i < 3; i++)
            Assert.Contains(Run("Watch-SnmpValue -Watch busy -First 1 3>&1"), item => item.BaseObject is WarningRecord);
    }

    /// <summary>A right-to-left override in a device's text is shown, not obeyed (beta PSB-014).</summary>
    [Fact]
    public async Task Text_that_would_turn_the_line_around_is_escaped_where_it_is_shown()
    {
        await using ISnmpListener device = Device("core\u202Egpj.exe");

        PSObject read = Run($"Get-SnmpValue 127.0.0.1:{device.EndPoint.Port} sysName -Community public").Single();

        Assert.Equal(@"core\u202Egpj.exe", read.Properties["Text"].Value);
        Assert.Equal("core\u202Egpj.exe", read.Properties["Value"].Value);
    }

    /// <summary>The configuration goes through the shell's XML serializer after its items were listed, and an item answers $null for what it has not (beta PSB-016).</summary>
    [Fact]
    public void A_configuration_whose_items_were_listed_converts_to_xml()
    {
        string recording = Path.Combine(_folder, "me.snmprec");
        File.WriteAllText(recording, "1.3.6.1.2.1.1.5.0|4|me\n");

        Collection<PSObject> said = Run($$"""
            Set-StrictMode -Version Latest
            Add-FathomEnvironment lab -Community public | Out-Null
            Add-SnmpTarget top 127.0.0.9 -Environment lab | Out-Null
            Add-SnmpTarget under 127.0.0.10 -Environment lab -Scope hq | Out-Null
            Add-SnmpAgent me -Bind 127.0.0.1:0 -Serves '{{recording}}' | Out-Null
            $null -eq (Get-SnmpTarget top).Scope
            (Get-SnmpTarget under).Scope
            $null -eq (Get-SnmpAgent me).Refused
            $null -ne (Get-SnmpAgent me).EndPoint
            (Get-FathomConfiguration | ConvertTo-Xml -As String -Depth 3) -like '*127.0.0.9*'
            """);

        Assert.Equal(["True", "hq", "True", "True", "True"], said.Select(item => item.ToString()));
    }
}
