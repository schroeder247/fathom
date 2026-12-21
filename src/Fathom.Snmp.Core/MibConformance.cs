// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What an implementation answers for (RFC 2580), as a C# interface.</b> The MIB compiler emits one interface per
/// OBJECT-GROUP and NOTIFICATION-GROUP, whose members are the module client's reads of the group's objects, and one
/// per MODULE-COMPLIANCE, which inherits the groups it mandates. A module's <c>Client</c> implements them all, so a
/// device read through it is what it implements, and a selection names the interface
/// (<c>node.Implements&lt;IfMib.IIfCompliance3&gt;()</c>).
/// </summary>
[SuppressMessage("Design", "CA1040:Avoid empty interfaces",
    Justification = "the conformance a generated interface states is its type: the constraint every Implements<T> and TryAs<T> takes")]
public interface IMibConformance;

/// <summary>
/// <b>Which group or compliance a generated conformance interface is</b>, and which module client implements it: what
/// <c>node.Implements&lt;T&gt;()</c> asks a device about, and what
/// <c>node.TryAs&lt;T&gt;(out T)</c> mints.
/// </summary>
/// <param name="name">The group's or compliance's descriptor: <c>ifGeneralInformationGroup</c>.</param>
/// <param name="oid">Its registration, dotted.</param>
/// <param name="module">The module that defines it.</param>
/// <param name="client">The module's generated client, which implements the interface.</param>
/// <param name="members">What it names: a group's objects, a compliance's mandatory groups.</param>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class MibConformanceAttribute(
    string name,
    [SuppressMessage("Design", "CA1019:Define accessors for attribute arguments", Justification = "exposed parsed, as Oid")] string oid,
    string module,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] Type client,
    params string[] members) : Attribute
{
    /// <summary>The group's or compliance's descriptor.</summary>
    public string Name { get; } = name;

    /// <summary>Its registration: what a device's <c>sysORTable</c> lists when it claims it.</summary>
    public Oid Oid { get; } = Oid.Parse(oid);

    /// <summary>The module that defines it.</summary>
    public string Module { get; } = module;

    /// <summary>The module's generated client.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)]
    public Type Client { get; } = client;

    /// <summary>What it names: a group's objects, a compliance's mandatory groups.</summary>
    public IReadOnlyList<string> Members { get; } = members;
}

/// <summary>
/// <b>What a device implements, asked by type.</b> A device says what it implements when the tree first identifies it
/// (<c>sysORTable</c>, RFC 3418): the modules it lists, and the groups and compliances it registers. That answer is on
/// the target already, so asking is free: <c>node.Implements&lt;IfMib.IIfCompliance3&gt;()</c> reads it, and
/// <c>node.TryAs&lt;IfMib.IIfGeneralInformationGroup&gt;(out var interfaces)</c> hands back the module's client as that
/// interface, over the node's own channel, only when the device implements it.
/// </summary>
public static class MibConformances
{
    private static readonly ConcurrentDictionary<Type, MibConformanceAttribute> Stated = new();

    /// <summary>The group or compliance <typeparamref name="T"/> is, as its generated attribute states.</summary>
    /// <typeparam name="T">A generated conformance interface.</typeparam>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> is not one the MIB compiler generated.</exception>
    public static MibConformanceAttribute Of<T>() where T : class, IMibConformance
        => Stated.GetOrAdd(typeof(T), static type => type.GetCustomAttribute<MibConformanceAttribute>()
            ?? throw new InvalidOperationException($"{type.Name} states no group or compliance: only an interface the MIB compiler generated does"));

    /// <summary>
    /// Whether the device claims <typeparamref name="T"/>: its <c>sysORTable</c> registers the group or compliance itself,
    /// a compliance that mandates it, or the identity of the module that defines it. False until the device has been
    /// identified.
    /// </summary>
    /// <typeparam name="T">A generated conformance interface: <c>IfMib.IIfGeneralInformationGroup</c>.</typeparam>
    /// <param name="target">The device.</param>
    public static bool Implements<T>(this SnmpTarget target) where T : class, IMibConformance
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Identity is not { } identity) return false;
        MibConformanceAttribute stated = Of<T>();
        if (identity.Conformance.Contains(stated.Name)) return true;

        // What the device listed, read against the module that states T (beta MIB-004): a vendor's compliance in its
        // sysORTable claims its groups although the context's MIB was never given the vendor's module.
        SnmpMib own = Own(stated);
        var claimed = System.Collections.Immutable.ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach ((Oid id, _) in identity.Capabilities)
            if (own.Find(id) is { } node) SnmpIdentification.Claimed(node, own, claimed);
        return claimed.Contains(stated.Name);
    }

    // A group is answered for once any object it collects has been; a compliance once every object group it mandates
    // is. A notification group is sent, never read, so reads cannot answer for it and it does not hold a compliance back.
    // Judged by the module that states it, then the SDK's own corpus (beta MIB-005: a vendor compliance was looked up in
    // SnmpMib.Default alone, found as nothing, and never learned), with what was answered unnamed named by that module.
    internal static bool Answers(SnmpAnsweredObjects answered, MibConformanceAttribute stated)
    {
        SnmpMib own = Own(stated);
        MibNode? Find(string name) => own.Find(name) ?? SnmpMib.Default.Find(name);
        HashSet<string> named = answered.Named(own);
        bool Answered(string member) => answered.Contains(member) || named.Contains(member);

        if (Find(stated.Name) is not { Kind: MibNodeKind.ModuleCompliance }) return stated.Members.Any(Answered);
        MibNode[] groups = [.. stated.Members.Select(Find).OfType<MibNode>().Where(group => group.Kind is MibNodeKind.ObjectGroup)];
        return groups.Length > 0 && groups.All(group => group.Members.Any(Answered));
    }

    private static readonly ConcurrentDictionary<Type, SnmpMib> Modules = new();

    // The module that states a conformance, as its own nodes: what its generated client says it reads.
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The client type is the attribute's, annotated to keep its public properties; Definition is one the emitter always writes.")]
    private static SnmpMib Own(MibConformanceAttribute stated)
        => Modules.GetOrAdd(stated.Client, static client =>
            new SnmpMib(client.GetProperty("Definition", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as MibModuleReference ?? (IEnumerable<MibNode>)[]));
}

/// <summary>
/// <b>What a device has answered for</b>, by object: kept by its target node as its reads pass, so the groups a device
/// implements are learned from the reads the SDK already makes, also from a device whose <c>sysORTable</c> says nothing.
/// One set add per object the first time it answers; after that a lookup.
/// </summary>
internal sealed class SnmpAnsweredObjects
{
    private readonly ConcurrentDictionary<string, byte> _objects = new(StringComparer.Ordinal);

    /// <summary>Whether the device has answered <paramref name="name"/> with a value.</summary>
    /// <param name="name">The object's descriptor.</param>
    public bool Contains(string name) => _objects.ContainsKey(name);

    // What answered and the node's MIB could not name as an object type -- a vendor module's objects, read before (or without) the context
    // being given the module -- by the instance less its last arc: the object itself for a scalar, and one entry per column
    // for a table with a single-arc index, rather than one per row.
    private readonly ConcurrentDictionary<Oid, byte> _unnamed = new();

    /// <summary>Note a sample: a value for an object type the MIB defines is that object answered.</summary>
    /// <param name="sample">The sample, named.</param>
    public SnmpVariableSample Note(SnmpVariableSample sample)
    {
        if (sample.Failure is not null || sample.Value.IsException) return sample;
        if (sample.Definition is { Kind: MibNodeKind.Scalar or MibNodeKind.Column } definition) _objects.TryAdd(definition.Name, 0);
        else if (sample.Object.Oid.Length > 1) _unnamed.TryAdd(sample.Object.Oid[..^1], 0);   // named by nothing, or only by a node above it
        return sample;
    }

    /// <summary>The objects answered unnamed that <paramref name="mib"/> names.</summary>
    /// <param name="mib">A module's own nodes.</param>
    public HashSet<string> Named(SnmpMib mib)
        => [.. _unnamed.Keys.Select(mib.Find).OfType<MibNode>().Where(node => node.Kind is MibNodeKind.Scalar or MibNodeKind.Column).Select(node => node.Name)];

    /// <summary>Reads through <paramref name="source"/>, noted here; a channel stays a channel.</summary>
    /// <param name="source">What the node reads through, already naming by its MIB.</param>
    public ISnmpQueryable Over(ISnmpQueryable source) => source switch
    {
        ISnmpChannel channel => new Channel(channel, this),
        _ => new Queryable(source, this),
    };

    private sealed class Channel(ISnmpChannel inner, SnmpAnsweredObjects answered) : SnmpChannelDecorator(inner)
    {
        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => Inner.GetAsync(objects, cancellationToken).Select(answered.Note);

        public override IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => Inner.WalkAsync(root, cancellationToken).Select(answered.Note);

        public override IAsyncEnumerable<SnmpVariableSample> GetNextAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => Inner.GetNextAsync(objects, cancellationToken).Select(answered.Note);

        public override IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
            => Inner.GetBulkAsync(objects, nonRepeaters, maxRepetitions, cancellationToken).Select(answered.Note);
    }

    private sealed class Queryable(ISnmpQueryable inner, SnmpAnsweredObjects answered) : ISnmpQueryable, IFathomCircuit
    {
        public FathomCircuit Circuit => (inner as IFathomCircuit)?.Circuit ?? FathomCircuit.None;

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => inner.GetAsync(objects, cancellationToken).Select(answered.Note);

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => inner.WalkAsync(root, cancellationToken).Select(answered.Note);
    }
}
