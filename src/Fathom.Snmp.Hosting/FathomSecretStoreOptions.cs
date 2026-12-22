// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fathom;

/// <summary>
/// <b>Where secrets are kept.</b> A store is a kind registered in code
/// (<see cref="FathomSecretStoreServiceCollectionExtensions.AddFathomSecretStore"/>, as a sink kind is) and named here;
/// any secret in the configuration may then be a reference to it — <c>AuthPassword: secret://ops/core-routers/auth</c> —
/// instead of the secret. The configuration keeps the reference; the value is read when a target, a user or an agent is
/// made from it.
/// </summary>
/// <remarks>
/// The settings say where the store is, never how to sign in to it: a store signs in with the machine's own identity or
/// its environment, and a setting that is itself a reference is refused.
/// </remarks>
[OptionsSection("secrets", FathomOptionsCardinality.Named, Order = 5)]
public sealed class FathomSecretStoreOptions : IFathomNamedOptions
{
    /// <summary>Which registered kind: <c>files</c>, <c>environment</c>, or one a package or the host registered.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "a secret store needs a Kind")]
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// The secrets this configuration may read from the store, as paths with wildcards: <c>core-routers/*</c> for one
    /// level, <c>snmp/**</c> for everything beneath. Every secret in it when none is named.
    /// </summary>
    public IList<string> Allow { get; } = [];

    /// <summary>
    /// How often its secrets are read again while the host runs, so one that changed there reaches what uses it. Read
    /// once, and again only when the configuration refers to another, when unset.
    /// </summary>
    public TimeSpan? Refresh { get; set; }

    /// <summary>The kind's own words — <c>Path</c> for <c>files</c>, <c>Prefix</c> for <c>environment</c>.</summary>
    public IDictionary<string, string> Settings { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A declared store being opened: what a kind is given to say where its configuration comes from.</summary>
/// <param name="Name">The store's name in the configuration.</param>
/// <param name="Settings">Its settings.</param>
/// <param name="Keys">
/// The secrets the configuration refers to, as configuration keys (<c>core-routers:auth</c>), so a kind whose source
/// can read one secret at a time reads these and no others.
/// </param>
public sealed record FathomSecretStore(string Name, IReadOnlyDictionary<string, string> Settings, IReadOnlyCollection<string> Keys)
{
    /// <summary>A setting this kind cannot do without.</summary>
    /// <param name="setting">Its name.</param>
    /// <exception cref="InvalidOperationException">It is not said.</exception>
    public string Required(string setting) => Settings.GetValueOrDefault(setting) is { Length: > 0 } said
        ? said
        : throw new InvalidOperationException($"Settings:{setting} is missing");
}

/// <summary>A registered store kind: the alias a configuration names, and the configuration provider that reads it.</summary>
/// <param name="Kind">The alias.</param>
/// <param name="Add">Adds the provider to a configuration that is the store's alone, never merged into Fathom's.</param>
public sealed record FathomSecretStoreKind(string Kind, Action<IConfigurationBuilder, FathomSecretStore> Add)
{
    // The two the framework reads by itself. A path segment is a section, so core-routers/auth is the file
    // core-routers__auth, as Docker, Kubernetes and systemd secrets laid over a configuration are named already.
    /// <summary>The kinds every configuration has: <c>files</c> and <c>environment</c>.</summary>
    public static IReadOnlyList<FathomSecretStoreKind> BuiltIn { get; } =
    [
        new("files", static (builder, store) => builder.AddKeyPerFile(Path.GetFullPath(store.Required("Path")), optional: false, reloadOnChange: false)),
        new("environment", static (builder, store) => builder.AddEnvironmentVariables(store.Settings.GetValueOrDefault("Prefix") ?? string.Empty)),
    ];
}

/// <summary>Registering secret store kinds.</summary>
public static class FathomSecretStoreServiceCollectionExtensions
{
    /// <summary>
    /// Register a secret store kind a configuration may name under <c>Secrets</c>, over any configuration provider:
    /// <c>services.AddFathomSecretStore("azure-key-vault", (builder, store) =&gt; builder.AddAzureKeyVault(…))</c>.
    /// A kind registered again replaces the one before it, a built-in one included.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="kind">The alias a configuration names it by.</param>
    /// <param name="add">Adds the provider to the store's own configuration, from its settings.</param>
    public static IServiceCollection AddFathomSecretStore(this IServiceCollection services, string kind, Action<IConfigurationBuilder, FathomSecretStore> add)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(add);
        services.AddSnmpOptionsGraph();                                                      // a configuration naming a store is validated like any other
        return services.AddSingleton(new FathomSecretStoreKind(kind, add));
    }

    /// <summary>
    /// Compose without reading a secret: a reference, or an <c>enc.v1.</c> token, is checked for its form and its store and
    /// left as it is, and no store is asked. For a check of a configuration where its vaults are not reachable, such as a
    /// build; what is composed this way cannot speak to a device whose secret it left unread.
    /// </summary>
    /// <param name="services">The services.</param>
    public static IServiceCollection AddUnreadFathomSecrets(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSnmpOptionsGraph();
        return services.Replace(ServiceDescriptor.Singleton(FathomSecretReader.Unopened));
    }
}
