// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Text.Json;
using Amazon;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom;

/// <summary>
/// <b>Secrets in AWS Secrets Manager</b>: the <c>aws-secrets-manager</c> kind of a secret store.
/// <code>
/// Secrets:
///   ops: { Kind: aws-secrets-manager, Settings: { Region: eu-west-1, Prefix: snmp/ }, Refresh: 5m }
/// </code>
/// The last part of a reference is the key, as the console stores a secret's key/value pairs:
/// <c>secret://ops/core-routers/auth</c> is <c>auth</c> in the secret <c>snmp/core-routers</c>. A path of one part is the
/// whole of a secret stored as plain text: <c>secret://ops/lab</c> is <c>snmp/lab</c>.
/// </summary>
public static class FathomAwsSecretsManagerServiceCollectionExtensions
{
    /// <summary>The kind a configuration names.</summary>
    public const string Kind = "aws-secrets-manager";

    /// <summary>
    /// Register the <c>aws-secrets-manager</c> secret store kind. It signs in as the AWS SDK does everywhere: the
    /// environment, a profile, or the role of the container, function or instance it runs in, which needs
    /// <c>secretsmanager:GetSecretValue</c> on the secrets. No credential is a setting.
    /// </summary>
    /// <remarks>Settings: <c>Region</c>, the SDK's own when it is not said; <c>Prefix</c>, what every secret's name starts with.</remarks>
    /// <param name="services">The services.</param>
    /// <param name="client">
    /// Makes the client for a store, disposed when the store has been read: another credential, another account's role. The
    /// one described above when <see langword="null"/>.
    /// </param>
    public static IServiceCollection AddFathomAwsSecretsManager(this IServiceCollection services, Func<FathomSecretStore, IAmazonSecretsManager>? client = null)
        => services.AddFathomSecretStore(Kind, (builder, store) => builder.Add(new SecretsManagerSource(client ?? Client, store)));

    // The region is said twice: with an endpoint of its own in AWS_ENDPOINT_URL, the SDK signs for the region of the
    // environment instead of the one the client was made for.
    private static AmazonSecretsManagerClient Client(FathomSecretStore store)
        => store.Settings.GetValueOrDefault("Region") is { Length: > 0 } region
            ? new(new AmazonSecretsManagerConfig { RegionEndpoint = RegionEndpoint.GetBySystemName(region), AuthenticationRegion = region })
            : new();

    private sealed class SecretsManagerSource(Func<FathomSecretStore, IAmazonSecretsManager> client, FathomSecretStore store) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new SecretsManagerProvider(client, store);
    }

    /// <summary>The secrets referred to, each secret read once however many of its keys are.</summary>
    private sealed class SecretsManagerProvider(Func<FathomSecretStore, IAmazonSecretsManager> client, FathomSecretStore store) : ConfigurationProvider
    {
        // A configuration provider loads synchronously, as Microsoft's own over a vault does.
        public override void Load()
        {
            using IAmazonSecretsManager manager = client(store);
            var read = new ConcurrentDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEachAsync(store.Keys.GroupBy(Name, StringComparer.Ordinal), async (secret, cancellationToken) =>
            {
                if (await TextAsync(manager, secret.Key, cancellationToken).ConfigureAwait(false) is not { } text) return;
                foreach (string key in secret)
                {
                    if ((ConfigurationPath.GetParentPath(key) is null ? text : Field(text, ConfigurationPath.GetSectionKey(key))) is { } value) read[key] = value;
                }
            }).GetAwaiter().GetResult();
            Data = new Dictionary<string, string?>(read, StringComparer.OrdinalIgnoreCase);
        }

        private string Name(string key)
            => store.Settings.GetValueOrDefault("Prefix") + (ConfigurationPath.GetParentPath(key) ?? key).Replace(ConfigurationPath.KeyDelimiter, "/", StringComparison.Ordinal);

        private static async Task<string?> TextAsync(IAmazonSecretsManager manager, string name, CancellationToken cancellationToken)
        {
            try { return (await manager.GetSecretValueAsync(new GetSecretValueRequest { SecretId = name }, cancellationToken).ConfigureAwait(false)).SecretString; }
            // Not there: absent, which the reader says by the reference's name.
            catch (ResourceNotFoundException) { return null; }
            catch (AmazonSecretsManagerException refused) { throw new InvalidOperationException($"reading '{name}': {refused.Message}", refused); }
        }

        // A secret that is plain text has no keys: the one asked for is absent.
        private static string? Field(string text, string field)
        {
            try
            {
                using JsonDocument pairs = JsonDocument.Parse(text);
                return pairs.RootElement.ValueKind is JsonValueKind.Object && pairs.RootElement.TryGetProperty(field, out JsonElement value) ? value.ToString() : null;
            }
            catch (JsonException) { return null; }
        }
    }
}
