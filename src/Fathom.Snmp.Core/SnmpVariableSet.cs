// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using System.Collections;
using System.Collections.Frozen;
using Fathom.Snmp;

namespace Fathom;

/// <summary>One variable of one device at one instant, with the name its OID resolves to.</summary>
/// <param name="Oid">Where it lives.</param>
/// <param name="Name">What it is called, e.g. <c>ifInOctets.3</c>.</param>
/// <param name="Value">What it said.</param>
public readonly record struct SnmpVariableEntry(Oid Oid, string Name, SnmpValue Value)
    : IComparable<SnmpVariableEntry>, IComparisonOperators<SnmpVariableEntry, SnmpVariableEntry, bool>
{
    /// <summary>Order by OID, so a sequence of these sorts into tree order.</summary>
    /// <param name="other">The entry to compare against.</param>
    public int CompareTo(SnmpVariableEntry other) => Oid.CompareTo(other.Oid);

    /// <summary>Tree order, by OID.</summary>
    public static bool operator <(SnmpVariableEntry left, SnmpVariableEntry right) => left.CompareTo(right) < 0;
    /// <summary>Tree order, by OID.</summary>
    public static bool operator >(SnmpVariableEntry left, SnmpVariableEntry right) => left.CompareTo(right) > 0;
    /// <summary>Tree order, by OID.</summary>
    public static bool operator <=(SnmpVariableEntry left, SnmpVariableEntry right) => left.CompareTo(right) <= 0;
    /// <summary>Tree order, by OID.</summary>
    public static bool operator >=(SnmpVariableEntry left, SnmpVariableEntry right) => left.CompareTo(right) >= 0;

    /// <summary>This entry's value as <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">What to read it as.</typeparam>
    public T As<T>() => Value.As<T>();

    /// <inheritdoc/>
    public override string ToString() => $"{Name} = {Value}";
}

/// <summary>One variable that changed between two instants.</summary>
/// <param name="Oid">Where it lives.</param>
/// <param name="Name">What it is called.</param>
/// <param name="From">What it was.</param>
/// <param name="To">What it is now.</param>
public readonly record struct SnmpVariableDelta(Oid Oid, string Name, SnmpValue From, SnmpValue To)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Name}: {From} → {To}";
}

/// <summary>What changed between two instants of one device.</summary>
/// <param name="Added">Variables the later instant has and the earlier did not.</param>
/// <param name="Removed">Variables the earlier instant had and the later does not.</param>
/// <param name="Changed">Variables both have, with different values.</param>
public sealed record SnmpVariableDiff(
    IReadOnlyList<SnmpVariableEntry> Added,
    IReadOnlyList<SnmpVariableEntry> Removed,
    IReadOnlyList<SnmpVariableDelta> Changed)
{
    /// <summary>Whether nothing changed at all.</summary>
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0;
}

/// <summary>
/// <b>A device's variables as an ordinary object.</b> One target at one instant: a dictionary you index by
/// OID or by name, narrow by subtree, and compare with another instant.
/// </summary>
/// <remarks>
/// <para>
/// This is what a stream is not. It spans <i>oid, at one (target, instant)</i> — the time axis is already
/// spent — so it is a collection rather than an <see cref="IAsyncEnumerable{T}"/>, and the verb that narrows
/// it is <c>Subtree</c> rather than <c>Where</c>: it is a region of the OID tree, and a region has a root.
/// </para>
/// <para>
/// Immutable, because a snapshot of an instant that can be edited is not a snapshot. The SDK this replaces
/// held mutable state behind a lock here; a materialised stream needs neither.
/// </para>
/// </remarks>
public sealed partial class SnmpVariableSet : IReadOnlyDictionary<Oid, SnmpValue>
{
    private readonly FrozenDictionary<Oid, SnmpValue> _values;                 // lookup
    private readonly Lazy<KeyValuePair<Oid, SnmpValue>[]> _ordered;              // enumeration: the region in tree order
    private readonly Lazy<SnmpVariableEntry[]> _entries;

    private static readonly IComparer<KeyValuePair<Oid, SnmpValue>> ByOid = Comparer<KeyValuePair<Oid, SnmpValue>>.Create((a, b) => a.Key.CompareTo(b.Key));

    private SnmpVariableSet(FrozenDictionary<Oid, SnmpValue> values, SnmpMib mib, SnmpTarget? target, Exception? failure = null)
    {
        _values = values;
        Failure = failure;
        // A frozen dictionary answers a key; it does not keep one order. The set is a preorder region of the tree, so it
        // enumerates as one, sorted once on first use -- and a subtree is then a range of it, found by binary search.
        _ordered = new Lazy<KeyValuePair<Oid, SnmpValue>[]>(() => [.. values.Order(ByOid)]);
        Mib = mib;
        Target = target;
        _entries = new Lazy<SnmpVariableEntry[]>(() =>
        [
            .. values
                .Select(entry => new SnmpVariableEntry(entry.Key, mib.Describe(entry.Key), entry.Value))
                .Order(),
        ]);
    }

    /// <summary>An empty set.</summary>
    /// <param name="mib">How its OIDs are named.</param>
    /// <param name="target">Whose variables it holds.</param>
    public static SnmpVariableSet Empty(SnmpMib? mib = null, SnmpTarget? target = null)
        => new(FrozenDictionary<Oid, SnmpValue>.Empty, mib ?? SnmpMib.Default, target);

    /// <summary>The set a sequence of samples describes.</summary>
    /// <remarks>
    /// A later sample of one OID replaces an earlier one, so a stream folds into the latest state. A failure is not a
    /// value: it is kept as the set's <see cref="Failure"/>, and the values read before it stand.
    /// </remarks>
    /// <param name="samples">What was read.</param>
    /// <param name="mib">How to name the OIDs.</param>
    /// <param name="target">Whose variables these are.</param>
    public static SnmpVariableSet From(
        IEnumerable<SnmpVariableSample> samples, SnmpMib? mib = null, SnmpTarget? target = null)
    {
        ArgumentNullException.ThrowIfNull(samples);

        mib ??= SnmpMib.Default;

        var values = new Dictionary<Oid, SnmpValue>();
        Exception? failure = null;
        foreach (SnmpVariableSample sample in samples)
        {
            failure ??= sample.Failure;
            if (sample.Failure is null) values[sample.Object.Oid] = sample.Value;
        }

        return new SnmpVariableSet(values.ToFrozenDictionary(), mib, target, failure);
    }


    /// <summary>The set a sequence of varbinds describes.</summary>
    /// <param name="varbinds">What was read.</param>
    /// <param name="mib">How to name the OIDs.</param>
    /// <param name="target">Whose variables these are.</param>
    public static SnmpVariableSet From(
        IEnumerable<Varbind> varbinds, SnmpMib? mib = null, SnmpTarget? target = null)
    {
        ArgumentNullException.ThrowIfNull(varbinds);
        return new SnmpVariableSet(
            varbinds.ToFrozenDictionary(v => v.Oid, v => v.Value), mib ?? SnmpMib.Default, target);
    }

    /// <summary>
    /// The set a list of typed rows describes — what an agent serving those rows answers. The same record that
    /// was bound from a device stands in for one: <c>SnmpVariableSet.From(rows).Serve(endpoint)</c>.
    /// </summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="rows">The rows.</param>
    /// <param name="mib">How to name the OIDs.</param>
    /// <param name="target">Whose variables these are.</param>
    public static SnmpVariableSet From<TRow>(IEnumerable<TRow> rows, SnmpMib? mib = null, SnmpTarget? target = null)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(rows);
        return From(rows.SelectMany(row => row.ToVarbinds()), mib, target);
    }

    /// <summary>The set a typed group describes — what an agent serving it answers.</summary>
    /// <typeparam name="TGroup">The group type.</typeparam>
    /// <param name="group">The group.</param>
    /// <param name="mib">How to name the OIDs.</param>
    /// <param name="target">Whose variables these are.</param>
    public static SnmpVariableSet From<TGroup>(TGroup group, SnmpMib? mib = null, SnmpTarget? target = null)
        where TGroup : IMibGroup<TGroup>
    {
        ArgumentNullException.ThrowIfNull(group);
        return From(group.ToVarbinds(), mib, target);
    }

    /// <summary>These variables and more: the union, the newcomers winning where both say something.</summary>
    /// <param name="more">What to add.</param>
    public SnmpVariableSet With(SnmpVariableSet more)
    {
        ArgumentNullException.ThrowIfNull(more);
        var values = new Dictionary<Oid, SnmpValue>(_values);
        foreach ((Oid oid, SnmpValue value) in more._values) values[oid] = value;
        return new SnmpVariableSet(values.ToFrozenDictionary(), Mib, Target ?? more.Target, Failure ?? more.Failure);
    }

    /// <summary>Whose variables these are, when it is known.</summary>
    public SnmpTarget? Target { get; }

    /// <summary>
    /// Why this set is not the whole answer, when it is not: the failure of the read that asked its target -- a timeout,
    /// an open breaker -- after whatever the set holds. <see langword="null"/> when the target answered.
    /// </summary>
    /// <remarks>
    /// A scope's snapshot gives every target a set, and a set made from a read that failed is empty or partial: this says
    /// why, so it neither holds a NULL posing as each value it asked for nor reads like a device with nothing to say
    /// (PHILOSOPHY-APPLIED §7.3).
    /// </remarks>
    public Exception? Failure { get; }

    /// <summary>How this set's OIDs are named.</summary>
    public SnmpMib Mib { get; }

    /// <summary>How many variables it holds.</summary>
    public int Count => _values.Count;

    /// <summary>Every variable, in tree order, with its name.</summary>
    public IReadOnlyList<SnmpVariableEntry> Entries => _entries.Value;

    /// <summary>The value at <paramref name="key"/>.</summary>
    /// <param name="key">The OID.</param>
    public SnmpValue this[Oid key] => _values[key];

    /// <summary>The value of the object called <paramref name="nameOrOid"/>.</summary>
    /// <param name="nameOrOid">A MIB name — a scalar's bare, or with its instance — or a dotted OID.</param>
    public SnmpValue this[string nameOrOid] =>
        TryGetValue(nameOrOid, out SnmpValue value)
            ? value
            : throw new KeyNotFoundException($"'{nameOrOid}' is not in this variable set");

    /// <summary>The value of the object called <paramref name="nameOrOid"/>, if it is here.</summary>
    /// <remarks>
    /// A scalar's name finds its one instance, as a read of the name asked for it: <c>set["sysName"]</c> is
    /// <c>sysName.0</c>, so a read by name is looked up by the same name (RFC 2578 §7.1.12).
    /// </remarks>
    /// <param name="nameOrOid">A MIB name — a scalar's bare, or with its instance — or a dotted OID.</param>
    /// <param name="value">What was found.</param>
    public bool TryGetValue(string nameOrOid, out SnmpValue value)
    {
        ArgumentNullException.ThrowIfNull(nameOrOid);

        if (Mib.TryResolve(nameOrOid, out Oid oid))
        {
            if (_values.TryGetValue(oid, out value)) return true;
            Oid instance = Mib.Instance(new SnmpObjectReference(oid)).Oid;                  // a scalar's name: its one instance
            if (instance != oid) return _values.TryGetValue(instance, out value);
        }

        value = default;
        return false;
    }

    /// <summary>The value of <paramref name="nameOrOid"/> as <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">What to read it as.</typeparam>
    /// <param name="nameOrOid">A MIB name — a scalar's bare, or with its instance — or a dotted OID.</param>
    /// <exception cref="SnmpNoSuchObjectException">The agent answered that it holds no value there; <see cref="TryGet{T}"/> says so without throwing.</exception>
    public T Get<T>(string nameOrOid)
    {
        SnmpValue value = this[nameOrOid];
        return value.IsException
            ? throw new SnmpNoSuchObjectException(nameOrOid, Mib.Resolve(nameOrOid).Oid, value.Type)
            : value.As<T>();
    }

    /// <summary>The value of <paramref name="nameOrOid"/> as <typeparamref name="T"/>, if it is here and the agent held one: an exception value (<c>noSuchInstance</c>) is not found.</summary>
    /// <typeparam name="T">What to read it as.</typeparam>
    /// <param name="nameOrOid">A MIB name — a scalar's bare, or with its instance — or a dotted OID.</param>
    /// <param name="value">What was found.</param>
    public bool TryGet<T>(string nameOrOid, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value)
    {
        if (TryGetValue(nameOrOid, out SnmpValue found) && !found.IsException)
        {
            value = found.As<T>();
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// The part of this set at or beneath <paramref name="branch"/> — a variable set, so every verb survives
    /// and it narrows again.
    /// </summary>
    /// <param name="branch">A MIB name or dotted OID.</param>
    public SnmpVariableSet Subtree(SnmpObjectReference branch)
    {
        Oid root = Mib.Resolve(branch).Oid;
        KeyValuePair<Oid, SnmpValue>[] ordered = _ordered.Value;
        int first = Array.BinarySearch(ordered, new KeyValuePair<Oid, SnmpValue>(root, default), ByOid);
        if (first < 0) first = ~first;                                            // a region begins at its root, or just after
        int end = first;
        while (end < ordered.Length && ordered[end].Key.StartsWith(root)) end++;  // and is contiguous in tree order

        return new SnmpVariableSet(ordered.AsSpan(first, end - first).ToArray().ToFrozenDictionary(), Mib, Target, Failure);
    }

    /// <summary>What changed between this instant and <paramref name="later"/>.</summary>
    /// <param name="later">The other instant.</param>
    public SnmpVariableDiff Diff(SnmpVariableSet later)
    {
        ArgumentNullException.ThrowIfNull(later);

        return new SnmpVariableDiff(
            [.. later.Entries.Where(entry => !_values.ContainsKey(entry.Oid))],
            [.. Entries.Where(entry => !later._values.ContainsKey(entry.Oid))],
            [
                .. Entries
                    .Where(entry => later._values.TryGetValue(entry.Oid, out SnmpValue now) && !now.Equals(entry.Value))
                    .Select(entry => new SnmpVariableDelta(
                        entry.Oid, entry.Name, entry.Value, later._values[entry.Oid])),
            ]);
    }

    /// <summary>This set keyed by name rather than OID — what a serializer or a template wants.</summary>
    public IReadOnlyDictionary<string, SnmpValue> ToNameDictionary()
        => Entries.ToFrozenDictionary(entry => entry.Name, entry => entry.Value, StringComparer.Ordinal);

    /// <inheritdoc/>
    public IEnumerable<Oid> Keys => _ordered.Value.Select(pair => pair.Key);

    /// <inheritdoc/>
    public IEnumerable<SnmpValue> Values => _ordered.Value.Select(pair => pair.Value);

    /// <inheritdoc/>
    public bool ContainsKey(Oid key) => _values.ContainsKey(key);

    /// <inheritdoc/>
    public bool TryGetValue(Oid key, out SnmpValue value) => _values.TryGetValue(key, out value);

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<Oid, SnmpValue>> GetEnumerator() => ((IEnumerable<KeyValuePair<Oid, SnmpValue>>)_ordered.Value).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public override string ToString() => $"{Target?.Name ?? "?"} ({Count} variable(s))";
}

/// <summary>
/// One variable set per target, addressed by the name the operator knows. What a wide read of a scope
/// materialises into — <i>target × oid, at now</i>.
/// </summary>
public sealed class SnmpVariableSetCollection : IReadOnlyList<SnmpVariableSet>
{
    private readonly SnmpVariableSet[] _sets;

    internal SnmpVariableSetCollection(SnmpVariableSet[] sets) => _sets = sets;

    /// <summary>How many targets were read.</summary>
    public int Count => _sets.Length;

    /// <summary>The set at <paramref name="index"/>.</summary>
    /// <param name="index">The position.</param>
    public SnmpVariableSet this[int index] => _sets[index];

    /// <summary>The set the target called <paramref name="target"/> answered with; <see cref="TryGetValue"/> is the soft path.</summary>
    /// <param name="target">The target's name.</param>
    /// <exception cref="KeyNotFoundException">No target of that name was read.</exception>
    public SnmpVariableSet this[string target] =>
        TryGetValue(target, out SnmpVariableSet? set) ? set : throw new KeyNotFoundException($"no target named '{target}' was read");

    /// <summary>The set the target called <paramref name="target"/> answered with, if it was read.</summary>
    /// <param name="target">The target's name.</param>
    /// <param name="set">Its set.</param>
    public bool TryGetValue(string target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SnmpVariableSet? set)
    {
        set = _sets.FirstOrDefault(candidate => string.Equals(candidate.Target?.Name, target, StringComparison.OrdinalIgnoreCase));
        return set is not null;
    }

    /// <summary>
    /// Each target's set narrowed to <paramref name="branch"/>, as <see cref="SnmpVariableSet.Subtree"/> narrows one: the
    /// collection answers what its sets answer, and narrows again.
    /// </summary>
    /// <param name="branch">A MIB name or dotted OID.</param>
    public SnmpVariableSetCollection Subtree(SnmpObjectReference branch) => new([.. _sets.Select(set => set.Subtree(branch))]);

    /// <summary>The one set, when a read was expected to reach exactly one target.</summary>
    public SnmpVariableSet One => _sets.Length == 1
        ? _sets[0]
        : throw new InvalidOperationException($"{_sets.Length} targets answered; One expects exactly one");

    /// <inheritdoc/>
    public IEnumerator<SnmpVariableSet> GetEnumerator() => ((IEnumerable<SnmpVariableSet>)_sets).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
