// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Frozen;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A region of the OID tree, as the collection it is.</b> It enumerates the objects beneath its root,
/// indexes them by descriptor, offers its immediate children, and narrows into another subtree — so LINQ
/// runs over the schema exactly as it runs over everything else.
/// </summary>
/// <remarks>
/// <para>
/// <b><c>Subtree</c> is the OID axis's verb, and it is deliberately not <c>Where</c>.</b> A tree narrowed by
/// an arbitrary predicate has no single root and no contiguity; a subtree is a contiguous slice of preorder,
/// since OID order <i>is</i> depth-first preorder. It is also the only narrowing the wire itself can
/// evaluate — walks, VACM views and subtree confinement are all prefix based. An agent can walk a subtree;
/// it cannot <c>Where</c>. A <c>Where</c> that returned a subtree would be lying about what it produced.
/// </para>
/// <para>
/// It is a view, not a copy: the nodes stay in the MIB's one sorted array and a subtree is a range over it.
/// </para>
/// </remarks>
public sealed class MibSubtree : IReadOnlyCollection<MibNode>
{
    private readonly SnmpMib _mib;
    private readonly Lazy<MibNode[]> _nodes;

    internal MibSubtree(SnmpMib mib, Oid root)
    {
        _mib = mib;
        Root = root;
        _nodes = new Lazy<MibNode[]>(() => [.. mib.Under(root)]);
    }

    /// <summary>Where this region is rooted.</summary>
    public Oid Root { get; }

    /// <summary>The node at the root, if a module defines one there.</summary>
    public MibNode? Node => _mib.Find(Root) is { } found && found.Oid.Equals(Root) ? found : null;

    /// <summary>How many objects are at or beneath the root.</summary>
    public int Count => _nodes.Value.Length;

    /// <summary>
    /// The regions one arc below this one — how a browser descends a level at a time, and how a caller
    /// enumerates a table's columns without knowing their names.
    /// </summary>
    public IEnumerable<MibSubtree> Children =>
        _nodes.Value
            .Where(node => node.Oid.Length == Root.Length + 1)
            .Select(node => new MibSubtree(_mib, node.Oid));

    /// <summary>The object called <paramref name="name"/> within this region.</summary>
    /// <param name="name">The descriptor.</param>
    public MibNode this[string name] =>
        Find(name) ?? throw new KeyNotFoundException($"no object named '{name}' beneath {Root}");

    /// <summary>The object called <paramref name="name"/> within this region, if there is one.</summary>
    /// <param name="name">The descriptor.</param>
    public MibNode? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _mib.Find(name) is { } node && node.Oid.StartsWith(Root) ? node : null;
    }

    /// <summary>The region beneath <paramref name="nameOrOid"/>, which must be within this one.</summary>
    /// <param name="nameOrOid">A descriptor or a dotted OID.</param>
    public MibSubtree Subtree(string nameOrOid) => _mib.Subtree(nameOrOid);

    /// <summary>The region beneath <paramref name="root"/>.</summary>
    /// <param name="root">Where to root it.</param>
    public MibSubtree Subtree(Oid root) => new(_mib, root);

    /// <inheritdoc/>
    public IEnumerator<MibNode> GetEnumerator() => ((IEnumerable<MibNode>)_nodes.Value).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public override string ToString() => $"{Node?.Name ?? Root.ToString()} ({Count} object(s))";
}

/// <summary>
/// One RFC 2578 §3 information module — the objects it registers, addressed by descriptor. The middle rung
/// of provider → module → node, which is how "what does IF-MIB actually define" is answerable.
/// </summary>
public sealed class MibModule : IReadOnlyCollection<MibNode>
{
    private readonly MibNode[] _nodes;
    private readonly FrozenDictionary<string, MibNode> _byName;

    /// <summary>Create a module.</summary>
    /// <param name="name">Its name, e.g. <c>IF-MIB</c>.</param>
    /// <param name="nodes">What it defines.</param>
    public MibModule(string name, IEnumerable<MibNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        Name = name ?? throw new ArgumentNullException(nameof(name));
        _nodes = [.. nodes.Order()];
        _byName = _nodes.DistinctBy(node => node.Name, StringComparer.Ordinal)
            .ToFrozenDictionary(node => node.Name, StringComparer.Ordinal);

        Identity = _nodes.FirstOrDefault(node => node.Kind is MibNodeKind.ModuleIdentity);
    }

    /// <summary>The module's name.</summary>
    public string Name { get; }

    /// <summary>Its MODULE-IDENTITY node, if it declares one.</summary>
    public MibNode? Identity { get; }

    /// <summary>How many objects it defines.</summary>
    public int Count => _nodes.Length;

    /// <summary>The object called <paramref name="name"/>.</summary>
    /// <param name="name">The descriptor.</param>
    public MibNode this[string name] =>
        Find(name) ?? throw new KeyNotFoundException($"'{Name}' defines no object named '{name}'");

    /// <summary>The object called <paramref name="name"/>, if it defines one.</summary>
    /// <param name="name">The descriptor.</param>
    public MibNode? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _byName.GetValueOrDefault(name);
    }

    /// <inheritdoc/>
    public IEnumerator<MibNode> GetEnumerator() => ((IEnumerable<MibNode>)_nodes).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({Count} node(s))";
}
