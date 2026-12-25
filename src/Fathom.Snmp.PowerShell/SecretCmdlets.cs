// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Security;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A secret is secure or it is refused.</b> The shell's own refusal of a string says the string back, in the error and in
/// every log the error reaches; this says what to do instead and never what was given.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class SecureSecretTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => (inputData is PSObject wrapped ? wrapped.BaseObject : inputData) switch
        {
            SecureString secure => secure,
            PSCredential credential => credential.Password,
            _ => throw new ArgumentTransformationMetadataException(
                "a secret is given as a SecureString or a PSCredential: leave -Secret out to be asked for it, or give Read-Host -AsSecureString or Get-Credential. If you typed the secret itself, the shell's history has it; change it"),
        };
}

/// <summary>The verbs over the secrets in the operating system's own stores: what they share is how one is named and shown.</summary>
public abstract class FathomSecretCmdlet : FathomCmdlet
{
    /// <summary>Only this module's cmdlets derive from it.</summary>
    private protected FathomSecretCmdlet()
    {
    }

    // As the config writes it, or without the scheme.
    private protected static FathomSecretReference Referred(string name) => FathomSecretReference.Parse(FathomSecretReference.Is(name) ? name : $"secret://{name}");

    private protected PSObject Item(FathomSecretEntry entry) => FathomItems.Of(entry, "Fathom.FathomSecret", Session, ("Name", entry.Reference.ToString()));

    /// <summary>Do it, or say why the store would not as this cmdlet's error: one secret that is refused does not end the rest of the pipeline.</summary>
    private protected void Try(string name, Action act)
    {
        try { act(); }
        catch (Exception refused) when (refused is InvalidOperationException or ArgumentException or PlatformNotSupportedException)
        {
            WriteError(new ErrorRecord(refused, "SecretRefused", refused is PlatformNotSupportedException ? ErrorCategory.NotImplemented : ErrorCategory.InvalidOperation, name));
        }
    }
}

/// <summary><b>Save a secret in the operating system's own store</b>, in place of the one of that name.</summary>
/// <example>
///   <code>Set-FathomSecret ops/core-routers/auth</code>
/// </example>
[Cmdlet(VerbsCommon.Set, "FathomSecret", SupportsShouldProcess = true)]
[OutputType(typeof(FathomSecretEntry))]
public sealed class SetFathomSecretCommand : FathomSecretCmdlet
{
    /// <summary>Where it is kept: <c>store/name</c>, or the reference as the config has it.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <summary>The secret; asked for, unseen, when not given.</summary>
    [Parameter(Mandatory = true, Position = 1, ValueFromPipelineByPropertyName = true)]
    [SecureSecretTransformation]
    [Alias("Password")]
    public SecureString Secret { get; set; } = null!;

    /// <inheritdoc/>
    protected override void ProcessRecord() => Try(Name, () =>
    {
        FathomSecretReference reference = Referred(Name);
        FathomSecretVault vault = FathomSecretVault.Open(Session.Options, reference);
        if (!ShouldProcess(reference.ToString(), $"Save the secret ({vault.Kind})")) return;
        vault.Set(reference.Path, SecretTextTransformationAttribute.Reveal(Secret)!);
        WriteObject(Item(new FathomSecretEntry(reference, vault.Kind, Saved: true, FathomSecretVault.IsReferredTo(Session.Options, reference))));
    });
}

/// <summary><b>The secrets saved, and the ones the config refers to</b>: whether each is there, never what it is.</summary>
[Cmdlet(VerbsCommon.Get, "FathomSecret")]
[OutputType(typeof(FathomSecretEntry))]
public sealed class GetFathomSecretCommand : FathomSecretCmdlet
{
    /// <summary>The names or patterns, <c>ops/core-*</c>; every secret when not given.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "a cmdlet parameter: the shell binds an array to it")]
    [Parameter(Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    [SupportsWildcards]
    public string[]? Name { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        WildcardPattern[] patterns = [.. (Name ?? ["*"]).Select(name => WildcardPattern.Get(FathomSecretReference.Is(name) ? name : $"secret://{name}", WildcardOptions.IgnoreCase))];
        // A store at a time, so one that is locked is an error and the others are still listed.
        foreach (string store in Session.Options.Secrets.Where(store => FathomSystemSecrets.Kinds.Contains(store.Value.Kind, StringComparer.OrdinalIgnoreCase)).Select(store => store.Key).ToArray())
        {
            Try(store, () =>
            {
                foreach (FathomSecretEntry entry in FathomSecretVault.List(Session.Options, store))
                    if (patterns.Any(pattern => pattern.IsMatch(entry.Reference.ToString()))) WriteObject(Item(entry));
            });
        }
    }
}

/// <summary><b>Remove a secret from the operating system's own store</b>, after asking.</summary>
[Cmdlet(VerbsCommon.Remove, "FathomSecret", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.High)]
public sealed class RemoveFathomSecretCommand : FathomSecretCmdlet
{
    /// <summary>Where it is kept: <c>store/name</c>, or the reference as the config has it.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord() => Try(Name, () =>
    {
        FathomSecretReference reference = Referred(Name);
        FathomSecretVault vault = FathomSecretVault.Open(Session.Options, reference.Store);
        if (!vault.Contains(reference.Path))
        {
            WriteError(new ErrorRecord(new ItemNotFoundException($"'{reference}' is not saved; Get-FathomSecret says what is"), "NotFound", ErrorCategory.ObjectNotFound, Name));
            return;
        }

        string what = FathomSecretVault.IsReferredTo(Session.Options, reference) ? "Remove the secret, which the config refers to and will not start without" : "Remove the secret";
        if (ShouldProcess(reference.ToString(), what)) vault.Remove(reference.Path);
    });
}
