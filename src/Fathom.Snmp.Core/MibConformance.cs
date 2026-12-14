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
/// <see cref="MibConformances.Implements{T}(IFathomTargetNode)"/> asks a device about, and what
/// <see cref="MibConformances.TryAs{T}(IFathomTargetNode, out T)"/> mints.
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
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type client,
    params string[] members) : Attribute
{
    /// <summary>The group's or compliance's descriptor.</summary>
    public string Name { get; } = name;

    /// <summary>Its registration: what a device's <c>sysORTable</c> lists when it claims it.</summary>
    public Oid Oid { get; } = Oid.Parse(oid);

    /// <summary>The module that defines it.</summary>
    public string Module { get; } = module;

    /// <summary>The module's generated client.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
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
        return target.Identity is { } identity && Claims(identity, Of<T>(), SnmpMib.Default);
    }

    /// <summary>
    /// Whether the device implements <typeparamref name="T"/>: what it claimed when it was identified, as
    /// <see cref="Implements{T}(SnmpTarget)"/> reads it, or what it has answered since. A group a node's reads have had
    /// an object of answered is one the device implements, and a compliance is implemented once every group it mandates
    /// is, so a device whose <c>sysORTable</c> is empty is learned from the reads the tree already makes.
    /// </summary>
    /// <typeparam name="T">A generated conformance interface: <c>IfMib.IIfGeneralInformationGroup</c>.</typeparam>
    /// <param name="node">The target node.</param>
    public static bool Implements<T>(this IFathomTargetNode node) where T : class, IMibConformance
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Target.Implements<T>()) return true;
        while (node is FathomDecoratedTargetNode decorated) node = decorated.Undecorated;
        return node is FathomTargetNode { Answered: { } answered } && Answers(answered, Of<T>(), SnmpMib.Default);
    }

    // A group is answered for once any object it collects has been; a compliance once every object group it mandates
    // is. A notification group is sent, never read, so reads cannot answer for it and it does not hold a compliance back.
    private static bool Answers(SnmpAnsweredObjects answered, MibConformanceAttribute stated, SnmpMib mib)
    {
        if (mib.Find(stated.Oid) is not { Kind: MibNodeKind.ModuleCompliance }) return stated.Members.Any(answered.Contains);
        MibNode[] groups = [.. stated.Members.Select(mib.Find).OfType<MibNode>().Where(group => group.Kind is MibNodeKind.ObjectGroup)];
        return groups.Length > 0 && groups.All(group => group.Members.Any(answered.Contains));
    }

    /// <summary>
    /// The module's client for this target as <typeparamref name="T"/>, over the node's own channel, when the device
    /// implements it; otherwise <see langword="false"/>, and nothing is minted. The client borrows the channel, so
    /// disposing it leaves the node's wire open, as <see cref="MibClients.GetClient{TClient}(IFathomTargetNode)"/> does.
    /// </summary>
    /// <typeparam name="T">A generated conformance interface.</typeparam>
    /// <param name="node">The target node.</param>
    /// <param name="conformance">The client, as the interface.</param>
    [UnconditionalSuppressMessage("Trimming", "IL2072",
        Justification = "MibConformanceAttribute.Client keeps the client's public constructors, which is all this calls")]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the lent channel becomes the client's inner channel, which the client disposes; disposing a lent channel closes nothing")]
    public static bool TryAs<T>(this IFathomTargetNode node, [NotNullWhen(true)] out T? conformance) where T : class, IMibConformance
    {
        conformance = null;
        if (!node.Implements<T>()) return false;
        conformance = (T)Activator.CreateInstance(Of<T>().Client, MibClients.Lend(node))!;
        return true;
    }

    // A device claims a group when sysORTable registers it, the module's own identity, or a compliance that mandates
    // it -- the compliance found in the corpus, so one whose interface was never generated still counts. A compliance
    // claims only what it mandates: the module it belongs to is not every group in it.
    private static bool Claims(SnmpDeviceIdentity identity, MibConformanceAttribute stated, SnmpMib mib)
    {
        foreach ((Oid id, string _) in identity.Capabilities)
        {
            if (id == stated.Oid) return true;
            switch (mib.Find(id))
            {
                case { Kind: MibNodeKind.ModuleIdentity } module when string.Equals(module.Module, stated.Module, StringComparison.Ordinal):
                    return true;
                case { Kind: MibNodeKind.ModuleCompliance } compliance when compliance.Members.Contains(stated.Name, StringComparer.Ordinal)
                    || (stated.Members.Count > 0 && stated.Members.All(group => compliance.Members.Contains(group, StringComparer.Ordinal))):
                    return true;
            }
        }

        return false;
    }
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

    /// <summary>Note a sample: a value for an object type the MIB defines is that object answered.</summary>
    /// <param name="sample">The sample, named.</param>
    public SnmpVariableSample Note(SnmpVariableSample sample)
    {
        if (sample is { Failure: null, Definition: { Kind: MibNodeKind.Scalar or MibNodeKind.Column } definition } && !sample.Value.IsException)
            _objects.TryAdd(definition.Name, 0);
        return sample;
    }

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

    private sealed class Queryable(ISnmpQueryable inner, SnmpAnsweredObjects answered) : ISnmpQueryable
    {
        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => inner.GetAsync(objects, cancellationToken).Select(answered.Note);

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => inner.WalkAsync(root, cancellationToken).Select(answered.Note);
    }
}
