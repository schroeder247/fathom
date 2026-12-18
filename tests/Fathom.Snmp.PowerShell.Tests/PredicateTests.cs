// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>A predicate is a scriptblock in the shell and the grammar in the file.</b> Each case is what an operator writes
/// at the prompt and the text the configuration then holds, which the SDK compiles as it compiles a file's.
/// </summary>
public sealed class PredicateTests : IDisposable
{
    private readonly Runspace _runspace;

    public PredicateTests()
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
    }

    public void Dispose() => _runspace.Dispose();

    private string Stored(string predicate)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($$"""
            $limit = 90
            $names = 'core-1', 'core-2'
            $ctx = New-FathomContext
            Add-FathomWatch -Name w -Where {{predicate}} -Context $ctx | Out-Null
            $ctx['Watches:w:Where']
            """);
        Collection<PSObject> results = shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return Assert.Single(results).BaseObject.ToString()!;
    }

    [Theory]
    [InlineData("{ $_.Value -eq 'down' }", "Text == \"down\"")]
    [InlineData("{ $_.Value -eq 2 }", "Value == 2")]
    [InlineData("{ $_.Value -gt 90 -and $_.Target.Tags.role -eq 'core' }", "Value > 90 && Tag(\"role\") == \"core\"")]
    [InlineData("{ $_.Object.Name -like 'if*' }", "Object.Name.StartsWith(\"if\")")]
    [InlineData("{ $_.Object.Name -like '*Status*' }", "Object.Name.Contains(\"Status\")")]
    [InlineData("{ $_.Object.Name -notlike '*.0' }", "!(Object.Name.EndsWith(\".0\"))")]
    [InlineData("{ $_.Value -gt $limit }", "Value > 90")]
    [InlineData("{ $_.Target -in $names }", "(Target == \"core-1\" || Target == \"core-2\")")]
    [InlineData("{ $_.Target -in 'core-1' }", "Target == \"core-1\"")]
    [InlineData("{ -not ($_.Scope -eq 'dc-a' -or $_.Scope -eq 'dc-b') }", "!((Scope == \"dc-a\" || Scope == \"dc-b\"))")]
    [InlineData("{ $_.Object.Name.StartsWith('ifOper') }", "Object.Name.StartsWith(\"ifOper\")")]
    [InlineData("'Value == 2'", "Value == 2")]
    public void A_scriptblock_is_stored_as_the_grammar(string predicate, string stored)
        => Assert.Equal(stored, Stored(predicate));

    /// <summary>A policy's condition is a predicate over the device, and a method of the device is called by its name.</summary>
    [Fact]
    public void A_policys_condition_over_the_device_is_translated_too()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("""
            $ctx = New-FathomContext
            Add-FathomPolicy -Name lldp -When { $_.Implements('LLDP-MIB') -and $_.Name -like 'core-*' } -Set @{ Retries = 2 } -Context $ctx | Out-Null
            $ctx['Policies:lldp:When']
            """);
        Assert.Equal("Implements(\"LLDP-MIB\") && Name.StartsWith(\"core-\")", Assert.Single(shell.Invoke()).BaseObject.ToString());
    }

    /// <summary>What the grammar cannot say is refused at the prompt, naming the part.</summary>
    [Theory]
    [InlineData("{ Get-Date }", "Get-Date")]
    [InlineData("{ $_.Object.Name -match '^if' }", "-match")]
    [InlineData("{ $_.Object.Name -like 'i?f' }", "i?f")]
    public void What_the_grammar_cannot_say_is_refused_naming_the_part(string predicate, string named)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Add-FathomWatch -Name w -Where {predicate} -Context (New-FathomContext)");
        string error;
        try
        {
            shell.Invoke();
            error = string.Join("; ", shell.Streams.Error.Select(e => e.ToString()));
        }
        catch (RuntimeException thrown)
        {
            error = thrown.Message;
        }

        Assert.Contains(named, error, StringComparison.Ordinal);
        Assert.Contains("predicate", error, StringComparison.Ordinal);
    }
}
