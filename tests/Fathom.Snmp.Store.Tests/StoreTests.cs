// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Store.Tests;

/// <summary>
/// <b>The store is a pipeline stage, not a framework.</b> Its sink takes the stream's own interface, so a
/// monitor, a narrowed scope or a LINQ query over either is kept the same way — and what it keeps is
/// <i>mapped</i>, so the history answers SQL questions instead of being a wall of blobs.
/// </summary>
public sealed class StoreTests : IAsyncLifetime
{
    private Microsoft.Data.Sqlite.SqliteConnection _connection = null!;
    private IDbContextFactory<FathomStoreDbContext> _databases = null!;

    public async ValueTask InitializeAsync()
    {
        // Held open for the test's life: a SQLite in-memory database exists only while a connection to it
        // does, so closing one between contexts would drop the schema.
        _connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _databases = new Factory(_connection);

        await new FathomSampleStore(_databases).EnsureCreatedAsync();
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private sealed class Factory(Microsoft.Data.Sqlite.SqliteConnection connection)
        : IDbContextFactory<FathomStoreDbContext>
    {
        public FathomStoreDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<FathomStoreDbContext>().UseSqlite(connection).Options);
    }

    private static async IAsyncEnumerable<SnmpVariableSample> Stream(
        params SnmpVariableSample[] samples)
    {
        foreach (SnmpVariableSample sample in samples)
        {
            await Task.Yield();
            yield return sample;
        }
    }

    private static SnmpVariableSample Sample(string oid, SnmpValue value, string target = "core-1", int minute = 0)
        => new(Oid.Parse(oid), value, DateTimeOffset.UnixEpoch.AddMinutes(minute))
        {
            Target = target,
            Scope = "dc-a",
        };

    private FathomStoreDbContext Read() => _databases.CreateDbContext();

    /// <summary>
    /// A failure is not kept: the history is what the devices said, and a failure's NULL read back would claim a device
    /// said NULL (PHILOSOPHY-APPLIED §7.3). Availability is a fact of its own, for the server to keep.
    /// </summary>
    [Fact]
    public async Task A_failure_is_not_kept_as_history()
    {
        var store = new FathomSampleStore(_databases);
        await store.WriteAsync(Stream(
            Sample("1.3.6.1.2.1.1.5.0", SnmpValue.Integer(7)),
            SnmpVariableSample.FromFailure(Oid.Parse("1.3.6.1.2.1.1.5.0"), new SnmpUnreachableException("silent"), DateTimeOffset.UnixEpoch.AddMinutes(1)) with { Target = "core-1" }));

        List<SnmpVariableSample> kept = await store.ReadAsync(row => row.Target == "core-1").ToListAsync();

        Assert.Equal(SnmpValue.Integer(7), Assert.Single(kept).Value);
    }

    /// <summary>
    /// The read half: history comes back as the stream it was — oldest first, deserialized by the MIB, with
    /// its provenance — so a plane, a twin or a paced replay runs over it exactly as over the wire.
    /// </summary>
    [Fact]
    public async Task History_reads_back_in_order_as_the_deserialized_stream_it_was()
    {
        var store = new FathomSampleStore(_databases);
        await store.WriteAsync(Stream(
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(300), minute: 2) with { Environment = "lab" },
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(100), minute: 0) with { Environment = "lab" },
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(200), minute: 1) with { Environment = "lab" },
            Sample("1.3.6.1.2.1.1.5.0", SnmpValue.OctetString("edge-1"u8.ToArray()), target: "edge-1")));

        List<SnmpVariableSample> replay = await store.ReadAsync(row => row.Target == "core-1").ToListAsync();

        Assert.Equal([100u, 200u, 300u], replay.Select(s => s.Value.As<uint>()));
        Assert.All(replay, s => Assert.Equal(("ifInOctets.1", "lab", "dc-a", "core-1"), (s.Object.Name, s.Environment, s.Scope, s.Target)));
        Assert.NotNull(replay[0].Definition);
    }

    // ── keeping ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_sample_stream_is_kept_and_reads_back_as_samples()
    {
        var store = new FathomSampleStore(_databases, new FathomStoreOptions { BatchSize = 2 });

        await store.WriteAsync(Stream(
            Sample("1.3.6.1.2.1.1.5.0", SnmpValue.OctetString("core-1"u8.ToArray())),
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(500))));

        await using FathomStoreDbContext database = Read();
        List<SampleRecord> rows = await database.Samples.OrderBy(r => r.Oid).ToListAsync();

        Assert.Equal(2, rows.Count);
        Assert.Equal(2, store.Written);

        SnmpVariableSample back = rows[0].ToSample();
        Assert.Equal("core-1", back.Target);
        Assert.Equal("dc-a", back.Scope);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), back.Object.Oid);
    }

    /// <summary>
    /// The value comes back as what it <i>was</i>. A Counter32 written as text is no longer a counter, and a
    /// Gauge32 read back as an Int64 has lost the type that says how to graph it.
    /// </summary>
    [Theory]
    [InlineData(SmiType.Counter32)]
    [InlineData(SmiType.Counter64)]
    [InlineData(SmiType.Gauge32)]
    [InlineData(SmiType.TimeTicks)]
    [InlineData(SmiType.Integer)]
    [InlineData(SmiType.OctetString)]
    [InlineData(SmiType.ObjectIdentifier)]
    [InlineData(SmiType.IpAddress)]
    public async Task Every_smi_type_round_trips(SmiType type)
    {
        SnmpValue original = type switch
        {
            SmiType.Counter32 => SnmpValue.Counter32(4_000_000_000),
            SmiType.Counter64 => SnmpValue.Counter64(18_000_000_000_000_000_000),
            SmiType.Gauge32 => SnmpValue.Gauge32(42),
            SmiType.TimeTicks => SnmpValue.TimeTicks(99),
            SmiType.Integer => SnmpValue.Integer(-7),
            SmiType.OctetString => SnmpValue.OctetString("hello"u8.ToArray()),
            SmiType.ObjectIdentifier => SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.9999.1")),
            _ => SnmpValue.IpAddress([10, 0, 0, 1]),
        };

        await new FathomSampleStore(_databases).WriteAsync(Stream(Sample("1.3.6.1.2.1.1.1.0", original)));

        await using FathomStoreDbContext database = Read();
        SampleRecord row = await database.Samples.OrderByDescending(r => r.Id).FirstAsync();

        var back = (SnmpValue)row.ToSample().Value!;
        Assert.Equal(type, back.Type);
        Assert.Equal(original, back);
    }

    /// <summary>
    /// Mapped, not blobbed — so "what was this object on this device over this window" is a query the
    /// database answers, rather than a scan and a deserialize per row.
    /// </summary>
    [Fact]
    public async Task History_answers_sql_questions()
    {
        await new FathomSampleStore(_databases).WriteAsync(Stream(
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(500), minute: 0),
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(700), minute: 1),
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(900), "core-2", minute: 1),
            Sample("1.3.6.1.2.1.1.5.0", SnmpValue.OctetString("core-1"u8.ToArray()), minute: 1)));

        await using FathomStoreDbContext database = Read();

        long[] octets = await database.Samples
            .Where(row => row.Target == "core-1" && row.Oid == "1.3.6.1.2.1.2.2.1.10.1")
            .OrderBy(row => row.At)
            .Select(row => row.Number)
            .ToArrayAsync();

        Assert.Equal([500L, 700L], octets);
    }

    /// <summary>Every upstream narrowing composes, because the sink takes the stream's interface.</summary>
    [Fact]
    public async Task A_filtered_stream_is_kept_filtered()
    {
        await new FathomSampleStore(_databases).WriteAsync(
            Stream(
                Sample("1.3.6.1.2.1.1.5.0", SnmpValue.OctetString("core-1"u8.ToArray())),
                Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(500)))
            .Where(sample => sample.Object.Oid.StartsWith(Oid.Parse("1.3.6.1.2.1.2"))));

        await using FathomStoreDbContext database = Read();
        Assert.Equal("1.3.6.1.2.1.2.2.1.10.1", (await database.Samples.SingleAsync()).Oid);
    }

    // ── stopping ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A shutdown that discarded what it had already taken would lose the last minute of history every time
    /// a service restarted — which is exactly when somebody later wants to know what happened.
    /// </summary>
    [Fact]
    public async Task What_was_taken_is_kept_even_when_the_stream_is_cancelled()
    {
        using var stop = new CancellationTokenSource();
        var store = new FathomSampleStore(_databases, new FathomStoreOptions { BatchSize = 1000 });

        await store.WriteAsync(Forever(stop.Token), stop.Token);

        await using FathomStoreDbContext database = Read();
        Assert.True(await database.Samples.AnyAsync(), "the buffered rows were discarded on cancellation");

        async IAsyncEnumerable<SnmpVariableSample> Forever([EnumeratorCancellation] CancellationToken ct)
        {
            for (int i = 0; ; i++)
            {
                await Task.Yield();
                if (i == 5) await stop.CancelAsync();
                ct.ThrowIfCancellationRequested();
                yield return Sample("1.3.6.1.2.1.1.5.0", SnmpValue.Integer(i));
            }
        }
    }

    // ── retention ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>No rule means nothing is ever deleted. Losing history to a default is not recoverable.</summary>
    [Fact]
    public async Task Without_a_retention_rule_nothing_is_discarded()
    {
        await new FathomSampleStore(_databases).WriteAsync(Stream(
            Sample("1.3.6.1.2.1.1.5.0", SnmpValue.Integer(1), minute: -100_000)));

        await using FathomStoreDbContext database = Read();
        Assert.Equal(1, await database.Samples.CountAsync());
    }

    [Fact]
    public async Task Retention_sweeps_what_is_older_than_the_window()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddHours(10));
        var store = new FathomSampleStore(
            _databases,
            new FathomStoreOptions { BatchSize = 1, Retention = TimeSpan.FromHours(1) },
            clock);

        await store.WriteAsync(Stream(
            Sample("1.3.6.1.2.1.1.5.0", SnmpValue.Integer(1), minute: 0),        // long past the window
            Sample("1.3.6.1.2.1.1.5.0", SnmpValue.Integer(2), minute: 599)));    // inside it

        await using FathomStoreDbContext database = Read();
        SampleRecord kept = await database.Samples.SingleAsync();
        Assert.Equal(2, kept.Number);
    }
}
