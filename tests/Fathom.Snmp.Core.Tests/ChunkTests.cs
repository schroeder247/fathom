// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Chunks by count, or by time, whichever comes first.</b> The BCL's <c>Chunk</c> cuts a stream by count alone, so a
/// quiet stream held its last few samples until more arrived; a writer -- the store, a sink that ships rows in bulk --
/// needs them out within an interval too, and never loses what it took to a cancellation. It was a private loop in the
/// store; now it is the samples' own operator (docs/SERVER-DESIGN.md §14, phase 0a).
/// </summary>
public sealed class ChunkTests
{
    private static SnmpVariableSample Sample(int i) => new(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks((uint)i), DateTimeOffset.UnixEpoch.AddSeconds(i));

    private static long[] Values(SnmpVariableSample[] chunk) => [.. chunk.Select(sample => sample.Value.AsInt64())];

    [Fact]
    public async Task A_full_chunk_goes_at_once_and_the_rest_when_the_stream_ends()
    {
        SnmpVariableSample[] samples = [.. Enumerable.Range(1, 5).Select(Sample)];

        List<SnmpVariableSample[]> chunks = await samples.ToAsyncEnumerable().Chunk(2, TimeSpan.FromHours(1), new FakeTimeProvider()).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([2, 2, 1], chunks.Select(chunk => chunk.Length));
        Assert.Equal(samples, chunks.SelectMany(chunk => chunk));
    }

    /// <summary>A quiet stream hands over what it holds when the interval passes, and the sample in flight across the tick is not lost.</summary>
    [Fact]
    public async Task A_quiet_stream_hands_over_what_it_holds_when_the_interval_passes()
    {
        var clock = new FakeTimeProvider();
        var more = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<SnmpVariableSample> Quiet()
        {
            yield return Sample(1);
            await more.Task;                                                                       // the stream goes quiet
            yield return Sample(2);
        }

        await using IAsyncEnumerator<SnmpVariableSample[]> chunks = Quiet().Chunk(100, TimeSpan.FromSeconds(10), clock).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Task<bool> first = chunks.MoveNextAsync().AsTask();

        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(10), () => first.IsCompleted), "the interval handed over what the quiet stream held");
        Assert.True(await first);
        Assert.Equal([1L], Values(chunks.Current));

        more.SetResult();
        Assert.True(await chunks.MoveNextAsync());
        Assert.Equal([2L], Values(chunks.Current));
        Assert.False(await chunks.MoveNextAsync());
    }

    /// <summary>Cancelled, it hands over what it took, then ends as cancelled -- a writer that stops loses nothing it had.</summary>
    [Fact]
    public async Task Cancelled_it_hands_over_what_it_holds_and_then_ends_as_cancelled()
    {
        using var stop = new CancellationTokenSource();
        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<SnmpVariableSample> Forever([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return Sample(1);
            yield return Sample(2);
            taken.SetResult();                                                                     // asked for a third: both are held
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield return Sample(3);
        }

        await using IAsyncEnumerator<SnmpVariableSample[]> chunks = Forever().Chunk(100, TimeSpan.FromHours(1), new FakeTimeProvider()).GetAsyncEnumerator(stop.Token);
        Task<bool> next = chunks.MoveNextAsync().AsTask();
        await taken.Task;
        await stop.CancelAsync();

        Assert.True(await next.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken));
        Assert.Equal([1L, 2L], Values(chunks.Current));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await chunks.MoveNextAsync());
    }

    [Fact]
    public void A_chunk_of_nothing_or_an_interval_of_no_time_is_refused_where_it_is_written()
    {
        IAsyncEnumerable<SnmpVariableSample> none = AsyncEnumerable.Empty<SnmpVariableSample>();

        Assert.Throws<ArgumentOutOfRangeException>(() => none.Chunk(0, TimeSpan.FromSeconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => none.Chunk(1, TimeSpan.Zero));
    }
}
