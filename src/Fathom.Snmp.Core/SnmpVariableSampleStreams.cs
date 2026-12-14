// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;

namespace Fathom;

/// <summary>
/// <b>Operators over any stream of samples.</b> What the BCL's async LINQ lacks for this data: cutting an
/// endless stream into windows of time. <see cref="FathomDataPlane"/> exposes them on the hosted stream; they
/// are here so a replayed stream, a store's history or a test's array gets the same answer.
/// </summary>
/// <remarks>
/// <c>Buffer(TimeSpan)</c> exists in Ix and in Rx, and Fathom carries neither (applied §5.9b). A window here
/// is keyed by the sample's own clock, <see cref="SnmpVariableSample.At"/>, rather than by arrival: no timer,
/// no wall clock, the same answer for a live stream and a replayed one, and a test that needs no
/// <c>FakeTimeProvider</c>. The price is that a quiet window is delivered when the next window's first
/// sample arrives, not the instant it ends — a dashboard that must close windows on time reads
/// <see cref="FathomMonitor.Current"/> on its own timer instead. The adapter is the minimal one the conventions
/// allow (§0a): an iterator, a sorted map of open windows, one window of lateness tolerated for sources merged
/// out of order.
/// </remarks>
public static class SnmpVariableSampleStreams
{
    /// <summary>
    /// The stream cut into windows of <paramref name="width"/>, aligned to the epoch, each delivered once the
    /// stream has moved a full window past it (or at the end). Samples that arrive late by less than one
    /// window still land in theirs.
    /// </summary>
    /// <param name="samples">The stream — a monitor, a merge of monitors, or anything LINQ made of one.</param>
    /// <param name="width">How wide a window is.</param>
    public static IAsyncEnumerable<SnmpVariableSampleBatch> Windows(
        this IAsyncEnumerable<SnmpVariableSample> samples, TimeSpan width)
    {
        // Validated here, when the operator is applied, the way the BCL's own operators do — not at the
        // first MoveNext, where a bad argument would surface far from the line that wrote it.
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(width, TimeSpan.Zero);
        return WindowsAsync(samples, width);
    }

    private static async IAsyncEnumerable<SnmpVariableSampleBatch> WindowsAsync(
        IAsyncEnumerable<SnmpVariableSample> samples,
        TimeSpan width,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var open = new SortedDictionary<long, List<SnmpVariableSample>>();
        await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            long key = sample.At.UtcTicks / width.Ticks;
            if (!open.TryGetValue(key, out List<SnmpVariableSample>? window)) open[key] = window = [];
            window.Add(sample);

            // Deliver every window at least one full window older than this sample's: late arrivals from a
            // merge have had their chance, and the stream never holds more than two windows.
            while (open.Count > 0 && open.Keys.First() < key - 1)
            {
                long oldest = open.Keys.First();
                yield return new SnmpVariableSampleBatch(new DateTimeOffset(oldest * width.Ticks, TimeSpan.Zero), width, open[oldest]);
                open.Remove(oldest);
            }
        }

        foreach ((long start, List<SnmpVariableSample> window) in open)
            yield return new SnmpVariableSampleBatch(new DateTimeOffset(start * width.Ticks, TimeSpan.Zero), width, window);
    }

    /// <summary>
    /// <b>Chunks by count, or by time, whichever comes first</b> -- the BCL's <c>Chunk(size)</c> with an interval: a chunk
    /// goes as soon as it holds <paramref name="size"/> samples, and what a quiet stream holds goes when
    /// <paramref name="interval"/> passes on <paramref name="clock"/>, so a writer -- the store, a sink that ships rows in
    /// bulk -- never sits on its last few samples waiting for more.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What it took is never lost: when the stream ends, faults or is cancelled, the chunk it holds goes first, and the
    /// fault or the cancellation after it -- a service that stops still writes its last minute. The interval is a
    /// <see cref="PeriodicTimer"/> raced against the stream's next sample, and the pending move is kept across ticks rather
    /// than restarted, because an async enumerator allows one move in flight and a sample half-read must not be dropped.
    /// </para>
    /// <para>
    /// The minimal adapter the BCL lacks (CONVENTIONS §0a): .NET 10's async <c>Chunk</c> cuts by count alone, and Rx's
    /// <c>Buffer(TimeSpan, int)</c> is a second stream model the library does not take. Unlike <see cref="Windows"/>, which
    /// cuts by the samples' own clock so a replay summarises as the live stream did, this cuts by the clock a writer runs
    /// on: it is for I/O, not for analysis.
    /// </para>
    /// </remarks>
    /// <param name="samples">The stream.</param>
    /// <param name="size">How many samples a chunk holds at most.</param>
    /// <param name="interval">How long a quiet stream holds what it has before handing it over.</param>
    /// <param name="clock">The clock the interval runs on; the system clock when <see langword="null"/>.</param>
    public static IAsyncEnumerable<SnmpVariableSample[]> Chunk(this IAsyncEnumerable<SnmpVariableSample> samples, int size, TimeSpan interval, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        return ChunkAsync(samples, size, interval, clock ?? TimeProvider.System);
    }

    private static async IAsyncEnumerable<SnmpVariableSample[]> ChunkAsync(
        IAsyncEnumerable<SnmpVariableSample> samples,
        int size,
        TimeSpan interval,
        TimeProvider clock,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var held = new List<SnmpVariableSample>(Math.Min(size, 1024));
        // The source is read on a token of this operator's own, so a reader that leaves early stops the move in flight
        // rather than waiting for a sample that may never come.
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var timer = new PeriodicTimer(interval, clock);
        IAsyncEnumerator<SnmpVariableSample> source = samples.GetAsyncEnumerator(reading.Token);
        Task<bool>? moving = null, ticking = null;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? ended = null;
        try
        {
            while (true)
            {
                SnmpVariableSample[]? ready = null;
#pragma warning disable CA1031 // what ended the stream is captured and thrown again once the held chunk has gone
                try
                {
                    moving ??= source.MoveNextAsync().AsTask();
                    ticking ??= timer.WaitForNextTickAsync(reading.Token).AsTask();
                    if (await Task.WhenAny(moving, ticking).ConfigureAwait(false) == ticking && !moving.IsCompleted)
                    {
                        Task<bool> tick = ticking;
                        ticking = null;
                        await tick.ConfigureAwait(false);                                    // a cancelled wait throws
                        if (held.Count > 0) ready = [.. held];
                    }
                    else
                    {
                        bool more = await moving.ConfigureAwait(false);
                        moving = null;
                        if (!more) break;
                        held.Add(source.Current);
                        if (held.Count >= size) ready = [.. held];
                    }
                }
                catch (Exception stopped)
                {
                    ended = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(stopped);
                    break;
                }
#pragma warning restore CA1031

                if (ready is null) continue;
                held.Clear();
                yield return ready;
            }

            if (held.Count > 0) yield return [.. held];                                      // what was taken goes first...
            ended?.Throw();                                                                  // ...and what ended it after
        }
        finally
        {
            await reading.CancelAsync().ConfigureAwait(false);
            if (moving is { IsCompleted: false })
            {
                try { await moving.ConfigureAwait(false); }
                catch (OperationCanceledException) { /* the move the leaving ended */ }
            }

            await source.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The stream at the pace its samples happened: between two samples, wait their <see cref="SnmpVariableSample.At"/>
    /// difference on <paramref name="clock"/>. A replay a live consumer — a dashboard, a served twin, a model
    /// warming up — cannot tell from the day it happened. Unpaced is the default everywhere else, because
    /// analysis wants history as fast as the store answers.
    /// </summary>
    /// <remarks>
    /// The one delay in the core, and why it is one: a <see cref="PeriodicTimer"/> cannot express a different
    /// wait each time. It runs on an injected clock, so a test replays a day in a fake second.
    /// </remarks>
    /// <param name="samples">The stream, in the order it happened.</param>
    /// <param name="clock">The clock to wait on; the system clock when <see langword="null"/>.</param>
    public static IAsyncEnumerable<SnmpVariableSample> Paced(this IAsyncEnumerable<SnmpVariableSample> samples, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return PacedAsync(samples, clock ?? TimeProvider.System);
    }

    private static async IAsyncEnumerable<SnmpVariableSample> PacedAsync(
        IAsyncEnumerable<SnmpVariableSample> samples, TimeProvider clock, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        DateTimeOffset? previous = null;
        await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (previous is { } before && sample.At > before)
                await Task.Delay(sample.At - before, clock, cancellationToken).ConfigureAwait(false);
            previous = sample.At;
            yield return sample;
        }
    }
}
