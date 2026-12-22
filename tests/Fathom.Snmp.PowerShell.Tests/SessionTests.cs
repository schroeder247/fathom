// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>A working session</b>: what it holds open while it is changed, what a stranger's trap or an odd device may do to it, and
/// what leaves it (beta PSA-007, PSA-008, PSX-009, PSX-016, PSX-024, PSX-026, PSX-030).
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
}
