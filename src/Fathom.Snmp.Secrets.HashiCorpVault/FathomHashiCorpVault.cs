// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VaultSharp;
using VaultSharp.Core;
using VaultSharp.V1.AuthMethods;
using VaultSharp.V1.AuthMethods.AppRole;
using VaultSharp.V1.AuthMethods.Kubernetes;
using VaultSharp.V1.AuthMethods.Token;

namespace Fathom;

/// <summary>
/// <b>Secrets in HashiCorp Vault</b>: the <c>hashicorp-vault</c> kind of a secret store, over the KV version 2 engine.
/// <code>
/// Secrets:
///   ops: { Kind: hashicorp-vault, Settings: { Address: https://vault.example.net:8200, Role: fathom }, Refresh: 5m }
/// </code>
/// The last part of a reference is the field: <c>secret://ops/core-routers/auth</c> is the field <c>auth</c> of the secret
/// <c>core-routers</c>, so a user's two passphrases are one secret. A path of one part is a secret's <c>value</c>.
/// </summary>
public static class FathomHashiCorpVaultServiceCollectionExtensions
{
    /// <summary>The kind a config names.</summary>
    public const string Kind = "hashicorp-vault";

    /// <summary>
    /// Register the <c>hashicorp-vault</c> secret store kind. It signs in by what the settings name, and the credential
    /// itself comes from where Vault's own tools look: <c>Role</c> signs in to Kubernetes auth with the pod's service
    /// account, <c>RoleId</c> to AppRole with <c>VAULT_SECRET_ID</c>, and neither uses the token in <c>VAULT_TOKEN</c> or
    /// the one <c>vault login</c> left in <c>~/.vault-token</c>.
    /// </summary>
    /// <remarks>
    /// Settings: <c>Address</c>, <c>VAULT_ADDR</c> when it is not said; <c>Mount</c>, the engine's, <c>secret</c> when it is
    /// not said; <c>Namespace</c>, <c>VAULT_NAMESPACE</c> when it is not said; <c>Role</c> or <c>RoleId</c>; <c>AuthMount</c>,
    /// where that sign-in is mounted when it is not at its own name; <c>AllowInsecureHttp</c>, development-only access to
    /// a literal loopback address. It signs in anew each time the store is read, so a token that expired between two is
    /// never used.
    /// </remarks>
    /// <param name="services">The services.</param>
    /// <param name="client">Makes the client for a store: another sign-in, a private certificate authority. The one described above when <see langword="null"/>.</param>
    public static IServiceCollection AddFathomHashiCorpVault(this IServiceCollection services, Func<FathomSecretStore, IVaultClient>? client = null)
        => services.AddFathomSecretStore(Kind, (builder, store) => builder.Add(new KeyValueSource((client ?? Client)(store), store)));

    // One pool for every secure read and one proxy-free pool for loopback development: a client is made for each read,
    // and a handler for each would keep its own sockets.
    private static readonly SocketsHttpHandler s_connections = Connections(useProxy: true);
    private static readonly SocketsHttpHandler s_loopbackConnections = Connections(useProxy: false);

    private static SocketsHttpHandler Connections(bool useProxy) => new()
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseProxy = useProxy,
    };

    private static VaultClient Client(FathomSecretStore store)
    {
        string said = Said(store, "Address", "VAULT_ADDR") ?? store.Required("Address");
        if (!Uri.TryCreate(said, UriKind.Absolute, out Uri? address) || address.Scheme is not (Uri.UriSchemeHttps or Uri.UriSchemeHttp))
            throw new InvalidOperationException($"Settings:Address '{said}' is not a vault's address (https://vault.example.net:8200)");
        bool insecureLoopback = address.Scheme == Uri.UriSchemeHttp
            && address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            && IPAddress.TryParse(address.DnsSafeHost, out IPAddress? host)
            && IPAddress.IsLoopback(host)
            && bool.TryParse(store.Settings.GetValueOrDefault("AllowInsecureHttp"), out bool allowed)
            && allowed;
        if (address.Scheme == Uri.UriSchemeHttp && !insecureLoopback)
            throw new InvalidOperationException($"Settings:Address '{said}' must use HTTPS; HTTP is allowed only for a literal loopback address when Settings:AllowInsecureHttp is true");
        SocketsHttpHandler connections = insecureLoopback ? s_loopbackConnections : s_connections;
        return new VaultClient(new VaultClientSettings(address.AbsoluteUri, SignIn(store))
        {
            Namespace = Said(store, "Namespace", "VAULT_NAMESPACE"),
            MyHttpClientProviderFunc = _ => new HttpClient(connections, disposeHandler: false),
        });
    }

    private static IAuthMethodInfo SignIn(FathomSecretStore store)
    {
        string? mount = store.Settings.GetValueOrDefault("AuthMount");
        return (store.Settings.GetValueOrDefault("Role"), store.Settings.GetValueOrDefault("RoleId")) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => throw new InvalidOperationException("Settings:Role signs in with Kubernetes and Settings:RoleId with AppRole; say one"),
            ({ Length: > 0 } role, _) => new KubernetesAuthMethodInfo(mount ?? "kubernetes", role, Kept("/var/run/secrets/kubernetes.io/serviceaccount/token")
                ?? throw new InvalidOperationException("Settings:Role signs in with the pod's service account, and this process has none")),
            (_, { Length: > 0 } id) => new AppRoleAuthMethodInfo(mount ?? "approle", id, Environment.GetEnvironmentVariable("VAULT_SECRET_ID")
                ?? throw new InvalidOperationException("Settings:RoleId signs in with the secret id in VAULT_SECRET_ID, which is not set")),
            _ => new TokenAuthMethodInfo(Environment.GetEnvironmentVariable("VAULT_TOKEN") is { Length: > 0 } token ? token
                : Kept(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vault-token"))
                ?? throw new InvalidOperationException("nothing to sign in with: set VAULT_TOKEN, or Settings:Role (Kubernetes) or Settings:RoleId (AppRole)")),
        };
    }

    private static string? Said(FathomSecretStore store, string setting, string variable)
        => store.Settings.GetValueOrDefault(setting) is { Length: > 0 } said ? said : Environment.GetEnvironmentVariable(variable) is { Length: > 0 } set ? set : null;

    private static string? Kept(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : null;

    private sealed class KeyValueSource(IVaultClient client, FathomSecretStore store) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new KeyValueProvider(client, store);
    }

    /// <summary>The secrets referred to, each secret read once however many of its fields are.</summary>
    private sealed class KeyValueProvider(IVaultClient client, FathomSecretStore store) : ConfigurationProvider
    {
        // A configuration provider loads synchronously, as Microsoft's own over a vault does.
        public override void Load()
        {
            var read = new ConcurrentDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEachAsync(store.Keys.GroupBy(static key => Split(key).Secret, StringComparer.Ordinal), async (secret, _) =>
            {
                IDictionary<string, object> fields = await FieldsAsync(secret.Key).ConfigureAwait(false);
                foreach (string key in secret)
                {
                    if (fields.TryGetValue(Split(key).Field, out object? value)) read[key] = Convert.ToString(value, CultureInfo.InvariantCulture);
                }
            }).GetAwaiter().GetResult();
            Data = new Dictionary<string, string?>(read, StringComparer.OrdinalIgnoreCase);
        }

        private async Task<IDictionary<string, object>> FieldsAsync(string secret)
        {
            try
            {
                return (await client.V1.Secrets.KeyValue.V2.ReadSecretAsync(secret, mountPoint: store.Settings.GetValueOrDefault("Mount") is { Length: > 0 } mount ? mount : "secret").ConfigureAwait(false)).Data.Data;
            }
            // Not there, or its latest version deleted: absent, which the reader says by the reference's name.
            catch (VaultApiException missing) when (missing.HttpStatusCode is HttpStatusCode.NotFound) { return new Dictionary<string, object>(); }
            catch (VaultApiException refused)
            {
                // Vault lays its errors out over lines ("1 error occurred:\n\t* permission denied"); a refusal is one.
                string why = refused.ApiErrors is { } errors && string.Join("; ", errors) is { Length: > 0 } said ? said : refused.Message;
                why = string.Join(' ', why.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                throw new InvalidOperationException($"reading '{secret}': {why}", refused);
            }
        }

        private static (string Secret, string Field) Split(string key)
            => ConfigurationPath.GetParentPath(key) is { Length: > 0 } parent
                ? (parent.Replace(ConfigurationPath.KeyDelimiter, "/", StringComparison.Ordinal), ConfigurationPath.GetSectionKey(key))
                : (key, "value");
    }
}
