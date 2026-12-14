// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Store.Tests;

/// <summary>
/// <b>A sample is written when the batch fills or when the flush interval passes, whichever is first.</b> A slow
/// plane — one sample a minute — with a batch of a hundred kept a hundred minutes of history in memory, lost on
/// any crash; and the sink's documented <c>Settings: { BatchSize }</c> was read by nobody.
/// </summary>
public sealed class FlushTests : IAsyncLifetime
{
    private Microsoft.Data.Sqlite.SqliteConnection _connection = null!;
    private IDbContextFactory<FathomStoreDbContext> _databases = null!;

    public async ValueTask InitializeAsync()
    {
        _connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _databases = new Factory(_connection);
        await new FathomSampleStore(_databases).EnsureCreatedAsync();
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private sealed class Factory(Microsoft.Data.Sqlite.SqliteConnection connection) : IDbContextFactory<FathomStoreDbContext>
    {
        public FathomStoreDbContext CreateDbContext() => new(new DbContextOptionsBuilder<FathomStoreDbContext>().UseSqlite(connection).Options);
    }

    private static SnmpVariableSample Sample(int i)
        => new(Oid.Parse($"1.3.6.1.2.1.1.5.{i}"), SnmpValue.Integer(i), DateTimeOffset.UnixEpoch.AddMinutes(i)) { Target = "core-1" };

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    [Fact]
    public void The_flush_interval_has_a_default_that_keeps_a_slow_plane_s_samples_minutes_not_hours()
        => Assert.Equal(TimeSpan.FromSeconds(10), new FathomStoreOptions().FlushInterval);

    [Fact]
    public async Task A_partial_batch_is_written_when_the_flush_interval_passes()
    {
        var clock = new FakeTimeProvider();
        var store = new FathomSampleStore(_databases, new FathomStoreOptions { BatchSize = 100, FlushInterval = TimeSpan.FromSeconds(10) }, clock);
        Channel<SnmpVariableSample> plane = Channel.CreateUnbounded<SnmpVariableSample>();
        using var stop = new CancellationTokenSource();
        Task keeping = store.WriteAsync(plane.Reader.ReadAllAsync(), stop.Token);

        await plane.Writer.WriteAsync(Sample(1));
        await plane.Writer.WriteAsync(Sample(2));
        await Task.Delay(100);
        Assert.Equal(0, store.Written);                                   // a partial batch, before the interval

        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(await Until(() => store.Written == 2), $"written: {store.Written}");
        await stop.CancelAsync();
        await keeping;
    }

    [Fact]
    public async Task The_store_sink_honours_Settings_BatchSize()
    {
        var clock = new FakeTimeProvider();
        var store = new FathomSampleStore(_databases, new FathomStoreOptions { BatchSize = 100, FlushInterval = TimeSpan.FromHours(1) }, clock);
        var sink = new FathomStoreSink("history", new FathomSinkOptions { Kind = "store", Settings = { ["BatchSize"] = "2" } }, store);
        Channel<SnmpVariableSample> plane = Channel.CreateUnbounded<SnmpVariableSample>();
        using var stop = new CancellationTokenSource();
        Task keeping = sink.RunAsync(plane.Reader.ReadAllAsync(), stop.Token);

        await plane.Writer.WriteAsync(Sample(1));
        await plane.Writer.WriteAsync(Sample(2));

        Assert.True(await Until(() => store.Written == 2), $"written: {store.Written}");
        await stop.CancelAsync();
        await keeping;
    }

    [Fact]
    public async Task The_store_sink_honours_Settings_FlushInterval()
    {
        var clock = new FakeTimeProvider();
        var store = new FathomSampleStore(_databases, new FathomStoreOptions { BatchSize = 100, FlushInterval = TimeSpan.FromHours(1) }, clock);
        var sink = new FathomStoreSink("history", new FathomSinkOptions { Kind = "store", Settings = { ["FlushInterval"] = "2s" } }, store);
        Channel<SnmpVariableSample> plane = Channel.CreateUnbounded<SnmpVariableSample>();
        using var stop = new CancellationTokenSource();
        Task keeping = sink.RunAsync(plane.Reader.ReadAllAsync(), stop.Token);

        await plane.Writer.WriteAsync(Sample(1));

        // The clock moves an interval at a time until the sample is written, rather than once after a sleep that
        // bets the sink has already taken the sample in.
        Assert.True(await Eventually.AdvanceUntilAsync(clock, TimeSpan.FromSeconds(2), () => store.Written == 1), $"written: {store.Written}");
        await stop.CancelAsync();
        await keeping;
    }

    [Theory]
    [InlineData("BatchSize", "0")]
    [InlineData("BatchSize", "many")]
    [InlineData("FlushInterval", "soon")]
    public void A_setting_the_sink_cannot_use_is_refused_naming_it(string key, string value)
    {
        var store = new FathomSampleStore(_databases);

        ArgumentException refused = Assert.Throws<ArgumentException>(
            () => new FathomStoreSink("history", new FathomSinkOptions { Kind = "store", Settings = { [key] = value } }, store));

        Assert.Contains($"Sinks:history:Settings:{key}", refused.Message, StringComparison.Ordinal);
    }
}
