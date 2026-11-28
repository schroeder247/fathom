// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
/// clients: the expensive, shared thing lives below, and what a caller holds is disposable and cheap.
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
internal sealed class SnmpChannelFactory(
    IOptionsMonitor<FathomConfiguration> options,
    ISnmpExchange exchange,
    ISnmpCodec codec,
    UsmEngineCache engines,
    IServiceProvider services,
    ILoggerFactory? loggers = null,
    TimeProvider? time = null,
    SnmpMib? mib = null) : ISnmpChannelFactory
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

        return Wrap(Open(ToTarget(name, profile), null), profile);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the channel is the caller's to dispose; that is the whole contract of a factory that mints per call")]
    public ISnmpChannel Create(SnmpTarget target, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Wrap(Open(target, path), null);
    }

    // An environment's own socket set, minted once from its Exchange words and kept for as long as the
    // factory is; the context's one set for every environment that names none. The path names the
    // environment first (environment.scope.target), which is how a channel knows whose sockets it sits on.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ISnmpExchange> _own = new(StringComparer.OrdinalIgnoreCase);

    private ISnmpExchange Substrate(string? path)
    {
        if (path is null) return exchange;
        string environment = path.Split('.', 2)[0];
        if (!options.CurrentValue.Environments.TryGetValue(environment, out SnmpEnvironmentOptions? declared) || declared.Exchange is null) return exchange;
        return _own.GetOrAdd(environment, name => new UdpSnmpExchange(
            declared.Exchange,
            codec,
            loggers?.CreateLogger(SnmpLogKind.Category(SnmpLogKind.Wire, name))));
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
        Justification = "the resilient exchange is the channel's, and disposing it is a no-op by design: the exchange beneath is shared and the factory's")]
    private ISnmpChannel Open(SnmpTarget target, string? path)
    {
        // A named target is resolved here if the tree did not already: discovery's answer when it has one, a
        // lookup otherwise -- the one place the SDK looks a name up on a caller's behalf.
        target = services.GetService<SnmpDiscovery>()?.Resolve(target, lookup: true) ?? SnmpAddress.Resolve(target);
        ILogger? wire = loggers?.CreateLogger(SnmpLogKind.Category(SnmpLogKind.Wire, path ?? target.Name));
        if (wire is not null) ExchangeLog.Opened(wire, target.Name, target);
        // The target's resilience -- retransmit, breaker, deadline -- sits at its exchange, beneath either
        // channel: one pipeline per channel, built on the builder the host registered (its logging, its meter,
        // its clock), so a recomposed target's new words arrive with its new channel.
        CircuitBreakerStateProvider? circuit = target.Breaker is null ? null : new CircuitBreakerStateProvider();
        ISnmpExchange beneath = Substrate(path);
        ISnmpExchange substrate = SnmpResilience.Wanted(target)
            ? new ResilientSnmpExchange(beneath, SnmpResilience.For(Builder(), target, wire, services.GetService<SnmpMetrics>(), circuit, services.GetService<SnmpRateLimits>()), circuit)
            : beneath;
        return target.Version is SnmpVersion.V3
            ? new V3SnmpChannel(substrate, RandomRequestIds.Shared, new CounterSaltSource(), engines, target, wire, time)
            : new SnmpChannel(target, substrate, codec, logger: wire, clock: time, metrics: services.GetService<SnmpMetrics>());
    }

    private ResiliencePipelineBuilder Builder()
    {
        ResiliencePipelineBuilder builder = services.GetService<ResiliencePipelineBuilder>() ?? new ResiliencePipelineBuilder();
        if (time is not null) builder.TimeProvider = time;
        return builder;
    }

    private static SnmpTarget ToTarget(string name, SnmpChannelProfileOptions profile)
    {
        SnmpChannelOptions channel = profile.Channel ?? new SnmpChannelOptions();

        return new SnmpTarget
        {
            Name = profile.Name ?? name,
            EndPoint = SnmpAddress.Parse(profile.Address, channel.Port ?? 161),
            Version = profile.Version ?? SnmpVersion.V2c,
            Community = profile.Community ?? "public",
            Timeout = channel.Timeout ?? TimeSpan.FromSeconds(5),
            Retries = channel.Retries ?? 2,
            MaxRepetitions = channel.MaxRepetitions ?? SnmpChannel.BulkRepetitions,
            Breaker = SnmpEnvironmentComposition.ToBreaker(channel.Breaker),
            Deadline = channel.Deadline,
            InFlight = channel.InFlight,
            Rate = channel.Rate,
        };
    }
}
