// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>The session's vaults hold the configuration's secrets.</b> A store of the <c>powershell</c> kind is whatever
/// <c>Get-Secret</c> reads: here a function of that name, which is all the kind asks of SecretManagement.
/// </summary>
public sealed class SecretStoreCmdletTests : IDisposable
{
    private readonly Runspace _runspace;

    public SecretStoreCmdletTests()
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        Run("""
            New-FathomContext | Set-FathomContext
            $global:asked = [System.Collections.Generic.List[string]]::new()
            $global:held = @{
                'lab' = 'community-from-the-vault'
                'core-routers/auth' = (ConvertTo-SecureString 'auth-pass-2026' -AsPlainText -Force)
                'odd' = @{ not = 'text' }
            }
            function global:Get-Secret {
                [CmdletBinding()] param([string] $Name, [string] $Vault)
                $global:asked.Add("$Vault/$Name")
                if ($global:held.ContainsKey($Name)) { return $global:held[$Name] }
                $missing = [System.Management.Automation.ItemNotFoundException]::new("The secret $Name was not found.")
                Write-Error -ErrorRecord ([System.Management.Automation.ErrorRecord]::new($missing, 'GetSecretNotFound', 'ObjectNotFound', $Name))
            }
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

    private const string Store = "Add-FathomSecretStore ops powershell -Settings @{ Vault = 'Network' } | Out-Null\n";

    [Fact]
    public void A_reference_is_read_from_the_sessions_vault_and_shown_as_it_was_written()
    {
        Run(Store + """
            Add-SnmpUser ops -Auth HmacSha256 -AuthPassword secret://ops/core-routers/auth | Out-Null
            Add-FathomEnvironment lab -Community secret://ops/lab | Out-Null
            Add-SnmpTarget -Environment lab -Name core-1 -Address 127.0.0.1 | Out-Null
            Add-SnmpTarget -Environment lab -Name core-2 -Address 127.0.0.2 -User ops | Out-Null
            """);

        var context = (FathomContext)Assert.Single(Run("Get-FathomContext")).BaseObject;
        Assert.Equal("community-from-the-vault", context.Environments.Targets["core-1"].Target.Community.Reveal());
        Assert.Equal("auth-pass-2026", context.Environments.Targets["core-2"].Target.User!.AuthPassword.Reveal());
        Assert.Equal(["Network/core-routers/auth", "Network/lab"], Run("$asked | Sort-Object -Unique").Select(line => line.ToString()));

        string file = Path.Combine(Directory.CreateTempSubdirectory("fathom-secrets-").FullName, "fathom.yaml");
        string shown = string.Join('\n', Run($"Get-FathomConfiguration -Effective | ForEach-Object {{ \"$($_.Key)=$($_.Value)\" }}; Save-FathomContext -Path '{file}'; Get-Content '{file}'").Select(line => line?.ToString()));
        Assert.Contains("secret://ops/lab", shown, StringComparison.Ordinal);
        Assert.Contains("secret://ops/core-routers/auth", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.DoesNotContain("from-the-vault", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("auth-pass-2026", shown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("secret://ops/absent", "the store 'ops' (powershell) has no secret 'absent'")]
    [InlineData("secret://ops/odd", "is a Hashtable; a secret here is a string, a SecureString or a PSCredential")]
    public void A_secret_the_vault_cannot_give_refuses_the_change(string reference, string why)
    {
        (_, string refused) = Invoke(Store + $"Add-FathomEnvironment lab -Community {reference}");

        Assert.Contains(why, refused, StringComparison.Ordinal);
        Assert.Empty(Run("Get-FathomEnvironment -Name lab"));
    }

    [Fact]
    public void Without_Get_Secret_the_refusal_says_what_to_install()
    {
        (_, string refused) = Invoke("Remove-Item Function:Get-Secret\n" + Store + "Add-FathomEnvironment lab -Community secret://ops/lab");

        Assert.Contains("install Microsoft.PowerShell.SecretManagement", refused, StringComparison.Ordinal);
    }

    /// <summary>A passphrase typed as text is still refused: only a reference, which is not one, is taken.</summary>
    [Fact]
    public void A_passphrase_as_text_is_refused_unless_it_is_a_reference()
    {
        (_, string refused) = Invoke("Add-SnmpUser ops -Auth HmacSha256 -AuthPassword typed-in-the-clear");

        Assert.Contains("SecureString", refused, StringComparison.Ordinal);
        Assert.Empty(Run("Get-SnmpUser"));
    }

    [Fact]
    public void The_noun_adds_lists_changes_and_removes_a_store()
    {
        Run(Store);
        PSObject held = Assert.Single(Run("Set-FathomSecretStore ops -Refresh 5m -Allow 'core-routers/*', lab"));
        Assert.Equal("ops", held.Properties["Name"].Value);
        var store = (FathomSecretStoreOptions)held.BaseObject;
        Assert.Equal(("powershell", "Network", TimeSpan.FromMinutes(5)), (store.Kind, store.Settings["Vault"], store.Refresh));
        Assert.Equal(["core-routers/*", "lab"], store.Allow);
        Assert.Single(Run("Get-FathomSecretStore o*"));

        Run("Add-FathomEnvironment lab -Community secret://ops/lab");
        (_, string used) = Invoke("Remove-FathomSecretStore ops -Confirm:$false");
        Assert.Contains("Fathom:Environments:lab:Community refers to a secret that cannot be read", used, StringComparison.Ordinal);

        Run("Set-FathomEnvironment lab -Community public | Out-Null; Remove-FathomSecretStore ops -Confirm:$false");
        Assert.Empty(Run("Get-FathomSecretStore"));
    }

    [Theory]
    [InlineData("Add-FathomSecretStore -Kind po", "powershell")]
    [InlineData("Set-FathomSecretStore -Kind fi", "files")]
    [InlineData("Set-FathomSecretStore -Name o", "ops")]
    public void The_shell_completes_kinds_and_stores(string typed, string expected)
    {
        Run(Store);
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;

        CommandCompletion completion = CommandCompletion.CompleteInput(typed, typed.Length, null, shell);

        Assert.Contains(completion.CompletionMatches, match => match.CompletionText == expected);
    }
}
