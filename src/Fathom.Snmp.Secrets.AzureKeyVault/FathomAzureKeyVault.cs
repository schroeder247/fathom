// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom;

/// <summary>
/// <b>Secrets in Azure Key Vault</b>: the <c>azure-key-vault</c> kind of a secret store.
/// <code>
/// Secrets:
///   ops: { Kind: azure-key-vault, Settings: { Uri: https://example.vault.azure.net }, Refresh: 5m }
/// </code>
/// <c>secret://ops/core-routers/auth</c> is the vault's secret <c>core-routers--auth</c>, the name Microsoft's own
/// configuration provider reads as that key, because it is what reads here.
/// </summary>
public static class FathomAzureKeyVaultServiceCollectionExtensions
{
    /// <summary>The kind a configuration names.</summary>
    public const string Kind = "azure-key-vault";

    /// <summary>
    /// Register the <c>azure-key-vault</c> secret store kind. It signs in as the process is: a managed identity, a workload
    /// identity, or whoever is signed in on a developer's machine (<see cref="DefaultAzureCredential"/>), which needs the
    /// <c>Key Vault Secrets User</c> role on the vault. No credential is a setting.
    /// </summary>
    /// <remarks>
    /// Settings: <c>Uri</c>, the vault's address, required; <c>ClientId</c>, a user-assigned managed identity; <c>TenantId</c>,
    /// the vault's tenant when it is not the identity's own.
    /// </remarks>
    /// <param name="services">The services.</param>
    /// <param name="client">Makes the client for a store: another credential, a proxy, a private cloud. The one described above when <see langword="null"/>.</param>
    public static IServiceCollection AddFathomAzureKeyVault(this IServiceCollection services, Func<FathomSecretStore, SecretClient>? client = null)
        => services.AddFathomSecretStore(Kind, (builder, store) => builder.AddAzureKeyVault((client ?? Client)(store), new Referred(store.Keys)));

    private static SecretClient Client(FathomSecretStore store)
    {
        string said = store.Required("Uri");
        if (!Uri.TryCreate(said, UriKind.Absolute, out Uri? vault) || vault.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException($"Settings:Uri '{said}' is not a vault's address (https://example.vault.azure.net)");
        var options = new DefaultAzureCredentialOptions();
        if (store.Settings.GetValueOrDefault("ClientId") is { Length: > 0 } identity) options.ManagedIdentityClientId = identity;
        if (store.Settings.GetValueOrDefault("TenantId") is { Length: > 0 } tenant) options.TenantId = tenant;
        return new SecretClient(vault, new DefaultAzureCredential(options));
    }

    // The provider lists the vault's names and fetches what this admits: the secrets the configuration refers to, and
    // never the value of another.
    private sealed class Referred(IReadOnlyCollection<string> keys) : KeyVaultSecretManager
    {
        private readonly HashSet<string> _keys = new(keys, StringComparer.OrdinalIgnoreCase);

        public override bool Load(SecretProperties secret)
            => _keys.Contains(secret.Name.Replace("--", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal));
    }
}
