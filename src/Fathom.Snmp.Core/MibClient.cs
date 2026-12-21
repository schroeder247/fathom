// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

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
/// target in the tree (<c>node.GetClient&lt;T&gt;()</c>, which borrows the node's), or
/// injected by a device's name (<c>services.AddSnmpClient&lt;T&gt;()</c>).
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
