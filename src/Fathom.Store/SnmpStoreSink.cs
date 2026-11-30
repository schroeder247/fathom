// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fathom;

/// <summary>
/// <b>History as a sink.</b> <c>Sinks: { history: { Kind: store, Where: … } }</c> in the configuration, and every
/// sample the plane admits is written in batches to the store the host registered with
/// <see cref="SnmpStoreServiceCollectionExtensions.AddSnmpStore"/> — the same store <see cref="SnmpSampleStore.ReadAsync"/>
/// replays, so an analysis over history is the same code as an analysis over the plane.
/// </summary>
public sealed class SnmpStoreSink : ISnmpSink, ISnmpSinkKind
{
    private readonly SnmpSampleStore _store;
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
    public SnmpStoreSink(string name, SnmpSinkOptions options, SnmpSampleStore store)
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
            _flushInterval = SnmpDuration.TryParse(interval) is { } every && every > TimeSpan.Zero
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
public static class SnmpStoreServiceCollectionExtensions
{
    /// <summary>
    /// The store over a database the host configures — <c>AddSnmpStore(db =&gt; db.UseSqlite("Data Source=history.db"))</c>
    /// — and the <c>store</c> sink kind a configuration may then name.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="database">How the store reaches its database: the provider and its connection.</param>
    /// <param name="options">How much to keep, and how eagerly to write it.</param>
    public static IServiceCollection AddSnmpStore(this IServiceCollection services, Action<DbContextOptionsBuilder> database, SnmpStoreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(database);
        services.AddDbContextFactory<SnmpStoreDbContext>(database);
        // TryAdd, as EF's AddDbContextFactory beside it is: a second call changes neither, so the store and its database agree.
        services.TryAddSingleton(provider => new SnmpSampleStore(provider.GetRequiredService<IDbContextFactory<SnmpStoreDbContext>>(), options, provider.GetService<TimeProvider>()));
        services.AddSnmpSink<SnmpStoreSink>();
        return services;
    }
}
