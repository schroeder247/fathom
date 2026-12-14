// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.EntityFrameworkCore;

namespace Fathom;

/// <summary>
/// One sample, as a row.
/// </summary>
/// <remarks>
/// <b>Mapped, not blobbed.</b> A serialized payload in a single column makes history storable and useless:
/// "what was ifInOctets on core-1 last Tuesday" becomes a full scan and a deserialize per row instead of an
/// index seek. The SMI type is kept alongside the value so a reading round-trips as what it was, rather than
/// as whatever a string parsed back into.
/// </remarks>
public sealed class SampleRecord
{
    /// <summary>The row's identity.</summary>
    public long Id { get; set; }

    /// <summary>Which device reported it.</summary>
    public string? Target { get; set; }

    /// <summary>The environment it belongs to, as the root stamped it.</summary>
    public string? Environment { get; set; }

    /// <summary>Which scope it was under.</summary>
    public string? Scope { get; set; }

    /// <summary>The object's OID, dotted.</summary>
    public string Oid { get; set; } = string.Empty;

    /// <summary>The SMI type the value came back as.</summary>
    public SmiType Type { get; set; }

    /// <summary>A numeric value's number.</summary>
    public long Number { get; set; }

    /// <summary>A string or opaque value's bytes.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819:Properties should not return arrays",
        Justification = "an EF Core entity: byte[] is the provider-native blob mapping, and a ReadOnlyMemory<byte> here would need a value converter that copies every row on the way in and out")]
    public byte[]? Bytes { get; set; }

    /// <summary>When it was read, by the clock of the node that polled.</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>The row a sample makes.</summary>
    /// <param name="sample">What was read.</param>
    public static SampleRecord From(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);

        SnmpValue value = sample.Value;
        (long number, byte[]? payload) = value;

        return new SampleRecord
        {
            Target = sample.Target,
            Scope = sample.Scope,
            Environment = sample.Environment,
            Oid = sample.Object.Oid.ToString(),
            Type = value.Type,
            Number = number,
            Bytes = payload,
            At = sample.At,
        };
    }

    /// <summary>This row as a sample again.</summary>
    public SnmpVariableSample ToSample() => new(
        Snmp.Oid.Parse(Oid),
        SnmpValue.FromParts(Type, Number, Bytes),
        At)
    {
        Target = Target,
        Scope = Scope,
        Environment = Environment,
    };
}

/// <summary>The tables Fathom keeps. The store owns its schema; there are no migrations to run.</summary>
public class FathomStoreDbContext : DbContext
{
    /// <summary>Create the context.</summary>
    /// <param name="options">How to reach the database.</param>
    public FathomStoreDbContext(DbContextOptions<FathomStoreDbContext> options) : base(options) { }

    /// <summary>The samples kept.</summary>
    public DbSet<SampleRecord> Samples => Set<SampleRecord>();

    /// <inheritdoc/>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<SampleRecord>(sample =>
        {
            sample.ToTable("snmp_samples");
            sample.HasKey(row => row.Id);

            // The question history is actually asked: this object, on this device, over this window. An
            // index in that order answers it with a seek; without one it is a scan of everything ever kept.
            sample.HasIndex(row => new { row.Target, row.Oid, row.At });
            sample.Property(row => row.Oid).IsRequired();

            // Stored as UTC ticks, not as a DateTimeOffset. SQLite cannot compare or ORDER BY that type at
            // all -- "this object over this window" fails to translate against it -- and providers that can
            // do not agree on how they store it. A long sorts and compares identically everywhere, and the
            // offset is not information a reading needs: an instant is an instant.
            sample.Property(row => row.At).HasConversion(
                at => at.UtcTicks,
                ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
        });
    }
}
