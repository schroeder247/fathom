// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Security;
using Microsoft.Extensions.Configuration;

namespace Fathom.PowerShell;

/// <summary>
/// The <c>powershell</c> secret store kind: whatever vault <c>Get-Secret</c> reads (Microsoft.PowerShell.SecretManagement),
/// so a session's own vaults, unlocked as they are, hold the secrets its config refers to. <c>Vault</c> names one;
/// the default vault is asked when it does not.
/// </summary>
internal static class PowerShellSecretStore
{
    public const string Kind = "powershell";

    public static void Add(IConfigurationBuilder builder, FathomSecretStore store) => builder.Add(new Source(store));

    private sealed class Source(FathomSecretStore store) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new Provider(store);
    }

    private sealed class Provider(FathomSecretStore store) : ConfigurationProvider
    {
        public override void Load()
        {
            // While a cmdlet runs, in its session: its vaults, its functions, its prompt to unlock one. A store's Refresh
            // and a followed file's change come on a thread of their own, which may not enter the session, so they read in
            // one made for the read: a vault that is locked refuses there rather than asks.
            using var shell = Runspace.CanUseDefaultRunspace
                ? System.Management.Automation.PowerShell.Create(RunspaceMode.CurrentRunspace)
                : System.Management.Automation.PowerShell.Create();
            foreach (string key in store.Keys)
            {
                // The secret's name is the path the reference says: secret://ops/core-routers/auth is core-routers/auth.
                if (Read(shell, key.Replace(ConfigurationPath.KeyDelimiter, "/", StringComparison.Ordinal)) is { } secret) Data[key] = secret;
            }
        }

        private string? Read(System.Management.Automation.PowerShell shell, string name)
        {
            shell.Commands.Clear();
            shell.Streams.ClearStreams();
            shell.AddCommand("Get-Secret").AddParameter("Name", name).AddParameter("ErrorAction", ActionPreference.Stop);
            if (store.Settings.GetValueOrDefault("Vault") is { Length: > 0 } vault) shell.AddParameter("Vault", vault);
            Collection<PSObject> read;
            try
            {
                read = shell.Invoke();
            }
            catch (CommandNotFoundException missing)
            {
                throw new InvalidOperationException("there is no Get-Secret in this session; install Microsoft.PowerShell.SecretManagement and register a vault", missing);
            }
            catch (RuntimeException failed) when (failed.ErrorRecord.CategoryInfo.Category == ErrorCategory.ObjectNotFound)
            {
                return null;                                                             // no such secret: said with its key by whoever asked
            }

            return read is [{ BaseObject: var held }]
                ? SecretTextTransformationAttribute.Reveal(held) ?? held as string
                    ?? throw new InvalidOperationException($"the secret '{name}' is a {held.GetType().Name}; a secret here is a string, a SecureString or a PSCredential")
                : read.Count == 0 ? null : throw new InvalidOperationException($"'{name}' names {read.Count} secrets; name the Vault that holds the one meant");
        }
    }
}

/// <summary>
/// <b>A secure parameter takes a reference as text.</b> A passphrase is a <see cref="SecureString"/>, so that none is
/// typed where the shell keeps what is typed; <c>secret://store/path</c> says where one is and is not one, so it may be.
/// Any other text is refused, as it was.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class SecretReferenceTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => (inputData is PSObject wrapped ? wrapped.BaseObject : inputData) is string text && text.StartsWith("secret://", StringComparison.OrdinalIgnoreCase)
            ? new System.Net.NetworkCredential(string.Empty, text).SecurePassword
            : inputData;
}

/// <summary>The words a secret store says: its kind, the kind's own settings, how often it is read again and what may be read from it.</summary>
public abstract class FathomSecretStoreCmdlet : FathomConfigCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomSecretStoreCmdlet()
    {
    }

    /// <summary>The name: what a reference says (<c>secret://name/path</c>).</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>A registered kind: <c>powershell</c> (whatever <c>Get-Secret</c> reads), <c>files</c>, <c>environment</c>.</summary>
    [Parameter(Position = 1)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Kind { get; set; }

    /// <summary>The kind's own words; on Set, the whole of them.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    [Parameter]
    public Hashtable? Settings { get; set; }

    /// <summary>How often the store is read again.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Refresh { get; set; }

    /// <summary>The only secrets that may be read from it, as paths with wildcards; on Set, the whole list.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter]
    public string[]? Allow { get; set; }

    /// <summary>Whether this verb puts a new one in (Add) or changes one there (Set).</summary>
    private protected abstract bool Adding { get; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        bool exists = configuration.Secrets.TryGetValue(Name, out FathomSecretStoreOptions? store);
        if (!(Adding ? Absent(exists, "secret store", Name) : Present(exists, "secret store", Name))) return;
        if (store is null)
        {
            if (Kind is null)
            {
                WriteError(new ErrorRecord(new PSArgumentException("a new secret store needs its -Kind: powershell, files, environment, the operating system's own (dpapi, keychain, secret-service), or one registered"), "NoKind", ErrorCategory.InvalidArgument, Name));
                return;
            }

            configuration.Secrets[Name] = store = new FathomSecretStoreOptions { Kind = Kind };
        }

        if (Kind is not null) store.Kind = Kind;
        if (Refresh is not null) store.Refresh = Refresh;
        if (Settings is not null)
        {
            store.Settings.Clear();
            foreach (DictionaryEntry entry in Settings) store.Settings[entry.Key.ToString()!] = entry.Value?.ToString() ?? string.Empty;
        }

        if (Allow is not null)
        {
            store.Allow.Clear();
            foreach (string pattern in Allow) store.Allow.Add(pattern);
        }

        string name = Name;
        Result($"the secret store '{name}'", now => now.Secrets.TryGetValue(name, out FathomSecretStoreOptions? held) ? Item(held, "Fathom.FathomSecretStore", ("Name", name)) : null);
    }
}

/// <summary><b>Put a secret store in the config:</b> where the secrets the config refers to (<c>secret://name/path</c>) are kept.</summary>
/// <example>
///   <code>Add-FathomSecretStore -Name ops -Kind powershell -Settings @{ Vault = 'Network' }</code>
/// </example>
[Cmdlet(VerbsCommon.Add, "FathomSecretStore")]
[OutputType(typeof(FathomSecretStoreOptions))]
public sealed class AddFathomSecretStoreCommand : FathomSecretStoreCmdlet
{
    private protected override bool Adding => true;
}

/// <summary><b>Change a secret store</b>: the words given, over what it said.</summary>
[Cmdlet(VerbsCommon.Set, "FathomSecretStore")]
[OutputType(typeof(FathomSecretStoreOptions))]
public sealed class SetFathomSecretStoreCommand : FathomSecretStoreCmdlet
{
    private protected override bool Adding => false;
}

/// <summary><b>The secret stores the config names</b>: where secrets are, never what they are.</summary>
[Cmdlet(VerbsCommon.Get, "FathomSecretStore")]
[OutputType(typeof(FathomSecretStoreOptions))]
public sealed class GetFathomSecretStoreCommand : FathomNounCmdlet
{
    /// <summary>The names or patterns; every store when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig options = Session.Options;
        foreach (string name in Matching(options.Secrets.Keys, Name)) WriteObject(Item(options.Secrets[name], "Fathom.FathomSecretStore", ("Name", name)));
    }
}

/// <summary><b>Take a secret store out of the config.</b> One a secret still refers to is refused, naming the secret.</summary>
[Cmdlet(VerbsCommon.Remove, "FathomSecretStore", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium)]
public sealed class RemoveFathomSecretStoreCommand : FathomNounCmdlet
{
    /// <summary>The name.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomConfig configuration = Written;
        if (!Present(configuration.Secrets.ContainsKey(Name), "secret store", Name)) return;
        if (!ShouldProcess(Name, "Remove the secret store")) return;
        configuration.Secrets.Remove(Name);
    }
}
