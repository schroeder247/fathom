// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Secrets.Tests;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary><b>The FathomSecret cmdlets</b> over the real store of the system the suite runs on.</summary>
public sealed class SecretCmdletTests : IDisposable
{
    private const string Secret = "find-me-2026";
    private readonly Runspace _runspace;

    public SecretCmdletTests(SystemStore system)
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        string settings = string.Join("; ", system.Fresh().Select(said => $"{said.Key} = '{said.Value}'"));
        Run($$"""
            New-FathomConfig | Set-FathomConfig
            Add-FathomSecretStore ops {{FathomSystemSecrets.Kind}} -Settings @{ {{settings}} } -Allow campus, 'core/*' | Out-Null
            Add-FathomSecretStore vault environment | Out-Null
            $global:secret = ConvertTo-SecureString '{{Secret}}' -AsPlainText -Force
            """);
    }

    public void Dispose() => _runspace.Dispose();

    private (Collection<PSObject> Results, string Errors) Invoke(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        try
        {
            Collection<PSObject> results = shell.Invoke();
            return (results, string.Join("; ", shell.Streams.Error.Select(error => error.ToString())));
        }
        catch (RuntimeException terminated)
        {
            return ([], terminated.Message);
        }
    }

    private Collection<PSObject> Run(string script)
    {
        (Collection<PSObject> results, string errors) = Invoke(script);
        Assert.Equal("", errors);
        return results;
    }

    private string Said(string script) => string.Join('\n', Run(script).Select(line => line?.ToString()));

    [Fact]
    public void A_secret_is_saved_used_listed_and_removed()
    {
        Assert.Equal("secret://ops/campus True False", Said("Set-FathomSecret ops/campus $secret | ForEach-Object { \"$($_.Name) $($_.Saved) $($_.Used)\" }"));

        Run("Add-FathomEnvironment lab -Community secret://ops/campus | Out-Null; Add-SnmpTarget -Environment lab -Name core-1 -Address 127.0.0.1 | Out-Null");
        var fathom = (FathomHost)Assert.Single(Run("Get-FathomConfig")).BaseObject;
        Assert.Equal(Secret, fathom.Environments.Targets["core-1"].Target.Community.Reveal());

        string shown = Said("Get-FathomSecret | Out-String -Width 200; Get-FathomSecret | Format-List * | Out-String; Get-FathomSecret | Select-Object * -ExcludeProperty Config | ConvertTo-Json");
        Assert.Matches(@"secret://ops/campus\s+\S+\s+True\s+True", shown);
        Assert.DoesNotContain(Secret, shown, StringComparison.Ordinal);

        Run("Set-FathomSecret core/auth ([pscredential]::new('x', $secret)) -ErrorAction SilentlyContinue; Set-FathomSecret ops/core/auth ([pscredential]::new('x', $secret)) | Out-Null");
        Assert.Equal("secret://ops/core/auth", Said("Get-FathomSecret ops/core* | ForEach-Object Name"));
        Run("Get-FathomSecret | Where-Object { -not $_.Used } | Remove-FathomSecret -Confirm:$false");
        Assert.Equal("secret://ops/campus", Said("Get-FathomSecret | ForEach-Object Name"));
    }

    [Theory]
    [InlineData($"Set-FathomSecret ops/campus {Secret}")]
    [InlineData($"Set-FathomSecret ops/campus -Secret '{Secret}'")]
    [InlineData($"[pscustomobject]@{{ Name = 'ops/campus'; Password = '{Secret}' }} | Set-FathomSecret")]
    public void A_secret_given_as_text_is_refused_and_not_repeated(string script)
    {
        (_, string refused) = Invoke(script);
        Assert.Contains("a secret is given as a SecureString or a PSCredential", refused, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, refused, StringComparison.Ordinal);
        Assert.Empty(Run("Get-FathomSecret"));
    }

    [Theory]
    [InlineData("Set-FathomSecret ops/servers/auth $secret", "Allow")]
    [InlineData("Set-FathomSecret vault/campus $secret", "its own tool")]
    [InlineData("Set-FathomSecret nowhere/campus $secret", "declares no store 'nowhere'")]
    [InlineData("Set-FathomSecret campus $secret", "is not a secret reference")]
    [InlineData("Set-FathomSecret ops/campus ([securestring]::new())", "is empty")]
    [InlineData("Remove-FathomSecret ops/campus -Confirm:$false", "is not saved")]
    public void What_cannot_be_done_is_an_error_and_the_next_still_runs(string script, string why)
    {
        (Collection<PSObject> results, string errors) = Invoke(script + "; 'next'");
        Assert.Contains(why, errors, StringComparison.Ordinal);
        Assert.Equal("next", Assert.Single(results).ToString());
    }

    [Fact]
    public void What_if_saves_and_removes_nothing()
    {
        Run("Set-FathomSecret ops/campus $secret -WhatIf");
        Assert.Empty(Run("Get-FathomSecret"));
        Run("Set-FathomSecret ops/campus $secret | Out-Null; Remove-FathomSecret ops/campus -WhatIf");
        Assert.Single(Run("Get-FathomSecret"));
    }

    [Fact]
    public void A_name_completes_from_what_is_saved()
    {
        Run("Set-FathomSecret ops/core/auth $secret | Out-Null");
        Assert.Equal("ops/core/auth", Said("(TabExpansion2 'Remove-FathomSecret op' 22).CompletionMatches.CompletionText"));
    }
}
