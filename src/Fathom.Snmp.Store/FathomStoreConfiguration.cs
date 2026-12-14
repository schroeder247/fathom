// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>The store's words on the configuration object, as a file says them.</summary>
public static class FathomStoreConfigurationExtensions
{
    /// <summary>
    /// <b>How much history to keep, and how eagerly to write it: <c>Fathom:Store</c>, written on the configuration</b> over
    /// what it already says, so a file read into the object and a chain that adds to it are one configuration, and every exit
    /// carries it: a context made from the object hands it to <c>AddFathomStore</c>, and an export writes it. Each key is
    /// written as it differs from the store's defaults, so the configuration says only what was set.
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="configure">The store's words, over what the configuration said.</param>
    /// <returns>The configuration, so a sibling follows.</returns>
    /// <example><code>new FathomConfiguration().WithStore(store => store.Retention = TimeSpan.FromDays(30))</code></example>
    public static FathomConfiguration WithStore(this FathomConfiguration configuration, Action<FathomStoreOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(configure);
        var store = new FathomStoreOptions();
        configuration.GetSection("Store", typeof(FathomStoreOptions)).Bind(store, binder => binder.ErrorOnUnknownConfiguration = true);
        configure(store);
        return configuration.WithSection(store, FathomStoreJson.Default.FathomStoreOptions);
    }
}

/// <summary>The store's options as the configuration writes them: nothing null.</summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FathomStoreOptions))]
internal sealed partial class FathomStoreJson : JsonSerializerContext;
