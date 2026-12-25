// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom;

/// <summary>
/// <b>Secrets in the operating system's own store</b>: the <c>dpapi</c> kind on Windows, <c>keychain</c> on macOS and
/// <c>secret-service</c> on Linux.
/// <code>
/// Secrets:
///   ops: { Kind: keychain }
/// </code>
/// A secret is found by the path a reference says: <c>secret://ops/core-routers/auth</c> is <c>core-routers/auth</c>.
/// <see cref="FathomSecretVault"/> saves, lists and removes them.
/// </summary>
public static class FathomSystemSecrets
{
    /// <summary>Windows: secrets encrypted by the Data Protection API, in a file.</summary>
    public const string Dpapi = "dpapi";

    /// <summary>macOS: a keychain.</summary>
    public const string Keychain = "keychain";

    /// <summary>Linux: the Secret Service of the user's session, which GNOME Keyring and KWallet provide.</summary>
    public const string SecretService = "secret-service";

    /// <summary>The kinds, each one operating system's.</summary>
    public static IReadOnlyList<string> Kinds { get; } = [Dpapi, Keychain, SecretService];

    /// <summary>This operating system's kind.</summary>
    /// <exception cref="PlatformNotSupportedException">It has none.</exception>
    public static string Kind
        => OperatingSystem.IsWindows() ? Dpapi
            : OperatingSystem.IsMacOS() ? Keychain
            : OperatingSystem.IsLinux() ? SecretService
            : throw new PlatformNotSupportedException("this operating system has no store Fathom keeps secrets in; use the files kind");

    /// <summary>
    /// Register the three kinds. All of them on every system, so a config that names another's is told whose it is
    /// instead of that there is no such kind.
    /// </summary>
    /// <param name="services">The services.</param>
    public static IServiceCollection AddFathomSystemSecrets(this IServiceCollection services)
    {
        foreach (string kind in Kinds)
            services.AddFathomSecretStore(kind, (builder, store) => builder.Add(new Source(FathomSecretVault.Open(kind, store.Settings), store.Keys)));
        return services;
    }

    private sealed class Source(FathomSecretVault vault, IReadOnlyCollection<string> keys) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new Provider(vault, keys);
    }

    private sealed class Provider(FathomSecretVault vault, IReadOnlyCollection<string> keys) : ConfigurationProvider
    {
        // The secrets the config refers to, and no others: each read may be a question on the user's screen.
        public override void Load()
        {
            foreach (string key in keys)
                if (vault.Get(key.Replace(ConfigurationPath.KeyDelimiter, "/", StringComparison.Ordinal)) is { } secret) Data[key] = secret;
        }
    }
}
