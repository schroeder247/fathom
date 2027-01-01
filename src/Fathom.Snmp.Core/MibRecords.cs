// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using Fathom.Snmp;

namespace Fathom;

// ─────────────────────────────────────────────────────────────────────────────────────────────────────────────
// The generated types are shape: properties, and one line naming the handle they are the shape of. Everything a
// shape DOES -- bind from a walk, serve back as varbinds, encode and decode its INDEX -- is here, written once and
// planned per type at first use from the handle's metadata and the type's properties, the way EF Core binds an
// entity from its model rather than from code generated per entity. Properties are matched to objects by name
// (the descriptor, PascalCased) unless a [MibName] says otherwise.
// ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// <b>A row of a conceptual table, as a record of its columns.</b> A generated row is properties and the table
/// it belongs to; binding it from a walk, serving it as varbinds and naming it by its INDEX are this base's,
/// planned once per row type from <see cref="MibTable{TRow}"/>'s metadata.
/// </summary>
/// <typeparam name="TSelf">The row type itself.</typeparam>
[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "The statics implement IMibRow<TSelf>'s static abstracts: called as IfEntry.Bind, never as MibRow<IfEntry>.Bind.")]
[SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "The generated shape declares the public Definition itself; the explicit one is how generic code reaches it.")]
public abstract record MibRow<[DynamicallyAccessedMembers(MibPlan.Members)] TSelf> : IMibRow<TSelf>
    where TSelf : MibRow<TSelf>, new()
{
    private static readonly Lazy<KeyValuePair<string, PropertyInfo>[]> Printed = new(() => [.. MibPlan.Properties<TSelf>()]);

    private static readonly Lazy<RowPlan> Plan = new(() => new RowPlan(MibPlan.Definition<TSelf, MibTable<TSelf>>()));

    /// <inheritdoc/>
    public Oid Index { get; init; } = Oid.Create(ReadOnlySpan<uint>.Empty);

    static MibTable<TSelf> IMibRow<TSelf>.Definition => Plan.Value.Table;

    static string IMibRowBound<TSelf>.Table => Plan.Value.Table.Name;

    /// <summary>The columns an agent can answer, in arc order.</summary>
    public static IReadOnlyList<SnmpObjectReference> Columns => Plan.Value.Columns;

    /// <summary>
    /// The columns the agent answered with a value the column's type cannot hold (an INTEGER where the MIB says Counter32),
    /// by descriptor, with what it answered: the property is <see langword="null"/>, as an unreported column's is, and this
    /// tells the two apart. Reading such a cell alone throws.
    /// </summary>
    public IReadOnlyDictionary<string, SnmpValue> Unreadable { get; private set; } = FrozenDictionary<string, SnmpValue>.Empty;

    /// <summary>
    /// Bind one row. A column the agent did not report is <see langword="null"/>, and so is one it answered with another type,
    /// which <see cref="Unreadable"/> holds; the INDEX parts are decoded from the row's arcs.
    /// </summary>
    /// <param name="row">The row, as a walk shaped it.</param>
    public static TSelf Bind(SnmpRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        RowPlan plan = Plan.Value;
        var bound = new TSelf { Index = row.Index };
        Dictionary<string, SnmpValue>? unreadable = null;
        foreach ((PropertyInfo property, MibObject column, Func<SnmpValue, object?> read) in plan.Cells)
        {
            if (!row.TryGetValue(column.Name, out SnmpValue value) || value.IsException) continue;
            if (MibPlan.Readable(value, read, out object? cell)) property.SetValue(bound, cell);
            else (unreadable ??= new(StringComparer.Ordinal))[column.Name] = value;
        }

        if (unreadable is not null) ((MibRow<TSelf>)bound).Unreadable = unreadable;

        // RFC 2578 §7.7: the INDEX columns are not-accessible, so their values live in the row's trailing arcs.
        if (plan.IndexCells.Length > 0)
        {
            SnmpValue?[] parts = MibValues.SplitIndex(row.Index, plan.Kinds, plan.Table.Implied, plan.FixedLengths);
            foreach ((PropertyInfo property, int part, Func<SnmpValue, object?> read) in plan.IndexCells)
            {
                if (parts[part] is { } value) property.SetValue(bound, read(value));
            }
        }

        return bound;
    }

    /// <summary>
    /// The members a generated row's <c>ToString</c> prints, each as its descriptor and value. A generated shape
    /// forwards its <c>PrintMembers</c> here: the compiler's own would put a string literal per property into the
    /// assembly, and a large corpus overflows the 16 MB string heap with them (ECMA-335 II.24.2.4).
    /// </summary>
    /// <param name="builder">What <c>ToString</c> is building.</param>
    /// <returns>Whether anything was printed.</returns>
    protected bool PrintCells(StringBuilder builder) => MibPlan.Print(builder, this, Printed.Value, Index);

    /// <inheritdoc/>
    public IEnumerable<Varbind> ToVarbinds()
    {
        RowPlan plan = Plan.Value;
        // An INDEX column (ifIndex) is what the row's arcs say it is, whether or not its property was set as well.
        SnmpValue?[] parts = plan.IndexCells.Length > 0 && Index.Length > 0 ? MibValues.SplitIndex(Index, plan.Kinds, plan.Table.Implied, plan.FixedLengths) : [];
        foreach ((PropertyInfo property, MibObject column, _) in plan.Cells)
        {
            object? cell = plan.IndexCells.FirstOrDefault(part => part.Property == property) is { Read: not null } indexed && indexed.Part < parts.Length && parts[indexed.Part] is { } arcs
                ? indexed.Read(arcs)
                : property.GetValue(this);
            if (MibValues.Write(cell, column.Syntax) is { } value) yield return new(MibValues.Cell(column.Oid, Index), value);
        }
    }

    /// <summary>The row these INDEX values name, encoded as RFC 2578 §7.7 says: what a generated <c>Key(...)</c> forwards to.</summary>
    /// <param name="values">One value per part of the clause, in its order.</param>
    protected static MibRowKey<TSelf> KeyOf(params ReadOnlySpan<object?> values)
    {
        RowPlan plan = Plan.Value;
        if (values.Length != plan.Kinds.Length)
            throw new ArgumentException($"{plan.Table.Name}'s INDEX has {plan.Kinds.Length} parts; {values.Length} were given.", nameof(values));
        var encoded = new SnmpValue?[values.Length];
        for (int i = 0; i < values.Length; i++) encoded[i] = MibValues.Write(values[i], plan.Kinds[i]);
        return new(MibValues.JoinIndex(encoded, plan.Table.Implied, plan.FixedLengths));
    }

    private sealed class RowPlan
    {
        public RowPlan(MibTable<TSelf> table)
        {
            Table = table;
            Columns = [.. table.Columns.Select(c => c.Request)];
            Kinds = [.. table.Index.Select(p => p.Syntax)];
            FixedLengths = [.. table.Index.Select(p => p.FixedLength)];
            Dictionary<string, PropertyInfo> properties = MibPlan.Properties<TSelf>();
            Cells = [.. table.Columns.Where(c => properties.ContainsKey(c.Name)).Select(c => (properties[c.Name], c, MibPlan.Reader(properties[c.Name].PropertyType)))];
            IndexCells = [.. table.Index.Select((p, i) => (Part: p, At: i)).Where(p => properties.ContainsKey(p.Part.Name))
                .Select(p => (properties[p.Part.Name], p.At, MibPlan.Reader(properties[p.Part.Name].PropertyType)))];
        }

        public MibTable<TSelf> Table { get; }

        public IReadOnlyList<SnmpObjectReference> Columns { get; }

        public SmiType[] Kinds { get; }

        public int[] FixedLengths { get; }

        public (PropertyInfo Property, MibObject Column, Func<SnmpValue, object?> Read)[] Cells { get; }

        public (PropertyInfo Property, int Part, Func<SnmpValue, object?> Read)[] IndexCells { get; }
    }
}

/// <summary>
/// <b>A group of scalars, as a record of them.</b> A generated group is properties and the group it is the
/// shape of; binding and serving are this base's, planned once per group type from <see cref="MibGroup{TGroup}"/>.
/// </summary>
/// <typeparam name="TSelf">The group type itself.</typeparam>
[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "The statics implement IMibGroup<TSelf>'s static abstracts.")]
[SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "The generated shape declares the public Definition itself; the explicit one is how generic code reaches it.")]
public abstract record MibGroupRecord<[DynamicallyAccessedMembers(MibPlan.Members)] TSelf> : IMibGroup<TSelf>
    where TSelf : MibGroupRecord<TSelf>, new()
{
    private static readonly Lazy<KeyValuePair<string, PropertyInfo>[]> Printed = new(() => [.. MibPlan.Properties<TSelf>()]);

    private static readonly Lazy<ScalarPlan> Plan = new(() =>
    {
        MibGroup<TSelf> group = MibPlan.Definition<TSelf, MibGroup<TSelf>>();
        return new ScalarPlan(group, group.Objects, MibPlan.Properties<TSelf>());
    });

    static MibGroup<TSelf> IMibGroup<TSelf>.Definition => (MibGroup<TSelf>)Plan.Value.Definition;

    /// <summary>The scalar instances one GET of the group asks for.</summary>
    public static IReadOnlyList<SnmpObjectReference> Objects => Plan.Value.Requests;

    /// <summary>Bind the group from what a GET returned. A scalar the agent did not answer is null.</summary>
    /// <param name="values">The set.</param>
    public static TSelf Bind(SnmpVariableSet values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var bound = new TSelf();
        Plan.Value.Fill(bound, values);
        return bound;
    }

    /// <inheritdoc/>
    public IEnumerable<Varbind> ToVarbinds() => Plan.Value.Varbinds(this);

    /// <summary>
    /// The members a generated group's <c>ToString</c> prints, each as its descriptor and value. A generated shape
    /// forwards its <c>PrintMembers</c> here: the compiler's own would put a string literal per property into the
    /// assembly, and a large corpus overflows the 16 MB string heap with them (ECMA-335 II.24.2.4).
    /// </summary>
    /// <param name="builder">What <c>ToString</c> is building.</param>
    /// <returns>Whether anything was printed.</returns>
    protected bool PrintCells(StringBuilder builder) => MibPlan.Print(builder, this, Printed.Value);

}

/// <summary>
/// <b>A MIB module, compiled into an object</b>: every scalar a property, every table a <see cref="MibTableRows{TKey, TRow}"/>
/// keyed by its typed INDEX (or a <see cref="MibTableRows{TRow}"/> when the INDEX cannot key a dictionary). One
/// <c>GetAsync</c> fills it — a GET for the scalars, a walk per table.
/// </summary>
/// <typeparam name="TSelf">The snapshot type itself.</typeparam>
[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "The statics implement IMibSnapshot<TSelf>'s static abstracts.")]
[SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "The generated shape declares the public Definition itself; the explicit one is how generic code reaches it.")]
public abstract record MibSnapshot<[DynamicallyAccessedMembers(MibPlan.Members)] TSelf> : IMibSnapshot<TSelf>
    where TSelf : MibSnapshot<TSelf>, new()
{
    private static readonly Lazy<KeyValuePair<string, PropertyInfo>[]> Printed = new(() => [.. MibPlan.Properties<TSelf>()]);

    private static readonly Lazy<SnapshotPlan> Plan = new(() => new SnapshotPlan(MibPlan.Definition<TSelf, MibModuleReference>()));

    static MibModuleReference IMibSnapshot<TSelf>.Definition => Plan.Value.Scalars.Module;

    /// <summary>The scalar instances one GET asks for.</summary>
    public static IReadOnlyList<SnmpObjectReference> Scalars => Plan.Value.Scalars.Requests;

    /// <summary>The tables a snapshot walks.</summary>
    public static IReadOnlyList<SnmpObjectReference> Tables => Plan.Value.Tables;

    /// <summary>Build the snapshot from the GET and the walks. A scalar not answered is null; a table not walked is empty.</summary>
    /// <param name="scalars">The scalars, as a set.</param>
    /// <param name="walked">Every sample the table walks returned.</param>
    public static TSelf Bind(SnmpVariableSet scalars, IReadOnlyList<SnmpVariableSample> walked)
    {
        ArgumentNullException.ThrowIfNull(scalars);
        ArgumentNullException.ThrowIfNull(walked);
        SnapshotPlan plan = Plan.Value;
        var bound = new TSelf();
        plan.Scalars.Fill(bound, scalars);
        foreach (PropertyInfo table in plan.TableProperties)
            table.SetValue(bound, ((IMibTableRows)table.GetValue(bound)!).Bind(walked));
        return bound;
    }

    /// <summary>
    /// The members a generated snapshot's <c>ToString</c> prints, each as its descriptor and value. A generated shape
    /// forwards its <c>PrintMembers</c> here: the compiler's own would put a string literal per property into the
    /// assembly, and a large corpus overflows the 16 MB string heap with them (ECMA-335 II.24.2.4).
    /// </summary>
    /// <param name="builder">What <c>ToString</c> is building.</param>
    /// <returns>Whether anything was printed.</returns>
    protected bool PrintCells(StringBuilder builder) => MibPlan.Print(builder, this, Printed.Value);

    private sealed class SnapshotPlan
    {
        public SnapshotPlan(MibModuleReference module)
        {
            Dictionary<string, PropertyInfo> properties = MibPlan.Properties<TSelf>();
            Scalars = new ScalarPlan(module, module.Scalars, properties);
            // A table property says what it is by its own default: an empty MibTableRows, which knows its row type
            // and so its table, and binds a walk into another of itself. No generic type is made at run time.
            var probe = new TSelf();
            TableProperties = [.. typeof(TSelf).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetValue(probe) is IMibTableRows)];
            Tables = [.. TableProperties.Select(p => ((IMibTableRows)p.GetValue(probe)!).Table)];
        }

        public ScalarPlan Scalars { get; }

        public PropertyInfo[] TableProperties { get; }

        public IReadOnlyList<SnmpObjectReference> Tables { get; }
    }
}

/// <summary>
/// <b>A table's rows by their typed INDEX</b> — <c>ifMib.IfTable[3]</c>, <c>ipMib.IpNetToPhysicalTable[(1, InetAddressType.Ipv4, address)]</c>.
/// What a keyed table's read answers and what a snapshot's table property holds: the same collection either way.
/// Enumeration is in index order (RFC 2578 §7.7's arcs, which is OID order), held by an
/// <see cref="OrderedDictionary{TKey, TValue}"/> rather than by the accident of insertion.
/// </summary>
/// <typeparam name="TKey">The INDEX: one part's CLR type, or a tuple of them in the clause's order.</typeparam>
/// <typeparam name="TRow">The row type.</typeparam>
public sealed class MibTableRows<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TKey, TRow>
    : IReadOnlyDictionary<TKey, TRow>, IMibTableRows
    where TKey : notnull
    where TRow : IMibRow<TRow>
{
    private readonly OrderedDictionary<TKey, TRow> _rows;

    /// <summary>No rows: what a snapshot's table is before it is read.</summary>
    public MibTableRows() => _rows = [];

    private MibTableRows(OrderedDictionary<TKey, TRow> rows) => _rows = rows;

    /// <inheritdoc/>
    public TRow this[TKey key] => _rows[key];

    /// <inheritdoc/>
    public IEnumerable<TKey> Keys => _rows.Keys;

    /// <inheritdoc/>
    public IEnumerable<TRow> Values => _rows.Values;

    /// <inheritdoc/>
    public int Count => _rows.Count;

    SnmpObjectReference IMibTableRows.Table => TRow.Definition;

    /// <inheritdoc/>
    public bool ContainsKey(TKey key) => _rows.ContainsKey(key);

    /// <inheritdoc/>
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TRow value) => _rows.TryGetValue(key, out value);

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<TKey, TRow>> GetEnumerator() => _rows.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    object IMibTableRows.Bind(IReadOnlyList<SnmpVariableSample> walked) => From(walked);

    /// <summary>A walk shaped into rows and keyed by each row's decoded INDEX, in index order. A key repeated (a malformed walk) keeps the last row.</summary>
    /// <param name="walked">What the agent returned.</param>
    internal static MibTableRows<TKey, TRow> From(IEnumerable<SnmpVariableSample> walked)
    {
        MibTable<TRow> table = TRow.Definition;
        SmiType[] kinds = [.. table.Index.Select(p => p.Syntax)];
        int[] fixedLengths = [.. table.Index.Select(p => p.FixedLength)];
        Func<SnmpValue?[], TKey> key = KeyReader(typeof(TKey));
        var rows = new OrderedDictionary<TKey, TRow>();
        foreach (TRow row in SnmpTypedObjects.Shape(table, walked))
            rows[key(MibValues.SplitIndex(row.Index, kinds, table.Implied, fixedLengths))] = row;
        return new MibTableRows<TKey, TRow>(rows);
    }

    /// <summary>How the decoded INDEX parts make a <typeparamref name="TKey"/>: the one part itself, or the tuple of them.</summary>
    private static Func<SnmpValue?[], TKey> KeyReader([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type key)
    {
        if (!key.IsGenericType || !key.FullName!.StartsWith("System.ValueTuple`", StringComparison.Ordinal))
        {
            Func<SnmpValue, object?> one = MibPlan.Reader(key);
            return parts => parts[0] is { } value ? (TKey)one(value)! : default!;
        }

        Type[] elements = key.GetGenericArguments();
        Func<SnmpValue, object?>[] readers = [.. elements.Select(MibPlan.Reader)];
        ConstructorInfo create = key.GetConstructor(elements)!;
        // A part the arcs did not carry is null, which Invoke passes as the parameter type's default.
        return parts => (TKey)create.Invoke([.. readers.Select((read, i) => parts[i] is { } value ? read(value) : null)]);
    }
}

/// <summary>
/// <b>A table's rows in walk order</b>, for a table whose INDEX cannot key a dictionary (a part compares by
/// reference, or the clause names something the build cannot type).
/// </summary>
/// <typeparam name="TRow">The row type.</typeparam>
public sealed class MibTableRows<TRow> : IReadOnlyList<TRow>, IMibTableRows where TRow : IMibRow<TRow>
{
    private readonly IReadOnlyList<TRow> _rows;

    /// <summary>No rows: what a snapshot's table is before it is read.</summary>
    public MibTableRows() => _rows = [];

    private MibTableRows(IReadOnlyList<TRow> rows) => _rows = rows;

    /// <inheritdoc/>
    public TRow this[int index] => _rows[index];

    /// <inheritdoc/>
    public int Count => _rows.Count;

    SnmpObjectReference IMibTableRows.Table => TRow.Definition;

    /// <inheritdoc/>
    public IEnumerator<TRow> GetEnumerator() => _rows.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    object IMibTableRows.Bind(IReadOnlyList<SnmpVariableSample> walked) => new MibTableRows<TRow>(SnmpTypedObjects.Shape(TRow.Definition, walked));
}

/// <summary>
/// The MIB descriptor a property stands for, when it is not the descriptor PascalCased — a column named
/// <c>index</c> becomes a property <c>Index_</c>, and this says which object it is.
/// </summary>
/// <param name="name">The descriptor, as the module spells it.</param>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MibNameAttribute(string name) : Attribute
{
    /// <summary>The descriptor.</summary>
    public string Name { get; } = name;
}

/// <summary>A table property's rows, bound without knowing their types: the default instance is the factory.</summary>
internal interface IMibTableRows
{
    SnmpObjectReference Table { get; }

    int Count { get; }

    object Bind(IReadOnlyList<SnmpVariableSample> walked);
}

/// <summary>Scalars bound onto properties and served back: a group's, or a module snapshot's.</summary>
internal sealed class ScalarPlan
{
    private readonly (PropertyInfo Property, MibObject Scalar, Func<SnmpValue, object?> Read)[] _cells;

    public ScalarPlan(object definition, IReadOnlyList<MibObject> scalars, Dictionary<string, PropertyInfo> properties)
    {
        Definition = definition;
        Module = definition as MibModuleReference ?? new MibModuleReference(string.Empty, null);
        Requests = [.. scalars.Select(s => s.Request)];
        _cells = [.. scalars.Where(s => properties.ContainsKey(s.Name)).Select(s => (properties[s.Name], s, MibPlan.Reader(properties[s.Name].PropertyType)))];
    }

    public object Definition { get; }

    public MibModuleReference Module { get; }

    public IReadOnlyList<SnmpObjectReference> Requests { get; }

    public void Fill(object bound, SnmpVariableSet values)
    {
        foreach ((PropertyInfo property, MibObject scalar, Func<SnmpValue, object?> read) in _cells)
        {
            if (values.TryGetValue(scalar.Oid.Append(0), out SnmpValue value) && !value.IsException) property.SetValue(bound, read(value));
        }
    }

    public IEnumerable<Varbind> Varbinds(object bound)
    {
        foreach ((PropertyInfo property, MibObject scalar, _) in _cells)
        {
            if (MibValues.Write(property.GetValue(bound), scalar.Syntax) is { } value) yield return new(scalar.Oid.Append(0), value);
        }
    }
}

/// <summary>What every plan is built from: a shape's properties, its handle, and how a value reads as a CLR type.</summary>
internal static class MibPlan
{
    /// <summary>What a plan reads of a shape: its properties (the handle among the statics) and the constructor that makes one.</summary>
    public const DynamicallyAccessedMemberTypes Members = DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;

    /// <summary>The handle a shape names as its <c>Definition</c>: the one line a generated shape carries besides its properties.</summary>
    public static THandle Definition<[DynamicallyAccessedMembers(Members)] TShape, THandle>() where THandle : class
        => typeof(TShape).GetProperty("Definition", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)?.GetValue(null) as THandle
            ?? throw new InvalidOperationException($"{typeof(TShape)} declares no public static Definition of type {typeof(THandle).Name}: a MIB shape names the handle it is the shape of.");

    /// <summary>A shape's writable properties, by the descriptor each stands for.</summary>
    public static Dictionary<string, PropertyInfo> Properties<[DynamicallyAccessedMembers(Members)] TShape>()
    {
        var byName = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        foreach (PropertyInfo property in typeof(TShape).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanWrite || property.DeclaringType != typeof(TShape)) continue;
            string? named = property.GetCustomAttribute<MibNameAttribute>()?.Name;
            byName[named ?? Descriptor(property.Name)] = property;
        }

        return byName;
    }

    // A cell the agent got wrong -- a Gauge32 where the column is a Counter32, a date that is not one -- is that cell's
    // problem, not the table's: it is null, as a column the agent did not report is, the shape's Unreadable says what it
    // was, and the rows read beside it are not thrown away with it. The typed scalar read still refuses such a value (§5.9x); a table is
    // a walk, and one wrong cell in it is the device's, not the caller's.
    public static bool Readable(SnmpValue value, Func<SnmpValue, object?> read, out object? cell)
    {
        try
        {
            cell = read(value);
            return true;
        }
        catch (Exception unreadable) when (unreadable is InvalidCastException or FormatException or OverflowException or ArgumentException)
        {
            cell = null;
            return false;
        }
    }

    /// <summary>Print a shape's members as <c>descriptor = value</c>; a table as its row count.</summary>
    public static bool Print(StringBuilder builder, object bound, KeyValuePair<string, PropertyInfo>[] members, Oid? index = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        bool any = false;
        if (index is not null)
        {
            builder.Append("Index = ").Append(index);
            any = true;
        }

        foreach ((string name, PropertyInfo property) in members)
        {
            if (any) builder.Append(", ");
            object? value = property.GetValue(bound);
            builder.Append(name).Append(" = ");
            if (value is byte[] octets) builder.Append("0x").Append(Convert.ToHexString(octets));
            else if (value is IMibTableRows rows) builder.Append('[').Append(rows.Count).Append(" rows]");
            else builder.Append(value);
            any = true;
        }

        return any;
    }

    /// <summary>
    /// The descriptor a property name stands for, by the generator's convention: <c>IfDescr</c> is <c>ifDescr</c>.
    /// A descriptor starts lower-case (RFC 2578 §3.1), so the convention inverts by lowering the first letter; a
    /// name it does not round-trip carries a <see cref="MibNameAttribute"/>.
    /// </summary>
    public static string Descriptor(string property) => char.ToLowerInvariant(property[0]) + property[1..];

    /// <summary>How a value reads as <paramref name="type"/>: <see cref="SnmpValue.As{T}"/>, chosen once per property rather than per value.</summary>
    public static Func<SnmpValue, object?> Reader(Type type) => Nullable.GetUnderlyingType(type) is { } value ? Reader(value) : type switch
    {
        _ when type == typeof(SnmpValue) => v => v,
        _ when type == typeof(string) => v => v.As<string>(),
        _ when type == typeof(int) => v => v.As<int>(),
        _ when type == typeof(uint) => v => v.As<uint>(),
        _ when type == typeof(long) => v => v.As<long>(),
        _ when type == typeof(ulong) => v => v.As<ulong>(),
        _ when type == typeof(bool) => v => v.As<bool>(),
        _ when type == typeof(byte[]) => v => v.As<byte[]>(),
        _ when type == typeof(Oid) => v => v.As<Oid>(),
        _ when type == typeof(TimeSpan) => v => v.As<TimeSpan>(),
        _ when type == typeof(IPAddress) => v => v.As<IPAddress>(),
        _ when type == typeof(SnmpInetAddress) => v => v.As<SnmpInetAddress>(),
        _ when type == typeof(PhysicalAddress) => v => v.As<PhysicalAddress>(),
        _ when type == typeof(DateTimeOffset) => v => v.As<DateTimeOffset>(),
        _ when type == typeof(BitArray) => v => v.As<BitArray>(),
        _ when type == typeof(Integer32) => v => v.As<Integer32>(),
        _ when type == typeof(Unsigned32) => v => v.As<Unsigned32>(),
        _ when type == typeof(Gauge32) => v => v.As<Gauge32>(),
        _ when type == typeof(Counter32) => v => v.As<Counter32>(),
        _ when type == typeof(Counter64) => v => v.As<Counter64>(),
        _ when type == typeof(TimeTicks) => v => v.As<TimeTicks>(),
        _ when type == typeof(IpAddress) => v => v.As<IpAddress>(),
        _ when type.IsEnum => v => v.AsEnum(type),                          // an INTEGER's number, or BITS as [Flags]
        _ => throw new NotSupportedException($"A MIB shape's property cannot be a {type}: SnmpValue.As<T> reads no such type."),
    };
}
