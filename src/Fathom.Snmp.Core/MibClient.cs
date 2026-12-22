// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A MIB module as a client</b> — what a generated <c>AcmeFanMib.Client</c> derives from, as a gRPC service compiles
/// to its <c>Greeter.GreeterClient</c>. A view over one target's channel: the module's objects read as methods
/// (<c>await fans.GetAcmeFanTableAsync()</c>), and what arrives named by the module itself: the client composes its
/// module into the MIB its channel names with, so nothing is registered beside it.
/// </summary>
/// <remarks>
/// <para>
/// <b>A client holds a channel; it is not one.</b> As a gRPC client holds its <c>CallInvoker</c> and an Azure client its
/// pipeline, a module client is cheap, owns nothing and is not disposable: whoever made the channel disposes it. The
/// verbs stay on the client — it reads and writes as every level does (<see cref="ISnmpQueryable"/>,
/// <see cref="ISnmpWritable"/>), so what the module does not know is read as any channel reads it
/// (<c>fans.WalkAsync("1.3.6.1.4.1.99999")</c>), as <c>GetStringAsync</c> is on a typed <c>HttpClient</c>. What only a
/// channel has — GETNEXT, its target, its circuit — is on <see cref="Channel"/>.
/// </para>
/// <para>
/// Built by hand (<c>new AcmeFanMib.Client(channel)</c>, over a channel you keep and dispose), minted by a target in the
/// tree (<c>node.GetClient&lt;T&gt;()</c>, over the node's), or injected by a device's name
/// (<c>services.AddSnmp().AddClient&lt;T&gt;()</c>, over the container's keyed channel).
/// </para>
/// </remarks>
public abstract class MibClient : ISnmpQueryable, ISnmpWritable, IMibNaming
{
    /// <summary>A client of <paramref name="module"/> over <paramref name="channel"/>.</summary>
    /// <param name="channel">The target's channel; the client reads through it and leaves its disposal to whoever made it.</param>
    /// <param name="module">The module the client reads, whose nodes name what arrives.</param>
    protected MibClient(ISnmpChannel channel, MibModuleReference module)
        => Channel = (channel ?? throw new ArgumentNullException(nameof(channel))).Knowing(module ?? throw new ArgumentNullException(nameof(module)));

    /// <summary>The channel the client reads through, naming what arrives with the module: a GETNEXT, the target.</summary>
    public ISnmpChannel Channel { get; }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => Channel.GetAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
        => Channel.WalkAsync(root, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        => Channel.SetAsync(values, cancellationToken);

    // A name read on the client means what the channel's MIB, the module included, says it means.
    SnmpMib? IMibNaming.NamingMib => Channel.NamesWith();

    /// <inheritdoc/>
    public override string ToString() => Channel.ToString() ?? GetType().Name;
}

/// <summary>
/// <b>A generated module client, as a type</b>: its module and how one is made, both static, so the container and
/// the factory mint one with no reflection — what <c>AddSnmpClient&lt;TClient&gt;</c> and
/// <c>factory.Create&lt;TClient&gt;(name)</c> constrain on.
/// </summary>
/// <typeparam name="TSelf">The client type itself.</typeparam>
public interface IMibClient<TSelf> where TSelf : MibClient, IMibClient<TSelf>
{
    /// <summary>The module the client reads — its <c>Definition</c>, as a row's, a group's and a snapshot's are theirs.</summary>
    static abstract MibModuleReference Definition { get; }

    /// <summary>A client over <paramref name="channel"/>.</summary>
    /// <param name="channel">The target's channel, which stays whoever made it's to dispose.</param>
    static abstract TSelf Create(ISnmpChannel channel);
}
