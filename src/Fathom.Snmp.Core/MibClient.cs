// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A MIB module as a client</b> — what a generated <c>AcmeFanMib.Client</c> derives from, as a gRPC service compiles
/// to its <c>Greeter.GreeterClient</c>. One target's channel, the module's objects read as methods
/// (<c>await fans.GetAcmeFanTableAsync()</c>), and what arrives named by the module itself: the client composes its
/// module into the MIB its channel names with, so nothing is registered beside it.
/// </summary>
/// <remarks>
/// <para>
/// <b>A client is a channel.</b> It is a <see cref="SnmpChannelDecorator"/>, so every verb and every typed read stays
/// on it: what the module does not know is read as any channel reads it (<c>fans.WalkAsync("1.3.6.1.4.1.99999")</c>),
/// the untyped call on the same client, as <c>GetStringAsync</c> is on a typed <c>HttpClient</c>'s. One abstraction per
/// role: <see cref="ISnmpChannel"/> is the client, and a module only specialises it.
/// </para>
/// <para>
/// Built by hand (<c>new AcmeFanMib.Client(channel)</c>, which owns the channel as any decorator does), minted by a
/// target in the tree (<see cref="MibClients.GetClient{TClient}(IFathomTargetNode)"/>, which borrows the node's), or
/// injected by a device's name (<see cref="FathomServiceCollectionExtensions.AddSnmpClient{TClient}(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/>).
/// </para>
/// </remarks>
public abstract class MibClient : SnmpChannelDecorator
{
    /// <summary>A client of <paramref name="module"/> over <paramref name="channel"/>.</summary>
    /// <param name="channel">The target's channel; the client owns it from here.</param>
    /// <param name="module">The module the client reads, whose nodes name what arrives.</param>
    protected MibClient(ISnmpChannel channel, MibModuleReference module)
        : base((channel ?? throw new ArgumentNullException(nameof(channel))).Knowing(module ?? throw new ArgumentNullException(nameof(module))))
    {
    }
}

/// <summary>
/// <b>A generated module client, as a type</b>: its module and how one is made, both static, so the container and
/// the factory mint one with no reflection — what <c>AddSnmpClient&lt;TClient&gt;</c> and
/// <c>factory.Create&lt;TClient&gt;(name)</c> constrain on.
/// </summary>
/// <typeparam name="TSelf">The client type itself.</typeparam>
public interface IMibClient<TSelf> where TSelf : ISnmpChannel, IMibClient<TSelf>
{
    /// <summary>The module the client reads — its <c>Definition</c>, as a row's, a group's and a snapshot's are theirs.</summary>
    static abstract MibModuleReference Definition { get; }

    /// <summary>A client over <paramref name="channel"/>.</summary>
    /// <param name="channel">The target's channel; the client owns it from here.</param>
    static abstract TSelf Create(ISnmpChannel channel);
}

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

    /// <summary>The client of <typeparamref name="TClient"/>'s module over the channel minted for a named profile.</summary>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="factory">The channel factory.</param>
    /// <param name="name">The channel profile's name.</param>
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
}
