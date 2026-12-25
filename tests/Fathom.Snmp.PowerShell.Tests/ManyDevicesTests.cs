// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary><b>An administrator's words for several devices, a few columns and a quick look</b>, as the command line has them.</summary>
public sealed class ManyDevicesTests : IAsyncLifetime
{
    private ISnmpListener _one = null!, _two = null!;
    private Runspace _runspace = null!;

    private static ISnmpListener Switch(string name, string serial)
    {
        static Varbind Text(string oid, string value) => new(Oid.Parse(oid), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(value)));
        static Varbind Number(string oid, int value) => new(Oid.Parse(oid), SnmpValue.Integer(value));
        return SnmpVariableSet.From(
        [
            Text("1.3.6.1.2.1.1.1.0", "Example OS, Version 15.2(7)E8"),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.2.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.9999.1"))),
            Text("1.3.6.1.2.1.1.5.0", name),
            Number("1.3.6.1.2.1.2.2.1.1.1", 1), Text("1.3.6.1.2.1.2.2.1.2.1", "Gi1/0/1"), Number("1.3.6.1.2.1.2.2.1.7.1", 1), Number("1.3.6.1.2.1.2.2.1.8.1", 2),
            Number("1.3.6.1.2.1.47.1.1.1.1.5.1", 3), Text("1.3.6.1.2.1.47.1.1.1.1.11.1", serial),
            Text("1.3.6.1.2.1.47.1.1.1.1.12.1", "Example Systems"), Text("1.3.6.1.2.1.47.1.1.1.1.13.1", "EX-24"),
        ], SnmpMib.Default).Serve();
    }

    public ValueTask InitializeAsync()
    {
        _one = Switch("sw-1", "SERIAL-1");
        _two = Switch("sw-2", "SERIAL-2");
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        Invoke($$"""
            New-FathomConfig | Set-FathomConfig
            (Get-FathomConfig).Set(@{ Environments = @{ campus = @{ Scopes = @{
                hq = @{ Targets = @{ 'sw-1' = @{ Address = '127.0.0.1:{{_one.EndPoint.Port}}' } } }
                lab = @{ Targets = @{ 'sw-2' = @{ Address = '127.0.0.1:{{_two.EndPoint.Port}}' } } }
            } } } })
            """);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _runspace.Dispose();
        await _one.DisposeAsync();
        await _two.DisposeAsync();
    }

    private (Collection<PSObject> Output, IReadOnlyList<ErrorRecord> Errors) Invoke(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        return (shell.Invoke(), [.. shell.Streams.Error]);
    }

    private string[] Lines(string script)
    {
        (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke(script);
        Assert.Empty(errors);
        return [.. output.Select(line => line.ToString())];
    }

    [Theory]
    [InlineData("campus", "sw-1 sw-2")]
    [InlineData("campus/hq", "sw-1")]
    [InlineData("*", "sw-1 sw-2")]
    [InlineData("sw-*", "sw-1 sw-2")]
    [InlineData("SW-?", "sw-1 sw-2")]
    [InlineData("campus/*/sw-2", "sw-2")]
    [InlineData("sw-1", "sw-1")]
    public void Target_takes_a_scopes_path_and_a_wildcard(string word, string devices)
        => Assert.Equal(devices, string.Join(' ', Lines($"Get-SnmpValue -Target '{word}' -Object sysName.0 | ForEach-Object {{ $_.Target }} | Sort-Object")));

    [Fact]
    public void A_wildcard_that_matches_nothing_is_that_words_error_and_the_rest_are_read()
    {
        (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke("'rt-*', 'sw-1' | Get-SnmpValue -Object sysName.0");

        Assert.Equal("sw-1", Assert.Single(output).Properties["Target"].Value);
        Assert.Contains("no target in the config matches 'rt-*'", Assert.Single(errors).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_scopes_path_completes_as_a_target()
        => Assert.Contains("campus/hq", Lines("(TabExpansion2 'Get-SnmpValue -Target campus/' 29).CompletionMatches.CompletionText"));

    [Fact]
    public void A_table_of_some_columns_shows_those()
    {
        string shown = string.Join('\n', Lines("Get-SnmpTable campus/hq ifTable -Column ifOperStatus, ifDescr | Out-String -Width 120"));

        Assert.Matches(@"Target\s+Index\s+ifOperStatus\s+ifDescr", shown);
        Assert.Matches(@"sw-1\s+1\s+Down\s+Gi1/0/1", shown);
        shown = string.Join('\n', Lines("Get-SnmpTable sw-1 ifTable -Column ifAlias, ifOperStatus | Out-String -Width 120"));   // ifXTable's, beside its own
        Assert.Matches(@"Target\s+Index\s+ifAlias\s+ifOperStatus", shown);
        Assert.Equal([""], Lines("\"$((Get-SnmpTable sw-1 ifTable -Column ifDescr).IfAdminStatus)\""));                      // never read
        Assert.Contains("ifTable has no column 'ifNope'", Assert.Single(Invoke("Get-SnmpTable sw-1 ifTable -Column ifNope").Errors).ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("campus", "sw-1 sw-2")]
    [InlineData("sw-1", "sw-1")]
    public void Watch_SnmpValue_reads_a_target_the_config_polls_nothing_of(string target, string devices)
        => Assert.Equal(devices, string.Join(' ', Lines($"Watch-SnmpValue -Target {target} sysName -Interval 50ms -First 8 | ForEach-Object {{ $_.Target }} | Sort-Object -Unique")));

    [Fact]
    public void Watch_SnmpValue_reads_an_address_and_filters_what_it_reads()
        => Assert.Equal(["ifOperStatus.1 down", "ifOperStatus.1 down"],
            Lines($"Watch-SnmpValue -Target 127.0.0.1:{_one.EndPoint.Port} sysName, ifOperStatus -Interval 50ms -Where {{ $_.Value -eq 'down' }} -First 2 | ForEach-Object {{ \"$($_.Object.Name) $($_.Value)\" }}"));

    [Fact]
    public void An_identity_leads_with_what_is_on_the_label()
    {
        Assert.Equal(["Target,Vendor,Model,Version,Serial"], Lines("((Get-SnmpIdentity -Target sw-1).PSObject.Properties.Name | Select-Object -First 5) -join ','"));
        Assert.Equal(["sw-1 Example Systems EX-24 15.2(7)E8 SERIAL-1", "sw-2 Example Systems EX-24 15.2(7)E8 SERIAL-2"],
            Lines("Get-SnmpIdentity | Sort-Object Target | ForEach-Object { \"$($_.Target) $($_.Vendor) $($_.Model) $($_.Version) $($_.Serial)\" }"));
    }

    /// <summary>A trap says an address, and the config knows whose it is.</summary>
    [Fact]
    public void A_trap_says_the_name_of_the_target_that_sent_it()
    {
        string[] shown = Lines("""
            (Get-FathomConfig).Set(@{ Environments = @{ edge = @{ Targets = @{ 'rt-1' = @{ Address = '127.0.0.1' } } } }; Receivers = @{ traps = @{ Bind = '127.0.0.1:0' } } })
            (Get-FathomConfig).Set('Environments:campus', $null)
            $receiver = (Get-FathomConfig).Receivers.Create('traps')
            $sender = (Get-FathomConfig).Senders.Create([Fathom.Snmp.SnmpTarget]@{ Name = 'manager'; EndPoint = $receiver.EndPoint })
            $coldStart = [Fathom.Snmp.Oid]::Parse((Resolve-SnmpName -Name coldStart))
            $null = [Fathom.SnmpNotifications]::Trap($coldStart, $sender).SendAsync().GetAwaiter().GetResult()
            $trap = Receive-SnmpTrap -First 1 -Timeout 10s
            $trap.Target
            Out-String -InputObject $trap -Width 160
            """);

        Assert.Equal("rt-1", shown[0]);
        Assert.Matches(@"TrapV2\s+rt-1\s+coldStart", shown[1]);
    }
}
