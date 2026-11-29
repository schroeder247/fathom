// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
/// Built by hand (<c>new AcmeFanMib.Client(channel)</c>) or by the container
/// (<see cref="SnmpServiceCollectionExtensions.AddSnmpClient{TClient}(Microsoft.Extensions.DependencyInjection.IServiceCollection, Action{SnmpChannelProfileOptions}?)"/>);
/// either way it owns the channel it was given, as any decorator does.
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
/// <b>Module clients, minted by the channel factory</b> — <c>GrpcClientFactory.CreateClient&lt;T&gt;(name)</c>'s place:
/// <c>factory.Create&lt;AcmeFanMib.Client&gt;("fan-1")</c> is the channel the factory mints for that name, as the module's client.
/// </summary>
public static class MibClients
{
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
