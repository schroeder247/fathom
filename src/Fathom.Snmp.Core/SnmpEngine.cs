// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;

namespace Fathom;

/// <summary>
/// <b>The SNMP engine of this process</b> (RFC 3411 §3.1.1): the one thing every channel, sender and receiver sits on.
/// It holds what is expensive and must be shared: the sockets, this entity's own engine identity, what is known of
/// the engines it talks to, and each target's resilience pipeline. What a caller holds over it, a channel, is cheap.
/// </summary>
/// <remarks>
/// <para>
/// This is the shape <c>SocketsHttpHandler</c> under <c>HttpClient</c> and <c>GrpcChannel</c> under a generated gRPC
/// client have: one long-lived owner, and as many light clients over it as there are callers. A channel minted from it
/// per call is the <c>HttpClient</c>; the engine is the handler pool. So a target's breaker counts every request to
/// the target, from whichever channel asked, and a channel recreated when its target's configuration reloads keeps
/// the breaker the old one opened: the pipeline belongs to the target's words, not to the channel that first used it.
/// </para>
/// <para>
/// <b>One engine ID.</b> RFC 3411 gives an SNMP entity one snmpEngineID. The notifications this process originates
/// at v3, and a receiver that was given no identity of its own, speak as <see cref="Identity"/>: the registered
/// durable identity when the host has one (persist it, RFC 3414 §2.2), else one minted for the process. An agent
/// still names its own, because an agent's identity must survive restarts and a minted one does not.
/// </para>
/// <para>
/// <b>The dispatcher</b> (RFC 3412 §4.1) is <see cref="CreateChannel"/>: a v1 or v2c target gets the community
/// channel, a v3 target the USM channel over the shared engine cache, and both sit on the same sockets.
/// </para>
/// <para>
/// <b>Threads and ownership.</b> One for the process, safe to use from any thread: channels are minted concurrently
/// and two minted for the same target and words share one pipeline. The engine owns what it made (its sockets, its
/// engine cache) and closes them when it is disposed; sockets or a cache it was handed stay their owner's. Dispose
/// it after the channels that use it.
/// </para>
/// </remarks>
public sealed class SnmpEngine : IAsyncDisposable
{
    private readonly Lazy<SnmpEngineIdentity> _identity;
    private readonly bool _ownsPeers;
    private readonly bool _ownsExchange;
    private readonly TimeProvider? _time;
    private readonly FathomMetrics _metrics;
    private readonly ILogger? _logger;
    private readonly FathomRateLimits? _limits;
    private readonly Func<ResiliencePipelineBuilder> _builder;
    private readonly ISaltSource _salt = new CounterSaltSource();
    private readonly ConcurrentDictionary<SnmpPipelineKey, Lazy<ResilientSnmpExchange>> _pipelines = new();

    // RFC 5612's example enterprise, as the minted identity's: an engine that needs a real number is given an identity.
    private const uint ExampleEnterprise = 32473;

    /// <summary>The engine over <paramref name="exchange"/>.</summary>
    /// <param name="exchange">The sockets every channel shares; sockets of the engine's own, opened now, when <see langword="null"/>.</param>
    /// <param name="codec">How v1 and v2c messages are written; BER by default.</param>
    /// <param name="peers">What is known of the engines this one talks to at v3; a cache of its own when <see langword="null"/>.</param>
    /// <param name="identity">This entity's engine identity; one minted for the process, on first use, when <see langword="null"/>.</param>
    /// <param name="time">The clock every channel and pipeline reads.</param>
    /// <param name="metrics">Where operations and retransmits are measured; the package's own meter when <see langword="null"/>.</param>
    /// <param name="limits">The rate and in-flight limits, shared by every channel to a target; the engine's own when <see langword="null"/>.</param>
    /// <param name="pipelines">A fresh pipeline builder, as the host configured it (its logging, its meter); a bare one by default.</param>
    /// <param name="logger">Where the engine's own sockets, and a channel given no logger, say what they do; silent when <see langword="null"/>.</param>
    public SnmpEngine(
        ISnmpExchange? exchange = null,
        ISnmpCodec? codec = null,
        UsmEngineCache? peers = null,
        SnmpEngineIdentity? identity = null,
        TimeProvider? time = null,
        FathomMetrics? metrics = null,
        FathomRateLimits? limits = null,
        Func<ResiliencePipelineBuilder>? pipelines = null,
        ILogger? logger = null)
    {
        Codec = codec ?? new BerSnmpCodec();
        _ownsExchange = exchange is null;
        Exchange = exchange ?? new UdpSnmpExchange(codec: Codec, logger: logger, clock: time);
        _ownsPeers = peers is null;
        Peers = peers ?? new UsmEngineCache(time);
        _identity = new Lazy<SnmpEngineIdentity>(() => identity ?? SnmpEngineIdentity.Create(ExampleEnterprise, time));
        _time = time;
        _metrics = metrics ?? FathomMetrics.Unhosted;
        _logger = logger;
        _limits = limits;
        _builder = pipelines ?? (() => new ResiliencePipelineBuilder());
    }

    /// <summary>The sockets every channel shares, demultiplexed by request id.</summary>
    public ISnmpExchange Exchange { get; }

    /// <summary>How v1 and v2c messages are written.</summary>
    public ISnmpCodec Codec { get; }

    /// <summary>What is known of the engines this one talks to at v3: their IDs, clocks, and the keys localized to them.</summary>
    public UsmEngineCache Peers { get; }

    /// <summary>This entity's own engine identity, which the notifications it originates at v3 are sent under.</summary>
    public SnmpEngineIdentity Identity => _identity.Value;

    /// <summary>
    /// <b>A channel to <paramref name="target"/></b>, by its version: the community channel for v1 and v2c, the USM
    /// channel for v3. Cheap: the sockets, the engine state and the target's pipeline are this engine's, and disposing
    /// the channel closes none of them.
    /// </summary>
    /// <param name="target">Which device, and the words that say how to ask it.</param>
    /// <param name="resilience">How hard to try it beyond retransmits: its breaker, deadline, limits and named pipelines.</param>
    /// <param name="exchange">Other sockets to send on (an environment that declares its own); this engine's by default.</param>
    /// <param name="logger">Where the channel's exchanges and retransmits are said; the engine's logger by default.</param>
    /// <param name="pipelines">The resilience pipelines the words name, resolved, outermost first.</param>
    public ISnmpChannel CreateChannel(SnmpTarget target, FathomTargetResilience? resilience = null, ISnmpExchange? exchange = null, IReadOnlyList<FathomResilienceOptions>? pipelines = null, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        logger ??= _logger;
        ISnmpExchange substrate = Resilient(target, resilience ?? FathomTargetResilience.None, exchange ?? Exchange, pipelines ?? [], logger);
        return target.Version is SnmpVersion.V3
            ? new V3SnmpChannel(substrate, RandomRequestIds.Shared, _salt, Peers, target, logger, _time, _metrics)
            : new SnmpChannel(target, substrate, Codec, logger: logger, clock: _time, metrics: _metrics);
    }

    // The target's pipeline, built once for its words and kept: a second channel to the same target, or the same target
    // recomposed with the same words, reads the breaker the first one fed. Changed words are a new key, so a reload that
    // changes them gets a pipeline built from them. Lazy because GetOrAdd may run a value factory twice.
    private ISnmpExchange Resilient(SnmpTarget target, FathomTargetResilience words, ISnmpExchange beneath, IReadOnlyList<FathomResilienceOptions> named, ILogger? logger)
    {
        if (!FathomResilience.Wanted(target, words)) return beneath;
        var key = new SnmpPipelineKey(beneath, target, words, named);
        if (_pipelines.TryGetValue(key, out Lazy<ResilientSnmpExchange>? kept)) return kept.Value;

        ResilientSnmpExchange made = _pipelines.GetOrAdd(key, _ => new Lazy<ResilientSnmpExchange>(() =>
        {
            CircuitBreakerStateProvider? circuit = words.Breaker is null ? null : new CircuitBreakerStateProvider();
            ResiliencePipelineBuilder builder = FathomResilience.Named(_builder(), target);
            if (_time is not null) builder.TimeProvider = _time;
            return new ResilientSnmpExchange(beneath, FathomResilience.For(builder, target, words, logger, _metrics, circuit, _limits, named), circuit);
        })).Value;

        // A device has one pipeline in force: the ones its earlier words built are let go, so a host that reloads for
        // years holds one per device and not one per change. A channel still open on an old one keeps it until it closes.
        foreach (SnmpPipelineKey other in _pipelines.Keys)
            if (other.SameDevice(key) && !other.Equals(key)) _pipelines.TryRemove(other, out _);
        return made;
    }

    /// <inheritdoc/>
    /// <remarks>Closes only what the engine made: sockets or an engine cache it was handed are their owner's.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (_ownsPeers) Peers.Dispose();
        if (_ownsExchange) await Exchange.DisposeAsync().ConfigureAwait(false);
        _pipelines.Clear();
    }

    // What a pipeline is built from: the sockets beneath it, the retransmit count and the resilience words, and nothing else of the
    // target's, so a target that learns its identity or gains a tag keeps its breaker. The named pipelines compare by
    // reference: the factory above hands on the same ones for as long as their words are the same.
    private readonly struct SnmpPipelineKey(ISnmpExchange exchange, SnmpTarget target, FathomTargetResilience words, IReadOnlyList<FathomResilienceOptions> named) : IEquatable<SnmpPipelineKey>
    {
        private readonly ISnmpExchange _exchange = exchange;
        private readonly string _name = target.Name;
        private readonly IPEndPoint _endPoint = target.ResolvedEndPoint;
        private readonly (int, FathomTargetResilience) _words = (target.Retries, words);
        private readonly IReadOnlyList<FathomResilienceOptions> _named = named;

        /// <summary>Whether <paramref name="other"/> is a pipeline to the same device over the same sockets, whatever its words.</summary>
        public bool SameDevice(SnmpPipelineKey other)
            => ReferenceEquals(_exchange, other._exchange) && string.Equals(_name, other._name, StringComparison.Ordinal) && _endPoint.Equals(other._endPoint);

        public bool Equals(SnmpPipelineKey other)
            => ReferenceEquals(_exchange, other._exchange)
               && string.Equals(_name, other._name, StringComparison.Ordinal)
               && _endPoint.Equals(other._endPoint)
               && _words.Equals(other._words)
               && _named.SequenceEqual(other._named, ReferenceEqualityComparer.Instance);

        public override bool Equals(object? obj) => obj is SnmpPipelineKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_exchange, StringComparer.Ordinal.GetHashCode(_name), _endPoint, _words, _named.Count);
    }
}
