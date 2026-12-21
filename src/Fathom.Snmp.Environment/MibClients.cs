// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom;

/// <summary>
/// <b>Module clients, minted where a device is</b>: by a target in the tree
/// (<c>environments.Targets["fan-1"].GetClient&lt;AcmeFanMib.Client&gt;()</c>, as Azure's
/// <c>BlobContainerClient.GetBlobClient(name)</c> mints a child), or by the channel factory for a profile
/// (<c>factory.Create&lt;AcmeFanMib.Client&gt;("bench")</c>, <c>GrpcClientFactory.CreateClient&lt;T&gt;(name)</c>'s place).
/// </summary>
public static class MibClients
{
    /// <summary>
    /// The client of <typeparamref name="TClient"/>'s module for this target, over the target's own channel — its settled
    /// reach, its policies, its environment's sockets. The client borrows the channel, as an Azure sub-client shares its
    /// parent's pipeline: disposing the client leaves the wire the node polls over.
    /// </summary>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="node">The target.</param>
    /// <exception cref="NotSupportedException">The node reaches its device through something that is not a channel.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the lent channel becomes the client's inner channel, which the client disposes; disposing a lent channel closes nothing")]
    public static TClient GetClient<TClient>(this IFathomTargetNode node)
        where TClient : ISnmpChannel, IMibClient<TClient>
        => TClient.Create(Lend(node));

    /// <summary>
    /// A target node's own channel, lent: reads go over the node's wire, and disposing what is lent closes nothing. What a
    /// module client minted by the node reads through, and what <c>[FromKeyedServices("core-1")] ISnmpChannel</c> is for a
    /// target in the tree — a container scope disposes what it resolved, and must not close the tree's wire.
    /// </summary>
    /// <param name="node">The target.</param>
    /// <exception cref="NotSupportedException">The node reaches its device through something that is not a channel.</exception>
    internal static ISnmpChannel Lend(IFathomTargetNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        while (node is FathomDecoratedTargetNode decorated) node = decorated.Undecorated;
        ISnmpChannel wire = (node as FathomTargetNode)?.Wire
            ?? throw new NotSupportedException($"'{node.Name}' reaches its device through something that is not a channel, so it has no channel to lend");
        return new Lent(wire);
    }

    // A channel the client reads through and leaves to its owner to close.
    private sealed class Lent(ISnmpChannel owned) : SnmpChannelDecorator(owned)
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2215:Dispose methods should call base class dispose",
            Justification = "the base disposes the inner channel, which is exactly what a lent channel must not do: its owner, the node, closes it")]
        public override ValueTask DisposeAsync()
        {
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The client of <typeparamref name="TClient"/>'s module over a channel minted to the device the configuration names.</summary>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="factory">The channel factory.</param>
    /// <param name="name">The target's name.</param>
    public static TClient Create<TClient>(this ISnmpChannelFactory factory, string name)
        where TClient : ISnmpChannel, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(factory);
        return TClient.Create(factory.Create(name));
    }

    /// <summary>The client of <typeparamref name="TClient"/>'s module over a channel minted for <paramref name="target"/>.</summary>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="factory">The channel factory.</param>
    /// <param name="target">The target.</param>
    public static TClient Create<TClient>(this ISnmpChannelFactory factory, SnmpTarget target)
        where TClient : ISnmpChannel, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(factory);
        return TClient.Create(factory.Create(target));
    }

    /// <summary>
    /// Whether the device implements <typeparamref name="T"/>: what it claimed when it was identified, as
    /// <see cref="MibConformances.Implements{T}(SnmpTarget)"/> reads it, or what it has answered since. A group a node's reads have had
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
        return node is FathomTargetNode { Answered: { } answered } && MibConformances.Answers(answered, MibConformances.Of<T>(), SnmpMib.Default);
    }

    /// <summary>
    /// The module's client for this target as <typeparamref name="T"/>, over the node's own channel, when the device
    /// implements it; otherwise <see langword="false"/>, and nothing is minted. The client borrows the channel, so
    /// disposing it leaves the node's wire open, as <see cref="GetClient{TClient}(IFathomTargetNode)"/> does.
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
        conformance = (T)Activator.CreateInstance(MibConformances.Of<T>().Client, Lend(node))!;
        return true;
    }
}

/// <summary>The tree lending a target node's own channel to the keyed channel of the node's name.</summary>
/// <param name="provider">The container, which composes the tree on first use and closes it.</param>
internal sealed class FathomTreeLender(IServiceProvider provider) : IFathomChannelLender
{
    /// <inheritdoc/>
    public ISnmpChannel? Lend(string name)
        => provider.GetRequiredService<FathomEnvironments>().Targets.TryGetValue(name, out IFathomTargetNode? node) ? MibClients.Lend(node) : null;
}
