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

    /// <inheritdoc cref="Implements{T}(SnmpTarget)"/>
    /// <param name="node">The target node.</param>
    public static bool Implements<T>(this IFathomTargetNode node) where T : class, IMibConformance
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Target.Implements<T>();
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
