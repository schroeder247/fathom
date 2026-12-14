// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>Several of everything, in one container.</b> A channel profile is registered under a name and minted
/// by this factory — the <c>IHttpClientFactory</c> shape, in SNMP vocabulary.
/// </summary>
/// <remarks>
/// A channel is a cheap façade over the shared exchange, so it is minted per call rather than cached. That
/// is the same line <c>DefaultHttpClientFactory</c> draws between its pooled handlers and its minted
/// clients: the expensive, shared thing lives below, and what a caller holds is disposable and cheap. An
/// environment whose <c>Exchange:</c> words ask for sockets of its own gets them below as well: the factory holds them
/// for every channel into that environment and closes them when the container is disposed.
/// </remarks>
public interface ISnmpChannelFactory
{
    /// <summary>Mint the channel a registered profile describes.</summary>
    /// <param name="name">The profile's name.</param>
    ISnmpChannel Create(string name);

    /// <summary>Mint a channel for a target given here and now.</summary>
    /// <param name="target">Which device.</param>
    /// <param name="path">Where the channel lives in the tree, naming its log category; the target's name when <see langword="null"/>.</param>
    ISnmpChannel Create(SnmpTarget target, string? path = null);
}

/// <summary>Mints channels over the one shared exchange, applying whatever the graph says wraps them.</summary>
/// <remarks>
/// <b>It owns what it mints beneath a channel, and nothing it was handed.</b> An environment that declares its own
/// <c>Exchange:</c> words gets a socket set of its own. The factory mints it the first time a channel names that
/// environment, keeps it for as long as the factory lives, and closes it on <see cref="DisposeAsync"/>, which the
/// container calls when it is disposed. A channel still held over those sockets then refuses, as one over the shared
/// exchange does. The shared exchange was handed in, so it is not the factory's to close: the container closes it if
/// the container made it, and whoever registered it closes it otherwise. The channels are the caller's, because a
/// factory that mints per call hands over what it mints. This is the agent and receiver factories' rule for their
/// sockets (<see cref="SnmpAgentHostFactory"/>, <see cref="SnmpNotificationReceiverFactory"/>).
/// </remarks>
internal sealed class SnmpChannelFactory(
    IOptionsMonitor<FathomConfiguration> options,
    ISnmpExchange exchange,
    ISnmpCodec codec,
    UsmEngineCache engines,
    IServiceProvider services,
    ILoggerFactory? loggers = null,
    TimeProvider? time = null,
    SnmpMib? mib = null) : ISnmpChannelFactory, IAsyncDisposable
{
    public ISnmpChannel Create(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        IDictionary<string, SnmpChannelProfileOptions> profiles = options.CurrentValue.Channels;

        if (!profiles.TryGetValue(name, out SnmpChannelProfileOptions? profile))
            throw new InvalidOperationException(
                profiles.Count == 0
                    ? $"no channel profile named '{name}' is registered; none are"
                    : $"no channel profile named '{name}' is registered; the registered names are "
                      + string.Join(", ", profiles.Keys.Order()));

        return Wrap(Open(ToTarget(name, profile, options.CurrentValue.Security), null), profile);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the channel is the caller's to dispose; that is the whole contract of a factory that mints per call")]
    public ISnmpChannel Create(SnmpTarget target, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Wrap(Open(target, path), null);
    }

    // An environment's own socket set, minted once from its Exchange words and closed with the factory; the
    // context's one set for every environment that names none. The path names the environment first
    // (environment.scope.target), which is how a channel knows whose sockets it sits on. Minted under the gate,
    // not through ConcurrentDictionary.GetOrAdd: that may run its value factory twice and keep one result,
    // and the other socket set would belong to nobody. The gate also orders a mint against DisposeAsync.
    private readonly Dictionary<string, UdpSnmpExchange> _own = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _minting = new();
    private bool _disposed;

    private ISnmpExchange Substrate(string? path)
    {
        if (path is null) return exchange;
        string environment = path.Split('.', 2)[0];
        if (!options.CurrentValue.Environments.TryGetValue(environment, out FathomEnvironmentOptions? declared) || declared.Exchange is null) return exchange;
        lock (_minting)
        {
            // A socket set minted after the factory closed its own would be one nothing closes.
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_own.TryGetValue(environment, out UdpSnmpExchange? own))
                _own.Add(environment, own = new UdpSnmpExchange(
                    declared.Exchange,
                    codec,
                    loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Wire, environment)),
                    time));
            return own;
        }
    }

    /// <summary>Close every socket set this factory minted for an environment, and leave the shared exchange to its owner.</summary>
    public async ValueTask DisposeAsync()
    {
        UdpSnmpExchange[] owned;
        lock (_minting)
        {
            if (_disposed) return;
            _disposed = true;
            owned = [.. _own.Values];
            _own.Clear();
        }

        foreach (UdpSnmpExchange own in owned) await own.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Environment-wide decorators first, then the profile's own — so registration reads top-down along the
    /// request's path, which is the order <c>HttpMessageHandlerBuilder.CreateHandlerPipeline</c> uses.
    /// </summary>
    private ISnmpChannel Wrap(ISnmpChannel channel, SnmpChannelProfileOptions? profile)
    {
        // The MIB is the innermost decoration: deserialization happens on reception, before any other
        // decorator sees a sample, so a logger logs names and a subtree guard compares positions.
        channel = channel.WithMib(mib ?? SnmpMib.Default);
        foreach (Func<ISnmpChannel, ISnmpChannel> decorate in options.CurrentValue.ChannelDecorators)
            channel = decorate(channel);

        foreach (Func<IServiceProvider, ISnmpChannel, ISnmpChannel> decorate in profile?.Decorators ?? [])
            channel = decorate(services, channel);

        return channel;
    }

    /// <summary>
    /// The channel a target needs. A v3 target gets the USM envelope; everything else gets the plain one.
    /// </summary>
    /// <remarks>
    /// Decided here, once, from the target — so nothing above the factory branches on version, and a
    /// consumer holding an <see cref="ISnmpChannel"/> cannot tell which it has.
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the resilient exchange is the channel's, and disposing it is a no-op by design: the exchange beneath is shared, the container's or (for an environment with sockets of its own) the factory's")]
    private ISnmpChannel Open(SnmpTarget target, string? path)
    {
        // A named target is resolved here if the tree did not already: discovery's answer when it has one, a
        // lookup otherwise -- the one place the SDK looks a name up on a caller's behalf.
        target = services.GetService<FathomDiscovery>()?.Resolve(target, lookup: true) ?? SnmpAddress.Resolve(target);
        ILogger? wire = loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Wire, path ?? target.Name));
        if (wire is not null) ExchangeLog.Opened(wire, target.Name, target);
        // The target's resilience -- retransmit, breaker, deadline -- sits at its exchange, beneath either
        // channel: one pipeline per channel, built on the builder the host registered (its logging, its meter,
        // its clock), so a recomposed target's new words arrive with its new channel.
        CircuitBreakerStateProvider? circuit = target.Breaker is null ? null : new CircuitBreakerStateProvider();
        ISnmpExchange beneath = Substrate(path);
        ISnmpExchange substrate = FathomResilience.Wanted(target)
            ? new ResilientSnmpExchange(beneath, FathomResilience.For(Builder(), target, wire, services.GetService<FathomMetrics>(), circuit, services.GetService<FathomRateLimits>()), circuit)
            : beneath;
        return target.Version is SnmpVersion.V3
            ? new V3SnmpChannel(substrate, RandomRequestIds.Shared, new CounterSaltSource(), engines, target, wire, time)
            : new SnmpChannel(target, substrate, codec, logger: wire, clock: time, metrics: services.GetService<FathomMetrics>());
    }

    private ResiliencePipelineBuilder Builder()
    {
        ResiliencePipelineBuilder builder = services.GetService<ResiliencePipelineBuilder>() ?? new ResiliencePipelineBuilder();
        if (time is not null) builder.TimeProvider = time;
        return builder;
    }

    // A profile's user is a name in the Security section, resolved here as a configuration row's is: unknown, it is
    // refused naming the users there are, rather than the profile going out as v2c with the community `public`.
    private static SnmpTarget ToTarget(string name, SnmpChannelProfileOptions profile, SnmpSecurityOptions? security)
    {
        SnmpChannelOptions channel = profile.Channel ?? new SnmpChannelOptions();
        UsmUser? user = null;
        if (profile.User is { Length: > 0 } named)
        {
            IReadOnlyDictionary<string, UsmUser> users = FathomEnvironmentComposition.Users(security);
            if (!users.TryGetValue(named, out user))
                throw new InvalidOperationException(
                    $"channel profile '{name}' names the user '{named}', which the Security section does not declare; it declares {(users.Count == 0 ? "none" : string.Join(", ", users.Keys.Order(StringComparer.Ordinal)))}");
        }

        return new SnmpTarget
        {
            Name = profile.Name ?? name,
            EndPoint = SnmpAddress.Parse(profile.Address, channel.Port ?? 161),
            Version = profile.Version ?? (user is null ? SnmpVersion.V2c : SnmpVersion.V3),
            User = user,
            Community = profile.Community ?? "public",
            Timeout = channel.Timeout ?? TimeSpan.FromSeconds(5),
            Retries = channel.Retries ?? 2,
            MaxRepetitions = channel.MaxRepetitions ?? SnmpChannel.BulkRepetitions,
            Breaker = FathomEnvironmentComposition.ToBreaker(channel.Breaker),
            Deadline = channel.Deadline,
            InFlight = channel.InFlight,
            Rate = channel.Rate,
        };
    }
}
