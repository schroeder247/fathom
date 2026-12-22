// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Several of everything, in one container.</b> Every device the configuration declares has a name, and this factory
/// mints a channel to it by that name — the <c>IHttpClientFactory</c> shape, in SNMP vocabulary.
/// </summary>
/// <remarks>
/// A channel is a cheap façade over the shared exchange, so it is minted per call rather than cached. That
/// is the same line <c>DefaultHttpClientFactory</c> draws between its pooled handlers and its minted
/// clients: the expensive, shared thing lives below, and what a caller holds is disposable and cheap. An
/// environment whose <c>Exchange:</c> words ask for sockets of its own gets them below as well: the factory holds them
/// for every channel into that environment and closes them when the container is disposed.
/// <para>
/// <b>Threads and ownership.</b> One per container, safe to call from any thread. What <c>Create</c> returns is the
/// caller's own to dispose, and disposing it closes nothing shared.
/// </para>
/// </remarks>
public interface ISnmpChannelFactory
{
    /// <summary>Mint a channel to the device the configuration declares by <paramref name="name"/>, settled as the tree settles it.</summary>
    /// <param name="name">The target's name.</param>
    ISnmpChannel Create(string name);

    /// <summary>Mint a channel for a target given here and now.</summary>
    /// <param name="target">Which device.</param>
    /// <param name="path">Where the channel lives in the tree, naming its log category; the target's name when <see langword="null"/>.</param>
    /// <param name="resilience">How hard to try the target beyond retransmits; nothing beyond them when <see langword="null"/>.</param>
    ISnmpChannel Create(SnmpTarget target, string? path = null, FathomTargetResilience? resilience = null);
}

/// <summary>A module's client from the factory, as <c>GrpcClientFactory.CreateClient&lt;T&gt;(name)</c> gives one.</summary>
public static class SnmpChannelFactoryExtensions
{
    /// <summary>
    /// The client of the device the configuration declares by <paramref name="name"/>: <c>factory.Create&lt;IfMib.Client&gt;("core-1")</c>,
    /// for a name known only at run time. The channel beneath was minted for this call, so it is the caller's to close:
    /// <c>await using ISnmpChannel channel = client.Channel</c>.
    /// </summary>
    /// <typeparam name="TClient">The generated client.</typeparam>
    /// <param name="factory">The factory.</param>
    /// <param name="name">The target's name.</param>
    public static TClient Create<TClient>(this ISnmpChannelFactory factory, string name) where TClient : MibClient, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(factory);
        return TClient.Create(factory.Create(name));
    }
}
