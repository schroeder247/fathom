// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>History as a sink.</b> <c>Sinks: { history: { Kind: store, Where: … } }</c> in the configuration, and every
/// sample the plane admits is written in batches to the store the host registered with
/// <see cref="FathomStoreServiceCollectionExtensions.AddFathomStore"/> — the same store <see cref="FathomSampleStore.ReadAsync"/>
/// replays, so an analysis over history is the same code as an analysis over the plane.
/// </summary>
public sealed class FathomStoreSink : IFathomSink, IFathomSinkKind
{
    private readonly FathomSampleStore _store;
    private readonly int _batchSize;
    private readonly TimeSpan _flushInterval;

    /// <summary>Create the sink, as the container does from the configuration.</summary>
    /// <param name="name">The sink's name in the configuration.</param>
    /// <param name="options">
    /// Its options; <c>Settings: { BatchSize, FlushInterval }</c> override the store's own for this sink — how
    /// many samples make a write, and the longest one waits in a partial batch (<c>10s</c>, <c>1m</c>).
    /// </param>
    /// <param name="store">The store the host registered.</param>
    /// <exception cref="ArgumentException">A setting is not a positive count or a positive duration; the message names its key.</exception>
    public FathomStoreSink(string name, FathomSinkOptions options, FathomSampleStore store)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(options);
        _store = store ?? throw new ArgumentNullException(nameof(store));

        // Read at composition, so a setting that cannot work fails where it was written, naming its key.
        _batchSize = store.Options.BatchSize;
        _flushInterval = store.Options.FlushInterval;
        if (options.Settings.TryGetValue("BatchSize", out string? batch))
            _batchSize = int.TryParse(batch, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int size) && size > 0
                ? size
                : throw new ArgumentException($"Fathom:Sinks:{name}:Settings:BatchSize: '{batch}' is not a positive count of samples", nameof(options));
        if (options.Settings.TryGetValue("FlushInterval", out string? interval))
            _flushInterval = FathomDuration.TryParse(interval) is { } every && every > TimeSpan.Zero
                ? every
                : throw new ArgumentException($"Fathom:Sinks:{name}:Settings:FlushInterval: '{interval}' is not a positive duration (10s, 1m, 00:00:10)", nameof(options));
    }

    /// <inheritdoc/>
    public static string Kind => "store";

    /// <inheritdoc/>
    public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
    {
        await _store.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await _store.WriteAsync(samples, _batchSize, _flushInterval, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Registering the store, and the <c>store</c> sink kind with it.</summary>
public static class FathomStoreServiceCollectionExtensions
{
    /// <summary>
    /// The store over a database the host configures — <c>AddFathomStore(db =&gt; db.UseSqlite("Data Source=history.db"))</c>
    /// — and the <c>store</c> sink kind a configuration may then name. Its own words are <c>Fathom:Store</c>
    /// (<c>BatchSize</c>, <c>FlushInterval</c>, <c>Retention</c>), bound from the same configuration as the rest of
    /// <c>Fathom</c>; <paramref name="configure"/> runs over what the configuration said, as every options delegate does.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="database">How the store reaches its database: the provider and its connection — code, not a key.</param>
    /// <param name="configure">How much to keep and how eagerly to write it, over the configuration's <c>Fathom:Store</c>.</param>
    public static IServiceCollection AddFathomStore(this IServiceCollection services, Action<DbContextOptionsBuilder> database, Action<FathomStoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(database);
        services.AddDbContextFactory<FathomStoreDbContext>(database);
        // The store's section of the one configuration, strict as the core's is; a wrong value is refused naming its key.
        services.AddFathomSection<FathomStoreOptions>((section, options) => section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true))
            .Validate(options => options.BatchSize > 0, "Fathom:Store:BatchSize must be a positive count of samples")
            .Validate(options => options.FlushInterval > TimeSpan.Zero, "Fathom:Store:FlushInterval must be a positive duration")
            .Validate(options => options.Retention is not { } kept || kept > TimeSpan.Zero, "Fathom:Store:Retention must be a positive duration, or unset to keep everything")
            .ValidateOnStart();
        if (configure is not null) services.Configure(configure);
        // TryAdd, as EF's AddDbContextFactory beside it is: a second call changes neither, so the store and its database agree.
        services.TryAddSingleton(provider => new FathomSampleStore(
            provider.GetRequiredService<IDbContextFactory<FathomStoreDbContext>>(),
            provider.GetRequiredService<IOptions<FathomStoreOptions>>().Value,
            provider.GetService<TimeProvider>()));
        services.AddFathomSink<FathomStoreSink>();
        return services;
    }
}
