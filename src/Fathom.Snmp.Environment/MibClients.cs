// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom;

/// <summary>
/// <b>Module clients, minted where a device is</b>: by a target in the tree
/// (<c>environments.Targets["fan-1"].GetClient&lt;AcmeFanMib.Client&gt;()</c>, as Azure's
/// <c>BlobContainerClient.GetBlobClient(name)</c> mints a child). Over a channel of your own, a client is
/// <c>new AcmeFanMib.Client(channel)</c>; in a container, <c>[FromKeyedServices("fan-1")] AcmeFanMib.Client</c>.
/// </summary>
public static class MibClients
{
    /// <summary>
    /// The client of <typeparamref name="TClient"/>'s module for this target, over the target's own channel — its settled
    /// reach, its policies, its environment's sockets. The client is a view over the node's channel, as an Azure sub-client
    /// shares its parent's pipeline: it owns nothing, and the node keeps the wire it polls over.
    /// </summary>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="node">The target.</param>
    /// <exception cref="NotSupportedException">The node reaches its device through something that is not a channel.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a lent channel closes nothing when disposed, so the client, which never disposes it, loses nothing by not")]
    public static TClient GetClient<TClient>(this IFathomTargetNode node)
        where TClient : MibClient, IMibClient<TClient>
        => TClient.Create(Lend(node));

    /// <summary>
    /// <b>A client per device beneath a scope or an environment</b>, by the device's name:
    /// <c>foreach (var (name, port) in site.GetClients&lt;IfMib.Client&gt;())</c>. Each is what
    /// <see cref="GetClient{TClient}(IFathomTargetNode)"/> gives for its target. To ask every device one thing at once, read the
    /// scope itself: <c>await site.GetAsync(IfMib.IfTable)</c>.
    /// </summary>
    /// <typeparam name="TClient">The generated client.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <exception cref="NotSupportedException">A target reaches its device through something that is not a channel.</exception>
    /// <exception cref="InvalidOperationException">Two devices beneath have one name.</exception>
    public static IReadOnlyDictionary<string, TClient> GetClients<TClient>(this IFathomScope scope)
        where TClient : MibClient, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(scope);
        FathomTargetCollection targets = scope.Targets;
        targets.EnsureOnePerName("a client is by its device's name, so none was made; ask each scope for its own, or give each device its own name");
        return targets.ToDictionary(static target => target.Target.Name, static target => target.GetClient<TClient>(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A target node's own channel, lent: reads go over the node's wire, and disposing what is lent closes nothing. What a
    /// module client minted by the node reads through, and what <c>[FromKeyedServices("core-1")] ISnmpChannel</c> is for a
    /// target in the tree — a container scope disposes what it resolved, and must not close the tree's wire.
    /// </summary>
    /// <param name="node">The target.</param>
    /// <exception cref="NotSupportedException">The node reaches its device through something that is not a channel.</exception>
    internal static ISnmpChannel Lend(IFathomTargetNode node) => Open(node, null, null);

    /// <summary>
    /// Get a channel for a selected node. With no override the channel borrows the live wire.
    /// An overridden target keeps the selected node's environment, policies and decorations.
    /// Dispose the returned channel in either case.
    /// </summary>
    /// <param name="factory">The factory of the host that owns the node.</param>
    /// <param name="node">The selected target, including its scope.</param>
    /// <param name="target">The target with per-call overrides, or the node's own target.</param>
    public static ISnmpChannel Create(this ISnmpChannelFactory factory, IFathomTargetNode node, SnmpTarget? target = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(node);
        return Open(node, factory, target);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a lent channel closes nothing when disposed: the node owns the wire")]
    private static ISnmpChannel Open(IFathomTargetNode node, ISnmpChannelFactory? factory, SnmpTarget? target)
    {
        ArgumentNullException.ThrowIfNull(node);
        // What the node was decorated with goes with its channel, innermost first: a client minted by a read-only target cannot write.
        Stack<Func<ISnmpChannel, ISnmpChannel>> decorations = new();
        while (node is FathomDecoratedTargetNode decorated)
        {
            if (decorated.WireDecoration is { } decoration) decorations.Push(decoration);
            node = decorated.Undecorated;
        }

        if (factory is not null && (target is not null && !ReferenceEquals(target, node.Target) || node is not FathomTargetNode { WireNow: not null }))
        {
            ISnmpChannel opened = factory.Create(target ?? node.Target, node.Path, node.Resilience);
            return decorations.Aggregate(opened, static (channel, decorate) => decorate(channel));
        }

        if (node is not FathomTargetNode { WireNow: not null } device)
            throw new NotSupportedException($"'{node.Name}' reaches its device through something that is not a channel, so it has no channel to lend");
        return decorations.Aggregate((ISnmpChannel)new Lent(device), static (channel, decorate) => decorate(channel));
    }

    // A channel the client reads through and leaves to its owner to close: the node's own as each call is made, so a client
    // held across a reload asks the device the config has now, as the keyed channel does.
    private sealed class Lent(FathomTargetNode node) : ISnmpChannel, IFathomCircuit, IMibNaming
    {
        private ISnmpChannel Now => node.WireNow ?? throw new NotSupportedException($"'{node.Name}' reaches its device through something that is not a channel now");

        public SnmpTarget Target => Now.Target;

        SnmpMib? IMibNaming.NamingMib => Now.NamesWith();

        public FathomCircuit Circuit => (Now as IFathomCircuit)?.Circuit ?? FathomCircuit.None;

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => Now.GetAsync(objects, cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => Now.WalkAsync(root, cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => Now.SetAsync(values, cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> GetNextAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => Now.GetNextAsync(objects, cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
            IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
            => Now.GetBulkAsync(objects, nonRepeaters, maxRepetitions, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
        return node is FathomTargetNode { Answered: { } answered } && MibConformances.Answers(answered, MibConformances.Of<T>());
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
        Justification = "a lent channel closes nothing when disposed, so the client, which never disposes it, loses nothing by not")]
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
