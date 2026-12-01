// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Fathom;

/// <summary>How much history to keep, and how eagerly to write it.</summary>
public sealed record SnmpStoreOptions
{
    /// <summary>How many rows to buffer before writing. A batch is one round trip instead of a hundred.</summary>
    public int BatchSize { get; init; } = 100;

    /// <summary>
    /// The longest a sample waits in a partial batch before it is written: ten seconds by default. A slow plane
    /// (one sample a minute against a batch of a hundred) otherwise holds an hour and more of history in memory,
    /// lost on any crash. A batch that fills first is written at once, as ever.
    /// </summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long to keep a sample, or <see langword="null"/> to keep everything.
    /// </summary>
    /// <remarks>
    /// Null means nothing is ever deleted, and that is the default on purpose: losing history because a
    /// setting defaulted to a week is not recoverable, and a store that grows is a problem an operator can
    /// see coming.
    /// </remarks>
    public TimeSpan? Retention { get; init; }
}

/// <summary>
/// <b>The store is a pipeline stage.</b> Its sink takes the stream's own interface, so a monitor, a narrowed
/// scope, or any LINQ query over either is kept the same way — every upstream <c>Where</c> composes with it
/// for free.
/// </summary>
public sealed class SnmpSampleStore
{
    private readonly IDbContextFactory<SnmpStoreDbContext> _databases;
    private readonly SnmpStoreOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Create the store.</summary>
    /// <param name="databases">Where the rows go.</param>
    /// <param name="options">How much to keep, and how eagerly.</param>
    /// <param name="timeProvider">The clock retention is measured against.</param>
    public SnmpSampleStore(
        IDbContextFactory<SnmpStoreDbContext> databases,
        SnmpStoreOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _databases = databases ?? throw new ArgumentNullException(nameof(databases));
        _options = options ?? new SnmpStoreOptions();
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>How much this store keeps, and how eagerly it writes.</summary>
    public SnmpStoreOptions Options => _options;

    /// <summary>How many rows have been written.</summary>
    public long Written { get; private set; }

    /// <summary>Create the tables if they are not there. The store owns its schema; there are no migrations.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        SnmpStoreDbContext database = await _databases.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable _ = database.ConfigureAwait(false);
        await database.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Keep everything <paramref name="samples"/> yields, until it ends or the token is cancelled.
    /// </summary>
    /// <remarks>
    /// Batched, and flushed on <b>cancellation as well as completion</b>: a shutdown that discarded what it
    /// had already taken would silently lose the last minute of history every time a service restarted,
    /// which is exactly when somebody later wants to know what happened.
    /// </remarks>
    /// <param name="samples">The stream to keep — a monitor, a scope's, or a query over either.</param>
    /// <param name="cancellationToken">Stops the keeping; what was taken is still written.</param>
    public Task WriteAsync(
        IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken = default)
        => WriteAsync(samples, _options.BatchSize, _options.FlushInterval, cancellationToken);

    /// <summary>
    /// <see cref="WriteAsync(IAsyncEnumerable{SnmpVariableSample}, CancellationToken)"/> with a batch size and
    /// flush interval of its own: a sink's <c>Settings</c> override the store's for that sink.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A batch is written when it fills or when <paramref name="flushInterval"/> passes, whichever is first.
    /// The interval is a <see cref="PeriodicTimer"/> on the store's <see cref="TimeProvider"/>, raced against the
    /// stream's next sample: the pending <c>MoveNextAsync</c> is kept across ticks rather than restarted, because
    /// an async enumerator allows one move in flight and a sample half-read must not be dropped.
    /// </para>
    /// </remarks>
    internal async Task WriteAsync(
        IAsyncEnumerable<SnmpVariableSample> samples, int batchSize, TimeSpan flushInterval, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(flushInterval, TimeSpan.Zero);

        var batch = new List<SampleRecord>(Math.Min(batchSize, 1024));
        using var timer = new PeriodicTimer(flushInterval, _time);
        IAsyncEnumerator<SnmpVariableSample> reading = samples.GetAsyncEnumerator(cancellationToken);
        Task<bool>? moving = null;
        Task<bool>? ticking = null;
        try
        {
            while (true)
            {
                moving ??= reading.MoveNextAsync().AsTask();
                ticking ??= timer.WaitForNextTickAsync(cancellationToken).AsTask();
                if (await Task.WhenAny(moving, ticking).ConfigureAwait(false) == ticking && !moving.IsCompleted)
                {
                    Task<bool> tick = ticking;
                    ticking = null;
                    await tick.ConfigureAwait(false);          // a cancelled wait throws, and ends the keeping below
                    await FlushAsync(batch, CancellationToken.None).ConfigureAwait(false);
                    continue;
                }

                bool more = await moving.ConfigureAwait(false);
                moving = null;
                if (!more) break;
                // A failure is not kept: the history is what the devices said, and a failure's NULL read back would claim
                // a device said NULL. Availability is a fact of its own (PHILOSOPHY-APPLIED §7.3).
                if (reading.Current.Failure is not null) continue;
                batch.Add(SampleRecord.From(reading.Current));
                if (batch.Count >= batchSize) await FlushAsync(batch, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* the caller asked to stop; what was taken is still kept */ }
        finally
        {
            // CancellationToken.None deliberately: this write is the one that must not be cancelled.
            await FlushAsync(batch, CancellationToken.None).ConfigureAwait(false);
            if (moving is { IsCompleted: false })
            {
                try { await moving.ConfigureAwait(false); }
                catch (OperationCanceledException) { /* the move the cancellation ended */ }
            }

            await reading.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// History as a stream again, oldest first: what the <paramref name="where"/> keeps, in the order it
    /// happened, each sample deserialized by <paramref name="mib"/> so it is the record everything above the
    /// environment already works with. A plane over it, a twin fed by it, or <c>Paced</c> through a clock
    /// replays the network as it was.
    /// </summary>
    /// <param name="where">Which rows; everything when <see langword="null"/>. Reaches the database as SQL.</param>
    /// <param name="mib">The names the samples come back in; the standard corpus when <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    public async IAsyncEnumerable<SnmpVariableSample> ReadAsync(
        System.Linq.Expressions.Expression<Func<SampleRecord, bool>>? where = null,
        SnmpMib? mib = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        SnmpMib names = mib ?? SnmpMib.Default;
        SnmpStoreDbContext database = await _databases.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable _ = database.ConfigureAwait(false);
        IQueryable<SampleRecord> rows = database.Samples.AsNoTracking();
        if (where is not null) rows = rows.Where(where);
        await foreach (SampleRecord row in rows.OrderBy(row => row.At).ThenBy(row => row.Id).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
            yield return row.ToSample().Deserialized(names);
    }

    private async Task FlushAsync(List<SampleRecord> batch, CancellationToken cancellationToken)
    {
        if (batch.Count == 0) return;

        SnmpStoreDbContext database = await _databases.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable _ = database.ConfigureAwait(false);
        database.Samples.AddRange(batch);
        await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        Written += batch.Count;
        batch.Clear();

        // Swept on the way past rather than on a timer: retention that needs its own scheduler is a second
        // thing to run, and the write is already the moment the store grew.
        if (_options.Retention is { } keep)
        {
            DateTimeOffset before = _time.GetUtcNow() - keep;
            await database.Samples.Where(row => row.At < before)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
