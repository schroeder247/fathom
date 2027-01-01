// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Frozen;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// One row of a conceptual table: the index that identifies it, and its columns by name.
/// </summary>
/// <remarks>
/// The wire has no rows. It has a walk of leaves whose OIDs happen to share a prefix, and the shaping into
/// rows is the MIB doing the one job only it can do — saying which arc is the column and which arcs are the
/// index. A caller then says <c>row["ifDescr"]</c> instead of counting arcs and hoping the vendor numbered
/// them the way the RFC did.
/// </remarks>
public sealed class SnmpRow : IReadOnlyDictionary<string, SnmpValue>
{
    // Ordered, not frozen: a row's columns are in the order the agent sent them, and a frozen dictionary keeps no order
    // (a row of columns the MIB does not name came back 3, 4, 5, 6, 7, 1, 2). MibTableRows keeps the same for the same reason.
    private readonly OrderedDictionary<string, SnmpValue> _columns;

    internal SnmpRow(string table, Oid index, IEnumerable<KeyValuePair<string, SnmpValue>> columns)
    {
        Table = table;
        Index = index;
        _columns = new OrderedDictionary<string, SnmpValue>(columns, StringComparer.Ordinal);
    }

    /// <summary>Which table this row belongs to.</summary>
    public string Table { get; }

    /// <summary>
    /// The row's INDEX — the arcs after the column, which identify it among its siblings.
    /// </summary>
    /// <remarks>
    /// An OID rather than an int, because an index is not always one integer: an address table is keyed by
    /// an address, and a compound INDEX is several values concatenated. Keeping the arcs is the only shape
    /// that is true for all of them.
    /// </remarks>
    public Oid Index { get; }

    /// <summary>How many columns the row has: what the agent reported, and the INDEX objects it cannot (<see cref="SnmpTable.Shape"/>).</summary>
    public int Count => _columns.Count;

    /// <summary>The value of a column.</summary>
    /// <param name="column">The column's descriptor, e.g. <c>ifDescr</c>.</param>
    public SnmpValue this[string column] => _columns[column];

    /// <summary>The value of a column as <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">What to read it as.</typeparam>
    /// <param name="column">The column's descriptor.</param>
    /// <exception cref="SnmpNoSuchObjectException">The agent answered that the row holds no value in that column.</exception>
    public T Get<T>(string column)
    {
        SnmpValue value = _columns[column];
        return value.IsException ? throw new SnmpNoSuchObjectException($"{column} of row {Index}", instance: null, value.Type) : value.As<T>();
    }

    /// <inheritdoc/>
    public IEnumerable<string> Keys => _columns.Keys;

    /// <inheritdoc/>
    public IEnumerable<SnmpValue> Values => _columns.Values;

    /// <inheritdoc/>
    public bool ContainsKey(string key) => _columns.ContainsKey(key);

    /// <inheritdoc/>
    public bool TryGetValue(string key, out SnmpValue value) => _columns.TryGetValue(key, out value);

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, SnmpValue>> GetEnumerator() => _columns.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public override string ToString() => $"{Table}[{Index}] ({Count} column(s))";
}

/// <summary>
/// A conceptual table as the collection of rows it is: enumerable, indexed by position or by the index the
/// agent gave each row, and queried with LINQ like everything else.
/// </summary>
public sealed class SnmpTable : IReadOnlyList<SnmpRow>
{
    private readonly SnmpRow[] _rows;
    private readonly FrozenDictionary<Oid, SnmpRow> _byIndex;

    internal SnmpTable(string name, SnmpRow[] rows)
    {
        Name = name;
        _rows = rows;
        _byIndex = rows.ToFrozenDictionary(row => row.Index);
    }

    /// <summary>The table's descriptor, e.g. <c>ifTable</c>.</summary>
    public string Name { get; }

    /// <summary>How many rows the agent reported.</summary>
    public int Count => _rows.Length;

    /// <summary>The row at <paramref name="position"/>, in the order the walk returned them.</summary>
    /// <param name="position">The position.</param>
    public SnmpRow this[int position] => _rows[position];

    /// <summary>The row with a given INDEX.</summary>
    /// <param name="index">The row's index.</param>
    public SnmpRow this[Oid index] =>
        _byIndex.TryGetValue(index, out SnmpRow? row)
            ? row
            : throw new KeyNotFoundException($"'{Name}' has no row indexed {index}");

    /// <summary>The row with a given INDEX, written as text: <c>"3"</c>, or <c>"10.0.0.1"</c> for a table indexed by address.</summary>
    /// <param name="index">The row's index, as dotted text.</param>
    public SnmpRow this[string index] => this[Oid.Parse(index)];

    /// <summary>The row with a given INDEX written as text, if the agent reported one.</summary>
    /// <param name="index">The row's index, as dotted text.</param>
    /// <param name="row">What was found.</param>
    public bool TryGetRow(string index, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SnmpRow? row)
    {
        row = null;
        return Oid.TryParse(index, out Oid parsed) && TryGetRow(parsed, out row);
    }

    /// <summary>The row with a given INDEX, if the agent reported one.</summary>
    /// <param name="index">The row's index.</param>
    /// <param name="row">What was found.</param>
    public bool TryGetRow(Oid index, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SnmpRow? row) => _byIndex.TryGetValue(index, out row);

    /// <summary>These rows as <typeparamref name="TRow"/>.</summary>
    /// <typeparam name="TRow">A type that knows how to bind itself from a row.</typeparam>
    public IReadOnlyList<TRow> As<TRow>() where TRow : IMibRowBound<TRow> => [.. _rows.Select(TRow.Bind)];

    /// <inheritdoc/>
    public IEnumerator<SnmpRow> GetEnumerator() => ((IEnumerable<SnmpRow>)_rows).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({Count} row(s))";

    /// <summary>
    /// <b>The table <paramref name="table"/> names</b> — by descriptor (<c>ifTable</c>, <c>IF-MIB::ifTable</c>) or
    /// by OID (<c>1.3.6.1.2.1.2.2</c>), as <c>snmptable</c> takes either — refusing anything that is not one.
    /// </summary>
    /// <remarks>
    /// A scalar or a column walked as a table shaped nothing and came back as an empty table: a quiet success
    /// that reads like a device with nothing to say (L4). The MIB knows what the name is, so it is asked before
    /// a datagram goes out.
    /// </remarks>
    /// <param name="mib">Where it is defined.</param>
    /// <param name="table">The descriptor or OID.</param>
    /// <exception cref="SnmpUnknownObjectException">No loaded MIB defines it, or what it defines is not a table.</exception>
    public static MibNode Definition(SnmpMib mib, string table)
    {
        ArgumentNullException.ThrowIfNull(mib);
        ArgumentNullException.ThrowIfNull(table);
        MibNode? definition = Oid.TryParse(table, out Oid oid)
            ? mib.Find(oid) is { } found && found.Oid.Equals(oid) ? found : null
            : mib.Find(table);
        if (definition is null)
            throw new SnmpUnknownObjectException(table, $"no loaded MIB defines a table named '{table}'");
        if (definition.Kind is not MibNodeKind.Table)
            throw new SnmpUnknownObjectException(table,
                $"'{table}' is not a table: the MIB defines {definition.Name} as a {Kind(definition.Kind)}"
                + (definition.Kind is MibNodeKind.Scalar ? $"; read it as {definition.Name}.0" : string.Empty));
        return definition;
    }

    /// <summary>
    /// Whether an object is a conceptual table, or the row of one (<c>ifEntry</c>), and which: how a read that takes any object
    /// knows that a table was asked for.
    /// </summary>
    /// <param name="mib">Where it is defined.</param>
    /// <param name="asked">The object.</param>
    /// <param name="table">The table's definition.</param>
    /// <returns><see langword="false"/> for a scalar, a column, an instance, or a subtree that only holds tables.</returns>
    public static bool TryGetDefinition(SnmpMib mib, Oid asked, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MibNode? table)
    {
        ArgumentNullException.ThrowIfNull(mib);
        MibNode? found = Exactly(mib, asked);
        if (found?.Kind is MibNodeKind.Row) found = Exactly(mib, Above(asked));
        table = found?.Kind is MibNodeKind.Table ? found : null;
        return table is not null;
    }

    // The kind as the sentence says it ("a column"): RFC 2578's words, not the enum's casing.
    private static string Kind(MibNodeKind kind) => kind switch
    {
        MibNodeKind.Node => "node",
        MibNodeKind.Scalar => "scalar",
        MibNodeKind.Table => "table",
        MibNodeKind.Row => "row",
        MibNodeKind.Column => "column",
        MibNodeKind.Notification => "notification",
        _ => kind.ToString(),
    };

    /// <summary>
    /// The columns of a table by name: what to walk in place of the whole table when a few of them are the question. Each is a
    /// descriptor (<c>ifOperStatus</c>), or its number in the row as a vendor's document gives it (<c>8</c>).
    /// </summary>
    /// <remarks>
    /// A table that AUGMENTS another holds more columns of the same rows (RFC 2578 §7.8), so its columns are columns of this one
    /// too, by name: <c>ifName</c> and <c>ifAlias</c> of <c>ifXTable</c> beside <c>ifOperStatus</c> of <c>ifTable</c>.
    /// </remarks>
    /// <param name="mib">The corpus.</param>
    /// <param name="table">The table's descriptor or OID.</param>
    /// <param name="columns">The columns wanted.</param>
    /// <returns>The columns' definitions, in the order asked for, each once.</returns>
    /// <exception cref="SnmpUnknownObjectException">There is no such table, or it has no such column; the message lists the ones it has.</exception>
    public static IReadOnlyList<MibNode> Columns(SnmpMib mib, string table, IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(mib);
        ArgumentNullException.ThrowIfNull(columns);
        MibNode definition = Definition(mib, table);
        MibNode[] has = [.. Readable(mib, definition.Oid)];
        return [.. columns.Select(name =>
            has.FirstOrDefault(column => string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase)
                || (uint.TryParse(name, System.Globalization.CultureInfo.InvariantCulture, out uint number) && column.Oid[^1] == number))
            ?? Augmenting(mib, definition, name)
            ?? throw new SnmpUnknownObjectException(name, $"{definition.Name} has no column '{name}'; it has {string.Join(", ", has.Select(column => column.Name))}"))
            .Distinct()];
    }

    // The node at that very OID, where Find answers the nearest above an instance.
    private static MibNode? Exactly(SnmpMib mib, Oid oid) => mib.Find(oid) is { } found && found.Oid.Equals(oid) ? found : null;

    private static Oid Above(Oid oid) => Oid.Create([.. oid.Take(oid.Length - 1)]);

    private static IEnumerable<MibNode> Readable(SnmpMib mib, Oid table)
        => mib.Subtree(table).Where(node => node.Kind is MibNodeKind.Column && node.Access is not SmiAccess.NotAccessible);

    // The column of that name in a table whose rows are this one's: one that AUGMENTS it, the one it AUGMENTS, or another that
    // AUGMENTS the same.
    private static MibNode? Augmenting(SnmpMib mib, MibNode table, string name)
        => mib.Find(name) is { Kind: MibNodeKind.Column, Access: not SmiAccess.NotAccessible } column
            && Base(mib, Above(column.Oid)) is { } theirs
            && mib.Subtree(table.Oid).FirstOrDefault(node => node.Kind is MibNodeKind.Row) is { } row
            && Base(mib, row.Oid) == theirs ? column : null;

    // The row whose INDEX a row has: the one it AUGMENTS, else itself.
    private static string? Base(SnmpMib mib, Oid row)
        => Exactly(mib, row) is { Kind: MibNodeKind.Row } found ? found.Augments ?? found.Name : null;

    /// <summary>
    /// Shape a walk into rows. The MIB says where the entry is, which arc names the column and which arcs
    /// are the index; everything else is a group-by.
    /// </summary>
    /// <remarks>
    /// An INDEX object that is <c>not-accessible</c> is never answered as a column, because the row's OID already says it
    /// (RFC 2578 §7.7). It is read from there and comes first: a row of <c>dot1qTpFdbTable</c> has its
    /// <c>dot1qFdbId</c> and <c>dot1qTpFdbAddress</c>, not only the port the address was learned on.
    /// </remarks>
    /// <param name="mib">How the OIDs are named.</param>
    /// <param name="table">The table's descriptor.</param>
    /// <param name="walk">What the agent returned.</param>
    /// <param name="columns">The columns walked, when they were chosen (<see cref="Columns"/>): those of a table that shares this one's rows join them. Only the table's own are taken when not given.</param>
    public static SnmpTable Shape(SnmpMib mib, string table, IEnumerable<SnmpVariableSample> walk, IReadOnlyList<MibNode>? columns = null)
    {
        ArgumentNullException.ThrowIfNull(mib);
        ArgumentNullException.ThrowIfNull(walk);

        MibNode definition = Definition(mib, table);
        table = definition.Name;

        // The row is the Row-kind child, or table.1 by the SMI's own convention when a corpus did not
        // record the kind.
        MibNode? row = mib.Subtree(definition.Oid).FirstOrDefault(node => node.Kind is MibNodeKind.Row);
        Oid entry = row?.Oid ?? definition.Oid.Append(1);
        // A row that AUGMENTS another is indexed as that one is (§7.8). An index object no MIB here types ends what the
        // arcs can say, since where it stops is where the next begins; then the row keeps its index as arcs alone.
        MibNode? indexed = row is { Index.Count: 0, Augments: { } augmented } ? mib.Find(augmented) : row;
        MibNode?[] parts = [.. (indexed?.Index ?? []).Select(part => mib.Find(part.Name))];
        if (parts.Any(part => part?.Syntax is null)) parts = [];
        SmiType[] kinds = [.. parts.Select(part => part!.Syntax!.Value)];
        int[] fixedLengths = [.. parts.Select(part => part!.FixedLength)];
        bool implied = indexed?.Index is [.., { Implied: true }];

        // Each entry a cell may be beneath: this table's, and those of the chosen columns that belong to a table sharing its rows.
        Oid[] entries = [entry, .. (columns ?? []).Select(column => Above(column.Oid)).Where(other => !other.Equals(entry)).Distinct()];

        return new SnmpTable(
            table,
            [
                // GroupBy's contract -- first-appearance key order, in-order group elements -- is exactly
                // the invariant a table shape needs, so the rows come back in the order the walk found them
                // and the cells within a row in the order the agent sent them.
                .. walk
                    .Select(sample => sample.Object.Oid)
                    .Zip(walk.Select(sample => sample.Value))
                    .Select(cell => (cell.First, cell.Second, Entry: Array.Find(entries, within => cell.First.StartsWith(within) && cell.First.Length > within.Length)))
                    .Where(cell => cell.Entry.Length > 0)
                    .Select(cell =>
                    {
                        Oid column = cell.Entry.Append(cell.First[cell.Entry.Length]);
                        return (
                            Name: mib.Find(column) is { } named && named.Oid.Equals(column)
                                ? named.Name
                                : cell.First[cell.Entry.Length].ToString(System.Globalization.CultureInfo.InvariantCulture),
                            Index: cell.First.Suffix(column),
                            Value: cell.Second);
                    })
                    .GroupBy(cell => cell.Index)
                    .Select(cells =>
                    {
                        var held = new OrderedDictionary<string, SnmpValue>(StringComparer.Ordinal);      // the index, then the agent's order
                        foreach ((MibNode? part, SnmpValue? said) in parts.Zip(MibValues.SplitIndex(cells.Key, kinds, implied, fixedLengths)))
                            if (part is { Access: SmiAccess.NotAccessible } && said is { } value) held[part.Name] = value;

                        foreach ((string name, _, object? answered) in cells)
                            held[name] = answered as SnmpValue? ?? SnmpValue.From(answered, null);

                        return new SnmpRow(table, cells.Key, held);
                    }),
            ]);
    }
}

/// <summary>
/// A type that knows how to build itself from a table row, and which table it comes from.
/// </summary>
/// <remarks>
/// Static abstracts rather than an attribute or a registry: the binding is a fact about the type, so the
/// type states it, and a call site that names the type has already named the table. A generator emits these
/// from a MIB module; a hand-written one is four lines.
/// </remarks>
/// <typeparam name="TRow">The row type itself.</typeparam>
public interface IMibRowBound<out TRow>
{
    /// <summary>The table this row comes from.</summary>
    static abstract string Table { get; }

    /// <summary>Build one of these from a row.</summary>
    /// <param name="row">The row.</param>
    static abstract TRow Bind(SnmpRow row);
}

/// <summary>Reading a conceptual table off anything queryable.</summary>
public static class SnmpTables
{
    /// <summary>Walk a table and shape what comes back into rows.</summary>
    /// <param name="source">What to read — a channel, a branch, a target.</param>
    /// <param name="table">The table's descriptor, e.g. <c>ifTable</c>.</param>
    /// <param name="mib">How the OIDs are named; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<SnmpTable> GetTableAsync(
        this ISnmpQueryable source,
        string table,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(table);
        mib ??= source.NamesWith();

        // Resolved before the walk, so a table nothing defines -- or a name that is not a table -- fails here
        // rather than as an empty result that reads like a device with nothing to say.
        SnmpObjectReference root = SnmpTable.Definition(mib, table);

        List<SnmpVariableSample> samples = await source.WalkAsync(root, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);

        SnmpSingleTarget.Ensure(samples, nameof(GetTableAsync));
        return SnmpTable.Shape(mib, table, samples);
    }

    /// <summary>
    /// Several subtrees, streamed one after the other in the order given: the columns of a table
    /// (<see cref="SnmpTable.Columns"/>), where a walk of all of it would read many times what is wanted.
    /// </summary>
    /// <param name="source">What to read.</param>
    /// <param name="roots">Where each walk starts.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        this ISnmpQueryable source, IReadOnlyList<MibNode> roots, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(roots);
        foreach (MibNode root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await foreach (SnmpVariableSample sample in source.WalkAsync(root, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return sample;
            }
        }
    }

    /// <summary>Walk the table <typeparamref name="TRow"/> comes from, and bind each row to it.</summary>
    /// <typeparam name="TRow">A type that knows its table and how to bind itself.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="mib">How the OIDs are named; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<IReadOnlyList<TRow>> GetTableAsync<TRow>(
        this ISnmpQueryable source,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
        where TRow : IMibRowBound<TRow>
        => (await source.GetTableAsync(TRow.Table, mib, cancellationToken).ConfigureAwait(false)).As<TRow>();
}
