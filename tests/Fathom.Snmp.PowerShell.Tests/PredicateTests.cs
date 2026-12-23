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
            $config = New-FathomConfig
            Add-FathomWatch -Name w -Where {{predicate}} -Config $config | Out-Null
            $config['Watches:w:Where']
            """);
        Collection<PSObject> results = shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return Assert.Single(results).BaseObject.ToString()!;
    }

    [Theory]
    [InlineData("{ $_.Value -eq 'down' }", "string.Equals(Text, \"down\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("{ $_.Value -eq 2 }", "Value == 2")]
    [InlineData("{ $_.Value -gt 90 -and $_.Target.Tags.role -eq 'core' }", "Value > 90 && string.Equals(Tag(\"role\"), \"core\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("{ $_.Object.Name -like 'if*' }", "Object.Name.StartsWith(\"if\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("{ $_.Object.Name -like '*Status*' }", "Object.Name.Contains(\"Status\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("{ $_.Object.Name -notlike '*.0' }", "!(Object.Name.EndsWith(\".0\", StringComparison.OrdinalIgnoreCase))")]
    [InlineData("{ $_.Object.Name -clike 'if*' }", "Object.Name.StartsWith(\"if\", StringComparison.Ordinal)")]
    [InlineData("{ $_.Value -gt $limit }", "Value > 90")]
    [InlineData("{ $_.Target -in $names }", "(string.Equals(Target, \"core-1\", StringComparison.OrdinalIgnoreCase) || string.Equals(Target, \"core-2\", StringComparison.OrdinalIgnoreCase))")]
    [InlineData("{ $_.Target -in 'core-1' }", "string.Equals(Target, \"core-1\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("{ $_.Target -cin 'core-1' }", "Target == \"core-1\"")]
    [InlineData("{ $_.Target -ieq 'CORE-2' }", "string.Equals(Target, \"CORE-2\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("{ $_.Target -ceq 'core-2' }", "Target == \"core-2\"")]
    [InlineData("{ $_.Target -ne 'core-2' }", "!string.Equals(Target, \"core-2\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("{ -not ($_.Scope -eq 'dc-a' -or $_.Scope -cne 'dc-b') }", "!((string.Equals(Scope, \"dc-a\", StringComparison.OrdinalIgnoreCase) || Scope != \"dc-b\"))")]
    [InlineData("{ $_.Object.Name.StartsWith('ifOper') }", "Object.Name.StartsWith(\"ifOper\")")]
    [InlineData("'Value == 2'", "Value == 2")]
    public void A_scriptblock_is_stored_as_the_grammar(string predicate, string stored)
        => Assert.Equal(stored, Stored(predicate));

    /// <summary>
    /// A scriptblock keeps what <c>Where-Object</c> keeps (beta PS-001): the shell's <c>-eq</c>, <c>-ieq</c>, <c>-like</c> and
    /// <c>-in</c> ignore case, so a watch written in capitals matched nothing and never fired. <c>-ceq</c> still tells case apart.
    /// </summary>
    [Theory]
    [InlineData("{ $_.Target -eq 'CORE-2' }", true)]
    [InlineData("{ $_.Target -ieq 'CORE-2' }", true)]
    [InlineData("{ $_.Target -ceq 'CORE-2' }", false)]
    [InlineData("{ $_.Value -eq 'DOWN' }", true)]
    [InlineData("{ $_.Object.Name -like 'IFOPER*' }", true)]
    [InlineData("{ $_.Object.Name -clike 'IFOPER*' }", false)]
    [InlineData("{ $_.Target -in 'CORE-2','x' }", true)]
    [InlineData("{ $_.Scope -ne 'DC-A' }", false)]
    public void A_scriptblock_compares_text_as_the_shell_does(string predicate, bool kept)
    {
        SnmpVariableSample sample = new SnmpVariableSample(Fathom.Snmp.Oid.Parse("1.3.6.1.2.1.2.2.1.8.2"), Fathom.Snmp.SnmpValue.Integer(2), DateTimeOffset.UnixEpoch)
        { Target = "core-2", Scope = "dc-a", Environment = "lab" }.Deserialized(SnmpMib.Default);

        Assert.Equal(kept, FathomPredicates.Compile(Stored(predicate))(sample));
    }

    /// <summary>A policy's condition is a predicate over the device, and a method of the device is called by its name.</summary>
    [Fact]
    public void A_policys_condition_over_the_device_is_translated_too()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("""
            $config = New-FathomConfig
            Add-FathomPolicy -Name lldp -When { $_.Implements('LLDP-MIB') -and $_.Name -like 'core-*' } -Set @{ Retries = 2 } -Config $config | Out-Null
            $config['Policies:lldp:When']
            """);
        Assert.Equal("Implements(\"LLDP-MIB\") && Name.StartsWith(\"core-\", StringComparison.OrdinalIgnoreCase)", Assert.Single(shell.Invoke()).BaseObject.ToString());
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
        shell.AddScript($"Add-FathomWatch -Name w -Where {predicate} -Config (New-FathomConfig)");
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
