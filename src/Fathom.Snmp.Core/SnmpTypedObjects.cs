// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Reading the objects the build knows, as the types it made of them.</b> The same verbs every tier has —
/// get, walk, observe — taking a <see cref="MibScalar{T}"/>, a <see cref="MibGroup{TGroup}"/>, a
/// <see cref="MibTable{TRow}"/> or a <see cref="MibColumn{TRow, T}"/>, and answering in the CLR type the
/// handle carries, a group record, a list of rows. Extensions, because <see cref="ISnmpQueryable"/> is every tier and a typed
/// read is a convenience over the one verb they all have.
/// </summary>
public static class SnmpTypedObjects
{
    /// <summary>Read a scalar, as the type its definition carries.</summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="source">What to read — a channel, a target, a scope.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T> GetAsync<T>(this ISnmpQueryable source, MibScalar<T> scalar, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return source.GetAsync(scalar.Instance, cancellationToken);
    }

    /// <summary>Read a scalar if the device has it; <see langword="null"/> when it does not.</summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T?> GetOrDefaultAsync<T>(this ISnmpQueryable source, MibScalar<T> scalar, CancellationToken cancellationToken = default) where T : struct
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return source.GetOrDefaultAsync(scalar.Instance, cancellationToken);
    }

    /// <summary>Read one cell of a table, as the type its column carries.</summary>
    /// <typeparam name="TRow">The table's row type.</typeparam>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T> GetAsync<TRow, T>(this ISnmpQueryable source, MibColumn<TRow, T> column, Oid index, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(column);
        return source.GetAsync(column.Instance(index), cancellationToken);
    }

    /// <summary>Read a group of scalars with one GET, as the record the build made of them.</summary>
    /// <typeparam name="TGroup">The group record.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="group">The group.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<TGroup> GetAsync<TGroup>(this ISnmpQueryable source, MibGroup<TGroup> group, CancellationToken cancellationToken = default)
        where TGroup : IMibGroup<TGroup>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(group);
        List<SnmpVariableSample> samples = await source.GetAsync(TGroup.Objects, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure(samples, nameof(GetAsync));
        return TGroup.Bind(SnmpVariableSet.From(samples));
    }

    /// <summary>
    /// <b>Walk a table and key its rows by their typed INDEX</b>: <c>(await device.GetAsync(IfMib.IfTable))[3].IfDescr</c>.
    /// The same collection a module snapshot's table is, in index order.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="TKey">The INDEX, typed as the table's definition declares it.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<IReadOnlyDictionary<TKey, TRow>> GetAsync<TRow, [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] TKey>(this ISnmpQueryable source, MibTable<TRow, TKey> table, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(table);
        List<SnmpVariableSample> samples = await source.WalkAsync(table, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure(samples, nameof(GetAsync));
        return Keyed(table, samples);
    }

    /// <summary>A walk shaped into typed rows keyed by their INDEX, in index order — what a keyed table's read answers.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="TKey">The INDEX, typed.</typeparam>
    /// <param name="table">The table.</param>
    /// <param name="walk">What the agent returned.</param>
    public static IReadOnlyDictionary<TKey, TRow> Keyed<TRow, [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] TKey>(MibTable<TRow, TKey> table, IEnumerable<SnmpVariableSample> walk)
        where TRow : IMibRow<TRow>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(walk);
        return MibTableRows<TKey, TRow>.From(walk);
    }

    /// <summary>Walk a table whose INDEX cannot key a dictionary, and bind every row, in index order.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<IReadOnlyList<TRow>> GetAsync<TRow>(this ISnmpQueryable source, MibTable<TRow> table, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(table);
        List<SnmpVariableSample> samples = await source.WalkAsync(table, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure(samples, nameof(GetAsync));
        return Shape(table, samples);
    }

    /// <summary>
    /// Read one row by the INDEX values that name it: <c>device.GetAsync(IfMib.IfEntry.Key(ifIndex: 3))</c>. The
    /// key knows its table and was built from the MIB's INDEX clause, so no arc is written by hand.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpProtocolException">The device has no such row.</exception>
    public static ValueTask<TRow> GetAsync<TRow>(this ISnmpQueryable source, MibRowKey<TRow> key, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => source.GetAsync(TRow.Definition, key.Index, cancellationToken);

    /// <summary>
    /// Read one cell: <paramref name="column"/> at the row <paramref name="key"/> names —
    /// <c>device.GetAsync(IfMib.IfDescr, IfMib.IfEntry.Key(ifIndex: 3))</c>. A column of another table does not
    /// take this key: the row type is the same type parameter on both.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T> GetAsync<TRow, T>(this ISnmpQueryable source, MibColumn<TRow, T> column, MibRowKey<TRow> key, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => source.GetAsync(column, key.Index, cancellationToken);

    /// <summary>Read one row of a table by its INDEX, with one GET of every column.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="table">The table.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpProtocolException">The device has no such row: every column answered an exception.</exception>
    public static async ValueTask<TRow> GetAsync<TRow>(this ISnmpQueryable source, MibTable<TRow> table, Oid index, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(table);
        SnmpObjectReference[] cells = [.. TRow.Columns.Select(column => new SnmpObjectReference($"{column.Name}.{index}", column.Oid.Concat(index)))];
        List<SnmpVariableSample> samples = await source.GetAsync(cells, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure(samples, nameof(GetAsync));
        if (samples.All(sample => sample.Value.IsException))
            throw new SnmpProtocolException($"{table.Name} has no row indexed {index}: every column answered {samples.FirstOrDefault()?.Value.Type.ToString() ?? "nothing"}");
        return Shape(table, samples).Single();
    }

    /// <summary>
    /// The rows in a stream of samples — a walk, a poll, the plane — each bound to <typeparamref name="TRow"/>.
    /// Cells are gathered per device and INDEX; a row is yielded when a later sample of one of its cells
    /// arrives (the next tick reached it), or when the stream ends.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="samples">The stream.</param>
    /// <param name="table">The table to shape.</param>
    /// <param name="cancellationToken">Stops the enumeration.</param>
    public static async IAsyncEnumerable<SnmpRowSample<TRow>> RowsAsync<TRow>(
        this IAsyncEnumerable<SnmpVariableSample> samples,
        MibTable<TRow> table,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(table);
        Dictionary<Oid, string> names = Names<TRow>();
        var open = new Dictionary<(string? Environment, string? Scope, string? Target, Oid Index), Gathering>();

        await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!sample.Object.Oid.StartsWith(table.Entry) || sample.Object.Oid.Length <= table.Entry.Length + 1) continue;
            Oid column = table.Entry.Append(sample.Object.Oid[table.Entry.Length]);
            Oid index = sample.Object.Oid.Suffix(column);
            string name = names.TryGetValue(column, out string? known) ? known : column[^1].ToString(System.Globalization.CultureInfo.InvariantCulture);
            (string? Environment, string? Scope, string? Target, Oid Index) key = (sample.Environment, sample.Scope, sample.Target, index);

            if (open.TryGetValue(key, out Gathering? row) && row.Cells.ContainsKey(name))
            {
                yield return row.Bind<TRow>(table, key.Index);
                open.Remove(key);
                row = null;
            }

            if (row is null)
            {
                row = new Gathering(sample.At, sample.Environment, sample.Scope, sample.Target);
                open[key] = row;
            }

            row.Cells[name] = sample.Value;
            if (sample.At > row.At) row.At = sample.At;
        }

        foreach (((_, _, _, Oid index), Gathering row) in open)
            yield return row.Bind<TRow>(table, index);
    }

    /// <summary>A walk shaped into typed rows, by the columns the row type declares, in index order — no corpus needed.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="table">The table.</param>
    /// <param name="walk">What the agent returned.</param>
    public static IReadOnlyList<TRow> Shape<TRow>(MibTable<TRow> table, IEnumerable<SnmpVariableSample> walk) where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(walk);
        Dictionary<Oid, string> names = Names<TRow>();
        var rows = new Dictionary<Oid, Dictionary<string, SnmpValue>>();
        var order = new List<Oid>();
        foreach (SnmpVariableSample sample in walk)
        {
            if (sample.Value.IsException) continue;
            if (!sample.Object.Oid.StartsWith(table.Entry) || sample.Object.Oid.Length <= table.Entry.Length + 1) continue;
            Oid column = table.Entry.Append(sample.Object.Oid[table.Entry.Length]);
            Oid index = sample.Object.Oid.Suffix(column);
            string name = names.TryGetValue(column, out string? known) ? known : column[^1].ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!rows.TryGetValue(index, out Dictionary<string, SnmpValue>? cells))
            {
                rows[index] = cells = new Dictionary<string, SnmpValue>(StringComparer.Ordinal);
                order.Add(index);
            }

            cells[name] = sample.Value;
        }

        // Index order (RFC 2578 §7.7 encodes the INDEX so that OID order is index order), whatever order the cells arrived in.
        order.Sort();
        return [.. order.Select(index => TRow.Bind(new SnmpRow(table.Name, index, rows[index])))];
    }

    private static Dictionary<Oid, string> Names<TRow>() where TRow : IMibRow<TRow>
    {
        var names = new Dictionary<Oid, string>();
        foreach (SnmpObjectReference column in TRow.Columns) names[column.Oid] = column.Name;
        return names;
    }

    private sealed class Gathering(DateTimeOffset at, string? environment, string? scope, string? target)
    {
        public Dictionary<string, SnmpValue> Cells { get; } = new(StringComparer.Ordinal);
        public DateTimeOffset At { get; set; } = at;

        public SnmpRowSample<TRow> Bind<TRow>(MibTable<TRow> table, Oid index) where TRow : IMibRow<TRow>
            => new(TRow.Bind(new SnmpRow(table.Name, index, Cells)), At) { Environment = environment, Scope = scope, Target = target };
    }
}

/// <summary>One row as a stream yielded it: bound, timed, and stamped with where it came from.</summary>
/// <typeparam name="TRow">The row type.</typeparam>
/// <param name="Row">The row.</param>
/// <param name="At">When its last cell was read.</param>
public sealed record SnmpRowSample<TRow>(TRow Row, DateTimeOffset At) where TRow : IMibRow<TRow>
{
    /// <summary>The target that produced it.</summary>
    public string? Target { get; init; }

    /// <summary>The scope it belongs to.</summary>
    public string? Scope { get; init; }

    /// <summary>The environment it belongs to.</summary>
    public string? Environment { get; init; }
}

/// <summary>
/// <b>Read one object if it is there, when its type is a reference type</b>: <c>string? name = await channel.GetOrDefaultAsync(SnmpV2Mib.SysName)</c>.
/// The same verb <see cref="SnmpTypedReads.GetOrDefaultAsync{T}"/> is for value types, in a class of its own because
/// two methods that differ only by <c>where T : struct</c> and <c>where T : class</c> cannot share one; the compiler
/// picks by the object's type, so a caller writes one verb for both.
/// </summary>
public static class SnmpTypedReferenceReads
{
    /// <summary>Read one object if it is there; <see langword="null"/> when the agent has no such object or instance.</summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="source">What to read: one device.</param>
    /// <param name="oid">The instance to read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="Fathom.Snmp.SnmpException">The device did not answer or refused: absence is the only thing this verb forgives.</exception>
    public static async ValueTask<T?> GetOrDefaultAsync<T>(this ISnmpQueryable source, Fathom.Snmp.Oid<T> oid, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);

        List<SnmpVariableSample> samples = await source.GetAsync([new SnmpObjectReference(oid.ToString(), oid.ToOid())], cancellationToken)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure(samples, nameof(GetOrDefaultAsync));

        return samples is [var sample, ..] && !sample.Value.IsException ? sample.Value.As<T>() : null;
    }

    /// <summary>Read a scalar if the device has it; <see langword="null"/> when it does not.</summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="source">What to read: one device.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T?> GetOrDefaultAsync<T>(this ISnmpQueryable source, MibScalar<T> scalar, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return source.GetOrDefaultAsync(scalar.Instance, cancellationToken);
    }
}
