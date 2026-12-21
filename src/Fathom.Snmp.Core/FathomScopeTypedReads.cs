// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The typed reads, across a scope: one typed answer per target, by name.</b>
/// <c>await site.GetValueAsync(SnmpV2Mib.SysName)</c> is every target's name; <c>await site.TableAsync(IfMib.IfTable)</c>
/// every target's interfaces, as rows keyed by their typed INDEX.
/// </summary>
/// <remarks>
/// <para>
/// The scope overloads of the verbs a target answers with one value. A scope is many devices, so its answer
/// is a dictionary keyed by the target's name, in tree order — never one value folded from several devices.
/// It is read once: the scope's own merged read (every target at once), grouped by the target each sample
/// is stamped with on its way up.
/// </para>
/// <para>
/// <b>Absence is a missing key.</b> A target that does not implement the object, or has no such row, has no
/// entry, and <c>TryGetValue</c> says so — where a single target's read has to throw, because it must return
/// a value. A table is the exception that proves it: an empty table is an answer, so every target has one.
/// A target that does not answer at all, or answers with an error, is left out of the answer and the others are
/// read: one dark device does not cost the scope its reading. Ask a single target to have its failure thrown.
/// </para>
/// <para>
/// A target node is a scope of one, and the overloads on <see cref="IFathomTargetNode"/> keep its answer the
/// single value — <c>await core1.GetValueAsync(SnmpV2Mib.SysName)</c> is a string, not a dictionary of one.
/// </para>
/// </remarks>
public static class FathomScopeTypedReads
{
    // ── values ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One object from every target in the scope, as the type its OID carries; a target without it has no entry.</summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="scope">The scope: an environment, a site, the root.</param>
    /// <param name="oid">The instance to read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, T>> GetValueAsync<T>(this IFathomScope scope, Oid<T> oid, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return PerTargetAsync(
            scope,
            scope.GetAsync([new SnmpObjectReference(oid.ToString(), oid.ToOid())], cancellationToken),
            static samples => samples is [var sample, ..] && !sample.Value.IsException ? (true, sample.Value.As<T>()) : (false, default!));
    }

    /// <summary>One scalar from every target in the scope: <c>await site.GetValueAsync(SnmpV2Mib.SysName)</c>.</summary>
    /// <typeparam name="T">The scalar's type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="scalar">The scalar; its instance is read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, T>> GetValueAsync<T>(this IFathomScope scope, MibScalar<T> scalar, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return scope.GetValueAsync(scalar.Instance, cancellationToken);
    }

    /// <summary>One cell from every target in the scope: the column at the row <paramref name="index"/> names.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, T>> GetValueAsync<TRow, T>(this IFathomScope scope, MibColumn<TRow, T> column, Oid index, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(column);
        return scope.GetValueAsync(column.Instance(index), cancellationToken);
    }

    /// <summary>A group of scalars from every target in the scope, each as the record the build made of them.</summary>
    /// <typeparam name="TGroup">The group record.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="group">The group.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, TGroup>> GetValueAsync<TGroup>(this IFathomScope scope, MibGroup<TGroup> group, CancellationToken cancellationToken = default)
        where TGroup : IMibGroup<TGroup>
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(group);
        return PerTargetAsync(
            scope,
            scope.GetAsync(TGroup.Objects, cancellationToken),
            static samples => samples.Any(sample => !sample.Value.IsException) ? (true, TGroup.Bind(SnmpVariableSet.From(samples))) : (false, default!));
    }

    // ── tables ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A table from every target in the scope, each row bound to its type: <c>await site.TableAsync(IfMib.IfTable)</c>.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, IReadOnlyList<TRow>>> TableAsync<TRow>(this IFathomScope scope, MibTable<TRow> table, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(table);
        return PerTargetAsync(
            scope,
            scope.WalkAsync(table, cancellationToken),
            samples => (true, SnmpTypedObjects.Shape(table, samples)));
    }

    /// <summary>A keyed table from every target in the scope, each the rows by their typed INDEX: <c>(await site.TableAsync(IfMib.IfTable))["core-1"][3]</c>.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="TKey">The INDEX, typed.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, IReadOnlyDictionary<TKey, TRow>>> TableAsync<TRow, [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] TKey>(this IFathomScope scope, MibTable<TRow, TKey> table, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(table);
        return PerTargetAsync(
            scope,
            scope.WalkAsync(table, cancellationToken),
            samples => (true, SnmpTypedObjects.Keyed(table, samples)));
    }

    /// <summary>One row from every target in the scope, by INDEX; a target with no such row has no entry.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="table">The table.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, TRow>> RowAsync<TRow>(this IFathomScope scope, MibTable<TRow> table, Oid index, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(table);
        SnmpObjectReference[] cells = [.. TRow.Columns.Select(column => new SnmpObjectReference($"{column.Name}.{index}", column.Oid.Concat(index)))];
        return PerTargetAsync(
            scope,
            scope.GetAsync(cells, cancellationToken),
            samples => samples.Any(sample => !sample.Value.IsException) ? (true, SnmpTypedObjects.Shape(table, samples).Single()) : (false, default!));
    }

    /// <summary>One row from every target in the scope, by the INDEX values that name it; a target with no such row has no entry.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="key">The row, by its INDEX values: <c>IfMib.IfEntry.Key(ifIndex: 3)</c>.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, TRow>> RowAsync<TRow>(this IFathomScope scope, MibRowKey<TRow> key, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => scope.RowAsync(TRow.Definition, key.Index, cancellationToken);

    /// <summary>One cell from every target in the scope, at the row the key names.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, T>> GetValueAsync<TRow, T>(this IFathomScope scope, MibColumn<TRow, T> column, MibRowKey<TRow> key, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => scope.GetValueAsync(column, key.Index, cancellationToken);

    /// <summary>A table from every target in the scope, by name, shaped into rows by the MIB.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="table">The table's descriptor, e.g. <c>ifTable</c>.</param>
    /// <param name="mib">How the OIDs are named; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static ValueTask<IReadOnlyDictionary<string, SnmpTable>> TableAsync(this IFathomScope scope, string table, SnmpMib? mib = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        mib ??= scope.NamesWith();
        SnmpObjectReference root = SnmpTable.Definition(mib, table);
        return PerTargetAsync(scope, scope.WalkAsync(root, cancellationToken), samples => (true, SnmpTable.Shape(mib, table, samples)));
    }

    // ── a target is a scope of one, and keeps its single answer ─────────────────────────────────────

    /// <summary>One object from this target, as the type its OID carries.</summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="oid">The instance to read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T> GetValueAsync<T>(this IFathomTargetNode target, Oid<T> oid, CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).GetValueAsync(oid, cancellationToken);

    /// <summary>One scalar from this target.</summary>
    /// <typeparam name="T">The scalar's type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T> GetValueAsync<T>(this IFathomTargetNode target, MibScalar<T> scalar, CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).GetValueAsync(scalar, cancellationToken);

    /// <summary>One cell from this target.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T> GetValueAsync<TRow, T>(this IFathomTargetNode target, MibColumn<TRow, T> column, Oid index, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => ((ISnmpQueryable)target).GetValueAsync(column, index, cancellationToken);

    /// <summary>A group of scalars from this target, as its record.</summary>
    /// <typeparam name="TGroup">The group record.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="group">The group.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<TGroup> GetValueAsync<TGroup>(this IFathomTargetNode target, MibGroup<TGroup> group, CancellationToken cancellationToken = default)
        where TGroup : IMibGroup<TGroup>
        => ((ISnmpQueryable)target).GetValueAsync(group, cancellationToken);

    /// <summary>A table from this target, its rows bound to their type.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<IReadOnlyList<TRow>> TableAsync<TRow>(this IFathomTargetNode target, MibTable<TRow> table, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => ((ISnmpQueryable)target).TableAsync(table, cancellationToken);

    /// <summary>A keyed table from this target, its rows by their typed INDEX.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="TKey">The INDEX, typed.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<IReadOnlyDictionary<TKey, TRow>> TableAsync<TRow, [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] TKey>(this IFathomTargetNode target, MibTable<TRow, TKey> table, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        where TKey : notnull
        => ((ISnmpQueryable)target).TableAsync(table, cancellationToken);

    /// <summary>One row from this target, by INDEX.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="table">The table.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<TRow> RowAsync<TRow>(this IFathomTargetNode target, MibTable<TRow> table, Oid index, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => ((ISnmpQueryable)target).RowAsync(table, index, cancellationToken);

    /// <summary>One row from this target, by the INDEX values that name it.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<TRow> RowAsync<TRow>(this IFathomTargetNode target, MibRowKey<TRow> key, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => ((ISnmpQueryable)target).RowAsync(key, cancellationToken);

    /// <summary>One cell from this target, at the row the key names.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<T> GetValueAsync<TRow, T>(this IFathomTargetNode target, MibColumn<TRow, T> column, MibRowKey<TRow> key, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => ((ISnmpQueryable)target).GetValueAsync(column, key, cancellationToken);

    /// <summary>A table from this target, by name.</summary>
    /// <param name="target">The target.</param>
    /// <param name="table">The table's descriptor.</param>
    /// <param name="mib">How the OIDs are named; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<SnmpTable> TableAsync(this IFathomTargetNode target, string table, SnmpMib? mib = null, CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).TableAsync(table, mib, cancellationToken);

    // ── the one fold ───────────────────────────────────────────────────────────────────────────────

    // The scope's one merged read, grouped by the target stamp, folded per target in tree order. A fold that
    // says (false, _) leaves the target out: that is how absence is said in a dictionary -- and a target whose read
    // failed is left out the same way, never folded: its failure's NULL is not a value (PHILOSOPHY-APPLIED §7.3). Its
    // channel has said why (1002), and the scope's samples say it too.
    private static async ValueTask<IReadOnlyDictionary<string, T>> PerTargetAsync<T>(
        IFathomScope scope, IAsyncEnumerable<SnmpVariableSample> stream, Func<IReadOnlyList<SnmpVariableSample>, (bool Has, T Value)> fold)
    {
        // The stream carries its caller's token: the read was asked with it.
        List<SnmpVariableSample> samples = await stream.ToListAsync().ConfigureAwait(false);
        ILookup<string?, SnmpVariableSample> byTarget = samples.ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);

        var answers = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (IFathomTargetNode node in scope.Targets)
        {
            IReadOnlyList<SnmpVariableSample> answered = [.. byTarget[node.Target.Name]];
            if (answered.Any(sample => sample.Failure is not null)) continue;
            (bool has, T value) = fold(answered);
            if (has) answers[node.Target.Name] = value;
        }

        return answers;
    }

    /// <summary>
    /// Observe a table: every tick, its rows, each bound to <typeparamref name="TRow"/> and stamped with where
    /// it came from. A row is yielded when its walk has passed it — at the next tick for a live stream, at once
    /// when the stream ends.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="source">What to observe — a target, a scope, the root.</param>
    /// <param name="table">The table.</param>
    /// <param name="every">How often.</param>
    /// <param name="cancellationToken">Stops the observation.</param>
    public static IAsyncEnumerable<SnmpRowSample<TRow>> Observe<TRow>(this IFathomPollable source, MibTable<TRow> table, TimeSpan every, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(table);
        return ObservedRowsAsync(source, table, every, cancellationToken);
    }

    // The enumeration owns the monitor it starts: when the consumer stops (break, cancellation, the end), the
    // monitor is disposed and its polls stop with it. Returning `Observe(plan).RowsAsync(...)` directly dropped
    // the monitor, so the polls behind a finished enumeration ran until the process ended.
    private static async IAsyncEnumerable<SnmpRowSample<TRow>> ObservedRowsAsync<TRow>(
        IFathomPollable source, MibTable<TRow> table, TimeSpan every, [EnumeratorCancellation] CancellationToken cancellationToken)
        where TRow : IMibRow<TRow>
    {
        FathomMonitor monitor = source.Observe(new FathomPollPlan([table], every));
        await using (((IAsyncDisposable)monitor).ConfigureAwait(false))      // the monitor is a stream too, so name the half
        {
            await foreach (SnmpRowSample<TRow> row in monitor.RowsAsync(table, cancellationToken).ConfigureAwait(false))
                yield return row;
        }
    }
}
