// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net.NetworkInformation;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>An object the build knows.</b> The three thirds of one thing — the OID (<see cref="Oid"/>), the CLR
/// type its value reads as (the type parameter) and its definition (<see cref="Units"/>, <see cref="DisplayHint"/>,
/// <see cref="Syntax"/>) — carried together, so a read needs no name, no cast and no lookup, and an exporter
/// needs no classification: a handle says what it is.
/// </summary>
/// <param name="Name">The object descriptor, as the module spells it.</param>
/// <param name="Oid">Where it is registered.</param>
/// <param name="Module">The module that defines it.</param>
/// <param name="Syntax">Its base SMI syntax — what goes on the wire.</param>
/// <param name="Units">Its UNITS clause, when it has one.</param>
/// <param name="DisplayHint">Its DISPLAY-HINT, when it has one.</param>
public abstract record MibObject(string Name, Oid Oid, string Module, SmiType? Syntax, string? Units = null, string? DisplayHint = null)
{
    /// <summary>What a request names to read it: a scalar's one instance, anything else its subtree.</summary>
    internal virtual SnmpObjectReference Request => new(Name, Oid);

    /// <inheritdoc/>
    public override string ToString() => $"{Module}::{Name} ({Oid})";
}

/// <summary>
/// <b>A scalar: one instance, read with a GET.</b> <c>await device.GetAsync(SnmpV2Mib.SysName)</c> is a
/// <see cref="string"/>; a watch that names it is one item; an exporter emits one item.
/// </summary>
/// <typeparam name="T">The CLR type the value reads as.</typeparam>
/// <param name="Name">The object descriptor.</param>
/// <param name="Oid">Where it is registered.</param>
/// <param name="Module">The module that defines it.</param>
/// <param name="Syntax">Its base SMI syntax.</param>
/// <param name="Units">Its UNITS clause.</param>
/// <param name="DisplayHint">Its DISPLAY-HINT.</param>
public sealed record MibScalar<T>(string Name, Oid Oid, string Module, SmiType? Syntax, string? Units = null, string? DisplayHint = null)
    : MibObject(Name, Oid, Module, Syntax, Units, DisplayHint)
{
    /// <summary>The one instance a scalar has: its OID with <c>.0</c> (RFC 2578 §7.7).</summary>
    public Oid<T> Instance => new(Oid.Append(0));

    internal override SnmpObjectReference Request => this;

    /// <summary>A scalar in a plan names its instance — the one thing a GET can read.</summary>
    /// <param name="scalar">The scalar.</param>
    public static implicit operator SnmpObjectReference(MibScalar<T> scalar)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return new SnmpObjectReference($"{scalar.Name}.0", scalar.Oid.Append(0));
    }

    /// <summary>The same as the typed OID of its instance, for the reads that take one.</summary>
    /// <param name="scalar">The scalar.</param>
    public static implicit operator Oid<T>(MibScalar<T> scalar)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return scalar.Instance;
    }

    /// <summary>This scalar's instance as an object reference.</summary>
    public SnmpObjectReference ToSnmpObjectReference() => this;

    /// <summary>This scalar's instance as a typed OID.</summary>
    public Oid<T> ToOid() => this;
}

/// <summary>
/// <b>A column: one value per row, walked with the table.</b> Its instances are indexed by the row; a walk of
/// it is one column of the table; an exporter emits one item prototype.
/// </summary>
/// <typeparam name="TRow">The row type of the table it belongs to.</typeparam>
/// <typeparam name="T">The CLR type the value reads as.</typeparam>
/// <param name="Name">The object descriptor.</param>
/// <param name="Oid">Where it is registered.</param>
/// <param name="Module">The module that defines it.</param>
/// <param name="Syntax">Its base SMI syntax.</param>
/// <param name="Units">Its UNITS clause.</param>
/// <param name="DisplayHint">Its DISPLAY-HINT.</param>
public sealed record MibColumn<TRow, T>(string Name, Oid Oid, string Module, SmiType? Syntax, string? Units = null, string? DisplayHint = null)
    : MibObject(Name, Oid, Module, Syntax, Units, DisplayHint)
    where TRow : IMibRow<TRow>
{
    /// <summary>The cell of the row with this INDEX.</summary>
    /// <param name="index">The row's INDEX, as its arcs.</param>
    public Oid<T> Instance(Oid index) => new(Oid.Concat(index));

    /// <summary>The cell of the row with this INDEX.</summary>
    /// <param name="index">The row's INDEX, as its arcs.</param>
    public Oid<T> Instance(params ReadOnlySpan<uint> index) => new(Oid.Concat(Oid.Create(index)));

    /// <summary>A column in a plan names the whole column: every row's cell, walked.</summary>
    /// <param name="column">The column.</param>
    public static implicit operator SnmpObjectReference(MibColumn<TRow, T> column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return new SnmpObjectReference(column.Name, column.Oid) { IsBranch = true };
    }

    /// <summary>This column as an object reference.</summary>
    public SnmpObjectReference ToSnmpObjectReference() => this;
}

/// <summary>
/// <b>A conceptual table: rows, walked with GETBULK.</b> A table whose INDEX can key a dictionary is a
/// <see cref="MibTable{TRow, TKey}"/>, and <c>await device.GetAsync(IfMib.IfTable)</c> is its rows by that key;
/// one whose INDEX cannot (a part compares by reference) is this, and its read is a list in index order. A watch
/// that names either is a walk; an exporter emits a discovery rule.
/// </summary>
/// <typeparam name="TRow">The generated row type.</typeparam>
/// <param name="Name">The table's descriptor.</param>
/// <param name="Oid">Where it is registered.</param>
/// <param name="Module">The module that defines it.</param>
/// <param name="Entry">Where its conceptual row is registered — the columns' parent.</param>
public record MibTable<TRow>(string Name, Oid Oid, string Module, Oid Entry)
    : MibObject(Name, Oid, Module, null)
    where TRow : IMibRow<TRow>
{
    /// <summary>The columns an agent can answer, in arc order: the metadata a row is bound from and served as.</summary>
    public IReadOnlyList<MibObject> Columns { get; init; } = [];

    /// <summary>
    /// The INDEX clause (RFC 2578 §7.7) — or, for a row that AUGMENTS another, the augmented row's (§7.8): what the
    /// arcs after a column's OID encode, part by part.
    /// </summary>
    public IReadOnlyList<MibIndexPart> Index { get; init; } = [];

    /// <summary>Whether the clause's last part is <c>IMPLIED</c>: encoded with no length prefix.</summary>
    public bool Implied { get; init; }

    /// <summary>A table in a plan names its subtree: the walk that shapes into rows.</summary>
    /// <param name="table">The table.</param>
    public static implicit operator SnmpObjectReference(MibTable<TRow> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new SnmpObjectReference(table.Name, table.Oid) { IsBranch = true };
    }

    /// <summary>This table as an object reference.</summary>
    public SnmpObjectReference ToSnmpObjectReference() => this;
}

/// <summary>
/// <b>A conceptual table keyed by its typed INDEX</b> (RFC 2578 §7.7): <c>IfMib.IfTable</c> is a
/// <c>MibTable&lt;IfEntry, int&gt;</c>, so <c>await device.GetAsync(IfMib.IfTable)</c> is an
/// <see cref="IReadOnlyDictionary{TKey, TValue}"/> of <c>int</c> to <c>IfEntry</c> — the same collection a module
/// snapshot's <c>IfTable</c> is — iterated in index order.
/// </summary>
/// <typeparam name="TRow">The generated row type.</typeparam>
/// <typeparam name="TKey">The INDEX: one part's CLR type, or a tuple of them in the clause's order.</typeparam>
/// <param name="Name">The table's descriptor.</param>
/// <param name="Oid">Where it is registered.</param>
/// <param name="Module">The module that defines it.</param>
/// <param name="Entry">Where its conceptual row is registered — the columns' parent.</param>
public sealed record MibTable<TRow, TKey>(string Name, Oid Oid, string Module, Oid Entry)
    : MibTable<TRow>(Name, Oid, Module, Entry)
    where TRow : IMibRow<TRow>
    where TKey : notnull;

/// <summary>
/// <b>A group of scalars read together.</b> <c>system</c> is eight scalars one GET fills;
/// <c>await device.GetAsync(SnmpV2Mib.System)</c> is the record the build made of them.
/// </summary>
/// <typeparam name="TGroup">The generated group record.</typeparam>
/// <param name="Name">The group's descriptor.</param>
/// <param name="Oid">Where it is registered.</param>
/// <param name="Module">The module that defines it.</param>
public sealed record MibGroup<TGroup>(string Name, Oid Oid, string Module)
    : MibObject(Name, Oid, Module, null)
    where TGroup : IMibGroup<TGroup>
{
    /// <summary>The scalars of the group an agent can answer, in arc order.</summary>
    public IReadOnlyList<MibObject> Objects { get; init; } = [];

    /// <summary>A group in a plan names its subtree.</summary>
    /// <param name="group">The group.</param>
    public static implicit operator SnmpObjectReference(MibGroup<TGroup> group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return new SnmpObjectReference(group.Name, group.Oid) { IsBranch = true };
    }

    /// <summary>This group as an object reference.</summary>
    public SnmpObjectReference ToSnmpObjectReference() => this;
}

/// <summary>
/// One part of an INDEX clause (RFC 2578 §7.7): the object it names and the syntax that decides its encoding —
/// an integer is one arc, a variable-length string or OID is length-prefixed, a fixed-size string is not.
/// </summary>
/// <param name="Name">The object the clause names; a column of this table or, for an AUGMENTS row or a shared index, another's.</param>
/// <param name="Syntax">Its base syntax.</param>
/// <param name="FixedLength">A fixed-size <c>OCTET STRING</c>'s octet count; zero when variable.</param>
public sealed record MibIndexPart(string Name, SmiType Syntax, int FixedLength = 0);

/// <summary>
/// <b>An information module, by name and identity</b> — what <c>sysORTable</c> reports a device implementing — and
/// <b>the nodes it registers</b>, so a module the build compiled is also a contribution to the MIB:
/// <c>SnmpMib.Default.With(AcmeFanMib.Module)</c> names what arrives from it, with no <c>.mib</c> file at run time.
/// </summary>
/// <remarks>
/// <para>
/// A module is the unit SMI defines (RFC 2578 §3), and a corpus is made of them, so the compiled module is the
/// collection a <see cref="SnmpMib"/> folds — through <see cref="SnmpMib.With(IEnumerable{MibNode})"/> and its
/// per-field law, as a module read from text is. The build placed every object to type it; these are the nodes
/// it placed. They carry every fact a node holds but its DESCRIPTION: documentation names and renders nothing.
/// </para>
/// <para>
/// Built on first enumeration, not with the module's handles: a typed read needs no node, and a module of a
/// thousand objects should not build a thousand of them to read one.
/// </para>
/// </remarks>
/// <param name="Name">The module's name, e.g. <c>IF-MIB</c>.</param>
/// <param name="Identity">Its MODULE-IDENTITY OID, when it declares one; what a <c>sysORID</c> names.</param>
public sealed record MibModuleReference(string Name, Oid? Identity) : IReadOnlyCollection<MibNode>
{
    private static readonly Lazy<IReadOnlyList<MibNode>> NoNodes = new(() => []);
    private readonly Lazy<IReadOnlyList<MibNode>> _nodes = NoNodes;

    /// <summary>A module and the nodes it registers.</summary>
    /// <param name="name">The module's name.</param>
    /// <param name="identity">Its MODULE-IDENTITY OID, when it declares one.</param>
    /// <param name="nodes">The nodes it registers, built when first enumerated.</param>
    public MibModuleReference(string name, Oid? identity, Func<IReadOnlyList<MibNode>> nodes)
        : this(name, identity)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        _nodes = new Lazy<IReadOnlyList<MibNode>>(nodes, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The scalars the module defines that an agent can answer: what its snapshot's one GET asks for.</summary>
    public IReadOnlyList<MibObject> Scalars { get; init; } = [];

    /// <summary>How many nodes the module registers.</summary>
    public int Count => _nodes.Value.Count;

    /// <inheritdoc/>
    public IEnumerator<MibNode> GetEnumerator() => _nodes.Value.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>
/// <b>A MIB module, compiled into an object</b> — what a generated module's <c>Snapshot</c> is: every scalar a
/// property, every table a dictionary keyed by its typed INDEX. One explicit read fills it
/// (<c>await device.GetAsync&lt;IfMib.Snapshot&gt;()</c>); from there it is plain objects, never a property
/// that goes to the wire.
/// </summary>
/// <typeparam name="TSelf">The snapshot type itself.</typeparam>
public interface IMibSnapshot<TSelf> where TSelf : IMibSnapshot<TSelf>
{
    /// <summary>The module the snapshot is of — its <c>Definition</c>, as a row's and a group's are theirs.</summary>
    static abstract MibModuleReference Definition { get; }

    /// <summary>The scalar instances one GET asks for.</summary>
    static abstract IReadOnlyList<SnmpObjectReference> Scalars { get; }

    /// <summary>The tables to walk.</summary>
    static abstract IReadOnlyList<SnmpObjectReference> Tables { get; }

    /// <summary>Build the snapshot from what the GET and the walks returned.</summary>
    /// <param name="scalars">The scalars, as a set.</param>
    /// <param name="walked">Every sample the table walks returned.</param>
    static abstract TSelf Bind(SnmpVariableSet scalars, IReadOnlyList<SnmpVariableSample> walked);
}

/// <summary>
/// <b>A row of <typeparamref name="TRow"/>, named by its INDEX values</b> — what a generated row's <c>Key(...)</c>
/// returns: <c>IfMib.IfEntry.Key(ifIndex: 3)</c>. It knows its table, so <c>GetAsync(key)</c> needs nothing else,
/// and a column of another table will not take it.
/// </summary>
/// <typeparam name="TRow">The row type the key belongs to.</typeparam>
/// <param name="Index">The INDEX, as the arcs that follow a column's OID.</param>
public readonly record struct MibRowKey<TRow>(Oid Index) where TRow : IMibRow<TRow>
{
    /// <summary>The table the key names a row of.</summary>
    public static MibTable<TRow> Table => TRow.Definition;

    /// <summary>The INDEX arcs, dotted: <c>3</c>, <c>1.4.10.0.0.1</c>.</summary>
    public override string ToString() => Index.ToString();
}

/// <summary>
/// A generated row: bound from a walked row, and written back as the varbinds it stands for — so the same
/// record reads a device and serves as one.
/// </summary>
/// <typeparam name="TRow">The row type itself.</typeparam>
public interface IMibRow<TRow> : IMibRowBound<TRow> where TRow : IMibRow<TRow>
{
    /// <summary>The table these rows come from, as the build knows it.</summary>
    static abstract MibTable<TRow> Definition { get; }

    /// <summary>The columns an agent can answer, in arc order.</summary>
    static abstract IReadOnlyList<SnmpObjectReference> Columns { get; }

    /// <summary>The row's INDEX — the arcs after the column that identify it among its siblings.</summary>
    Oid Index { get; }

    /// <summary>The cells this row stands for, as varbinds: what an agent serving it answers.</summary>
    IEnumerable<Varbind> ToVarbinds();
}

/// <summary>A generated group of scalars: bound from a set, and written back as the varbinds it stands for.</summary>
/// <typeparam name="TGroup">The group type itself.</typeparam>
public interface IMibGroup<TGroup> where TGroup : IMibGroup<TGroup>
{
    /// <summary>The group, as the build knows it.</summary>
    static abstract MibGroup<TGroup> Definition { get; }

    /// <summary>The scalar instances one GET of the group asks for.</summary>
    static abstract IReadOnlyList<SnmpObjectReference> Objects { get; }

    /// <summary>Build one of these from what a GET returned.</summary>
    /// <param name="values">The set.</param>
    static abstract TGroup Bind(SnmpVariableSet values);

    /// <summary>The scalars this group stands for, as varbinds: what an agent serving it answers.</summary>
    IEnumerable<Varbind> ToVarbinds();
}

/// <summary>
/// The two directions between a CLR value and the wire, for generated types: what a textual convention means
/// (<c>TruthValue</c> is a <see cref="bool"/>, <c>MacAddress</c> a <see cref="PhysicalAddress"/>,
/// <c>DateAndTime</c> a <see cref="DateTimeOffset"/>) is settled here once, and the generator only names the type.
/// </summary>
public static class MibValues
{
    /// <summary>A row's cell, or the type's default when the agent did not report the column.</summary>
    /// <typeparam name="T">What to read it as.</typeparam>
    /// <param name="row">The row.</param>
    /// <param name="column">The column's descriptor.</param>
    public static T Read<T>(SnmpRow row, string column)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.TryGetValue(column, out SnmpValue value) && !value.IsException ? value.As<T>() : default!;
    }

    /// <summary>A scalar's instance in a set, or the type's default when the agent did not answer it.</summary>
    /// <typeparam name="T">What to read it as.</typeparam>
    /// <param name="values">The set.</param>
    /// <param name="scalar">The scalar's OID, without its instance.</param>
    public static T Read<T>(SnmpVariableSet values, Oid scalar)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.TryGetValue(scalar.Append(0), out SnmpValue value) && !value.IsException ? value.As<T>() : default!;
    }

    /// <summary>
    /// <b>The values an INDEX encodes, read back out of a row's arcs</b> (RFC 2578 §7.7).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A conceptual row's identity is not sent as varbinds — the index columns are <c>not-accessible</c>, so
    /// the agent puts their values in the OID and answers nothing for them. Reading them back is therefore
    /// the only way a row can know what it is, and without it <c>ipAddressTable</c> yields rows with no
    /// address (B1).
    /// </para>
    /// <para>
    /// §7.7 fixes how each type occupies arcs: an integer or enumeration takes one; an <c>IpAddress</c> takes
    /// four; a variable-length <c>OCTET STRING</c> or <c>OBJECT IDENTIFIER</c> is preceded by its length,
    /// unless it is the last index and the clause said <c>IMPLIED</c>, in which case it runs to the end.
    /// </para>
    /// </remarks>
    /// <param name="index">The row's index arcs — everything after the column OID.</param>
    /// <param name="kinds">The index columns' SMI types, in the clause's order.</param>
    /// <param name="implied">Whether the clause marked its last entry <c>IMPLIED</c>.</param>
    /// <param name="fixedLengths">
    /// Per entry, the octet count of a fixed-size <c>OCTET STRING</c> (<c>MacAddress</c> is six), which §7.7
    /// encodes with no length prefix; zero, or nothing at all, for a variable-length one.
    /// </param>
    /// <returns>One value per entry; a short or malformed index yields nulls for what it could not reach.</returns>
    public static SnmpValue?[] SplitIndex(Oid index, ReadOnlySpan<SmiType> kinds, bool implied = false, ReadOnlySpan<int> fixedLengths = default)
    {
        var values = new SnmpValue?[kinds.Length];
        ReadOnlySpan<uint> arcs = index.Arcs;
        int at = 0;

        // The index is the agent's word, so it is read as a peer's input is (PHILOSOPHY-APPLIED §5.9v): a length is
        // compared, unsigned, with the arcs that remain -- never added to a position, where 2^31 - 1 overflowed and
        // asked for a two-gigabyte array -- and an octet is an arc no larger than 255. Anything else is malformed,
        // and that entry and the ones after it stay null.
        for (int i = 0; i < kinds.Length && at < arcs.Length; i++)
        {
            bool last = i == kinds.Length - 1;
            switch (kinds[i])
            {
                case SmiType.IpAddress:
                    {
                        // RFC 1212 §4.1.6: a NetworkAddress INDEX includes the internet(1) choice.
                        if (i < fixedLengths.Length && fixedLengths[i] == 5 && (at == arcs.Length || arcs[at++] != 1)) return values;
                        if (arcs.Length - at < 4 || !Octets(arcs.Slice(at, 4), out byte[]? address)) return values;
                        values[i] = SnmpValue.IpAddress(address);
                        at += 4;
                        break;
                    }

                case SmiType.OctetString:
                    {
                        // A fixed size is not prefixed; a variable one is, unless IMPLIED on the final entry --
                        // then the remainder is the value.
                        int fixedLength = i < fixedLengths.Length ? fixedLengths[i] : 0;
                        uint length = fixedLength > 0 ? (uint)fixedLength : last && implied ? (uint)(arcs.Length - at) : arcs[at++];
                        if (length > (uint)(arcs.Length - at) || !Octets(arcs.Slice(at, (int)length), out byte[]? octets)) return values;
                        values[i] = SnmpValue.OctetString(octets);
                        at += (int)length;
                        break;
                    }

                case SmiType.ObjectIdentifier:
                    {
                        uint length = last && implied ? (uint)(arcs.Length - at) : arcs[at++];
                        if (length > (uint)(arcs.Length - at)) return values;
                        values[i] = SnmpValue.ObjectIdentifier(Oid.Create(arcs.Slice(at, (int)length)));
                        at += (int)length;
                        break;
                    }

                case SmiType.Integer when arcs[at] <= int.MaxValue:
                    values[i] = SnmpValue.Integer(arcs[at++]);
                    break;
                case SmiType.Counter32:
                    values[i] = SnmpValue.Counter32(arcs[at++]);
                    break;
                case SmiType.Gauge32:
                    values[i] = SnmpValue.Gauge32(arcs[at++]);
                    break;
                case SmiType.TimeTicks:
                    values[i] = SnmpValue.TimeTicks(arcs[at++]);
                    break;
                default:
                    return values;
            }
        }

        if (at != arcs.Length) Array.Clear(values);
        return values;

        // Each arc an octet, as §7.7 writes one; an arc above 255 is not one.
        static bool Octets(ReadOnlySpan<uint> arcs, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? octets)
        {
            octets = null;
            if (arcs.ContainsAnyExceptInRange(0u, byte.MaxValue)) return false;
            octets = new byte[arcs.Length];
            for (int o = 0; o < arcs.Length; o++) octets[o] = (byte)arcs[o];
            return true;
        }
    }

    /// <summary>
    /// <b>The arcs an INDEX's values occupy</b> (RFC 2578 §7.7) — the inverse of <see cref="SplitIndex"/>, so
    /// a row is asked for by what it is rather than by arcs written out by hand.
    /// </summary>
    /// <param name="values">The INDEX values, in the clause's order, as their wire values.</param>
    /// <param name="implied">Whether the clause marked its last entry <c>IMPLIED</c>.</param>
    /// <param name="fixedLengths">Per entry, a fixed-size octet count, five for NetworkAddress, or zero for a variable length.</param>
    /// <exception cref="ArgumentException">A value is absent, or does not fit where §7.7 puts it.</exception>
    public static Oid JoinIndex(ReadOnlySpan<SnmpValue?> values, bool implied = false, ReadOnlySpan<int> fixedLengths = default)
    {
        var arcs = new List<uint>();
        for (int i = 0; i < values.Length; i++)
        {
            SnmpValue value = values[i] ?? throw new ArgumentException($"INDEX entry {i} has no value; a row is named by every entry of its INDEX", nameof(values));
            bool last = i == values.Length - 1;
            int fixedLength = i < fixedLengths.Length ? fixedLengths[i] : 0;
            switch (value.Type)
            {
                case SmiType.IpAddress:
                    if (fixedLength == 5) arcs.Add(1); // SMIv1 NetworkAddress, internet(1)
                    if (value.AsBytes().Length != 4) throw new ArgumentException("IpAddress index requires four octets", nameof(values));
                    foreach (byte octet in value.AsBytes()) arcs.Add(octet);
                    break;

                case SmiType.OctetString or SmiType.Opaque:
                    {
                        ReadOnlySpan<byte> octets = value.AsBytes();
                        if (implied && last && octets.IsEmpty) throw new ArgumentException("an IMPLIED index cannot be empty", nameof(values));
                        if (fixedLength > 0 && octets.Length != fixedLength)
                            throw new ArgumentException($"INDEX entry {i} is a fixed {fixedLength}-octet string; {octets.Length} octet(s) were given", nameof(values));
                        if (fixedLength == 0 && !(last && implied)) arcs.Add((uint)octets.Length);
                        foreach (byte octet in octets) arcs.Add(octet);
                        break;
                    }

                case SmiType.ObjectIdentifier:
                    {
                        Oid oid = value.AsOid();
                        if (!(last && implied)) arcs.Add((uint)oid.Length);
                        foreach (uint arc in oid.Arcs) arcs.Add(arc);
                        break;
                    }

                case SmiType.Integer:
                    {
                        long number = value.AsInt64();
                        if (number is < 0 or > int.MaxValue)
                            throw new ArgumentException($"INDEX entry {i} is {number}; an index integer is one non-negative arc", nameof(values));
                        arcs.Add((uint)number);
                        break;
                    }

                case SmiType.Gauge32 or SmiType.TimeTicks or SmiType.Counter32 when value.AsUInt64() <= uint.MaxValue:
                    arcs.Add((uint)value.AsUInt64());
                    break;
                default:
                    throw new ArgumentException($"invalid INDEX entry {i} of type {value.Type}", nameof(values));
            }
        }

        return Oid.Create(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(arcs));
    }

    /// <summary>
    /// Rows keyed by their INDEX values, as a compiled module's tables are: <c>snapshot.IfTable[3]</c>. A key
    /// repeated (a malformed walk) keeps the last row.
    /// </summary>
    /// <typeparam name="TKey">The INDEX, typed: one value, or a tuple of them.</typeparam>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="rows">The rows.</param>
    /// <param name="key">How a row's INDEX values are read off it.</param>
    public static IReadOnlyDictionary<TKey, TRow> Keyed<TKey, TRow>(IEnumerable<TRow> rows, Func<TRow, TKey> key)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(key);
        var keyed = new Dictionary<TKey, TRow>();
        foreach (TRow row in rows) keyed[key(row)] = row;
        return keyed;
    }

    /// <summary>A cell's OID: the column, then the row's INDEX.</summary>
    /// <param name="column">The column's OID.</param>
    /// <param name="index">The row's INDEX.</param>
    public static Oid Cell(Oid column, Oid index) => column.Concat(index);

    /// <summary>
    /// A CLR value as the wire value its syntax calls for; <see langword="null"/> for a value that is absent
    /// (a reference left <see langword="null"/>), which an agent does not serve.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="syntax">The object's base syntax.</param>
    public static SnmpValue? Write(object? value, SmiType? syntax) => value switch
    {
        null => null,
        SnmpValue raw when raw.Type == syntax || !syntax.HasValue => raw,
        SnmpValue => throw new ArgumentException($"The key requires {syntax}", nameof(value)),
        bool truth => SnmpValue.Integer(truth ? 1 : 2),                                   // TruthValue (RFC 2579 §2)
        Enum named when syntax is not SmiType.OctetString => SnmpValue.Integer(Convert.ToInt64(named, System.Globalization.CultureInfo.InvariantCulture)),
        PhysicalAddress mac => SnmpValue.OctetString(mac.GetAddressBytes()),
        // An InetAddress is an OCTET STRING of the address's own octets -- never its dotted text.
        System.Net.IPAddress address when syntax is SmiType.OctetString => SnmpValue.OctetString(address.GetAddressBytes()),
        SnmpInetAddress inet => inet.ToSnmpValue(),
        System.Net.IPAddress address => SnmpValue.IpAddress(address),
        DateTimeOffset when_ => SnmpValue.OctetString(EncodeDateAndTime(when_)),
        Counter32 c => SnmpValue.Counter32(c.Value),
        Counter64 c => SnmpValue.Counter64(c.Value),
        Gauge32 g => SnmpValue.Gauge32(g.Value),
        Unsigned32 u => SnmpValue.Gauge32(u.Value),
        Integer32 i => SnmpValue.Integer(i.Value),
        TimeTicks t => SnmpValue.TimeTicks(t.Ticks),
        Oid oid => oid.Length == 0 ? null : SnmpValue.ObjectIdentifier(oid),               // an unset OID is absent, not 0.0
        _ => SnmpValue.From(value, syntax ?? SmiType.OctetString),
    };

    /// <summary>A <see cref="DateTimeOffset"/> as the eleven octets of an SNMPv2-TC <c>DateAndTime</c>.</summary>
    /// <param name="when">The moment.</param>
    public static byte[] EncodeDateAndTime(DateTimeOffset when) => Fathom.Snmp.DateAndTime.Format(when);
}
