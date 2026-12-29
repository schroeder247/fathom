// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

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
    IOptionsMonitor<FathomConfig> options,
    SnmpEngine engine,
    IServiceProvider services,
    ILoggerFactory? loggers = null,
    TimeProvider? time = null,
    SnmpMib? mib = null,
    SnmpMibSource? corpus = null,
    FathomSecretReader? secrets = null) : ISnmpChannelFactory, IAsyncDisposable
{
    // The container's MIB: the source's, followed, unless the host registered a MIB of its own, which is that one always.
    private readonly SnmpMib? _registered = mib is null || corpus is not null && ReferenceEquals(mib, corpus.Current) ? null : mib;

    private SnmpMib Mib => _registered ?? corpus?.Current ?? SnmpMib.Default;

    // The device the config declares by that name, settled exactly as the tree settles it: its reach words
    // cascaded, its policies applied, its resilience words beside it. A name held twice is refused naming both places.
    public ISnmpChannel Create(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        IReadOnlyList<(string Path, FathomSettlement.SnmpSettled Settled)> all =
            FathomSettlement.Settled(options.CurrentValue, Mib, secrets ?? FathomSecretReader.Plain);
        (string Path, FathomSettlement.SnmpSettled Settled)[] named =
            [.. all.Where(one => string.Equals(one.Settled.Shaped.Target.Name, name, StringComparison.OrdinalIgnoreCase))];
        if (named.Length > 1)
            throw new InvalidOperationException($"'{name}' names {named.Length} targets, at {string.Join(", ", named.Select(one => one.Path))}; a name means one device, so rename one of them");
        if (named.Length == 0)
            throw new InvalidOperationException(all.Count == 0
                ? $"no target named '{name}': the config declares none"
                : $"no target named '{name}'; the config declares {string.Join(", ", all.Select(one => one.Path))}");

        FathomSettlement.SnmpSettled settled = named[0].Settled;
        SnmpTarget target = settled.Shaped.Target;
        return Create(target, $"{settled.Parent}.{target.Name}", settled.Shaped.Resilience);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the channel is the caller's to dispose; that is the whole contract of a factory that mints per call")]
    public ISnmpChannel Create(SnmpTarget target, string? path = null, FathomTargetResilience? resilience = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Wrap(Open(target, path, resilience), target.Name);
    }

    // An environment's own socket set: a view, minted once for the environment and closed with the factory, that
    // sends on a set made from the environment's Exchange words while it says any and on the host's one set while
    // it says none, following a change either way (FathomFollowingExchange). The path names the environment first
    // (environment.scope.target), which is how a channel knows whose sockets it sits on. Minted under the gate,
    // not through ConcurrentDictionary.GetOrAdd: that may run its value factory twice and keep one result,
    // and the other socket set would belong to nobody. The gate also orders a mint against DisposeAsync.
    private readonly Dictionary<string, FathomFollowingExchange> _own = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _minting = new();
    private IDisposable? _following;
    private bool _disposed;

    internal ISnmpExchange Substrate(string? path)
    {
        if (path is null) return engine.Exchange;
        string environment = path.Split('.', 2)[0];
        if (!options.CurrentValue.Environments.TryGetValue(environment, out FathomEnvironmentOptions? declared)) return engine.Exchange;
        // A configured UDP socket set can never replace a secure transport, even after reload.
        if (engine.Exchange is ISnmpSecureExchange)
        {
            if (declared.Exchange is not null && declared.Exchange != new SnmpExchangeOptions())
                throw new InvalidOperationException($"Environment '{environment}' specifies UDP exchange settings for a secure transport.");
            return engine.Exchange;
        }
        lock (_minting)
        {
            // A socket set minted after the factory closed its own would be one nothing closes.
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_own.TryGetValue(environment, out FathomFollowingExchange? own))
            {
                ILogger? logger = loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Wire, environment));
                _own.Add(environment, own = new FathomFollowingExchange(
                    environment,
                    declared.Exchange,
                    words => new UdpSnmpExchange(words, engine.Codec, logger, time),
                    otherwise: engine.Exchange,
                    logger,
                    time));
                _following ??= options.OnChange(Follow);
            }

            return own;
        }
    }

    // Each environment's view takes the words the changed config gives it; one the config no longer declares says none.
    private void Follow(FathomConfig next)
    {
        lock (_minting)
        {
            if (_disposed) return;
            foreach ((string environment, FathomFollowingExchange own) in _own)
                own.Follow(next.Environments.TryGetValue(environment, out FathomEnvironmentOptions? declared) ? declared.Exchange : null);
        }
    }

    /// <summary>Close every socket set this factory minted for an environment, and leave the shared exchange to its owner.</summary>
    public async ValueTask DisposeAsync()
    {
        FathomFollowingExchange[] owned;
        lock (_minting)
        {
            if (_disposed) return;
            _disposed = true;
            owned = [.. _own.Values];
            _own.Clear();
        }

        _following?.Dispose();
        foreach (FathomFollowingExchange own in owned) await own.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// First registered, outermost, and the defaults outside a device's own: registration reads top-down along the
    /// request's path, the order <c>HttpMessageHandlerBuilder.CreateHandlerPipeline</c> gives handlers, so a default
    /// guard (<c>AsReadOnly</c>) sees a request before anything a single device added can (design review DI-04).
    /// </summary>
    private ISnmpChannel Wrap(ISnmpChannel channel, string name)
    {
        // The MIB is the innermost decoration: deserialization happens on reception, before any other
        // decorator sees a sample, so a logger logs names and a subtree guard compares positions.
        // It is the container's MIB as it is at each request: a channel outlives a module added to a followed directory.
        channel = channel.Following(() => Mib);

        // Wrapping builds from the inside out, so the last registered is applied first.
        if (options.CurrentValue.TargetDecorators.TryGetValue(name, out List<Func<IServiceProvider, ISnmpChannel, ISnmpChannel>>? mine))
            for (int index = mine.Count - 1; index >= 0; index--)
                channel = mine[index](services, channel);

        IReadOnlyList<Func<ISnmpChannel, ISnmpChannel>> defaults = [.. options.CurrentValue.ChannelDecorators];
        for (int index = defaults.Count - 1; index >= 0; index--)
            channel = defaults[index](channel);

        return channel;
    }

    /// <summary>
    /// The channel a target needs, from the engine's dispatcher (<see cref="SnmpEngine.CreateChannel"/>), so nothing above
    /// the factory branches on version, and a consumer holding an <see cref="ISnmpChannel"/> cannot tell which it has.
    /// </summary>
    private ISnmpChannel Open(SnmpTarget target, string? path, FathomTargetResilience? resilience)
    {
        // A named target is resolved here if the tree did not already: discovery's answer when it has one, a
        // lookup otherwise -- the one place the SDK looks a name up on a caller's behalf.
        target = services.GetService<FathomDiscovery>()?.Resolve(target, lookup: true) ?? SnmpAddress.Resolve(target);
        ILogger? wire = loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Wire, path ?? target.Name));
        if (wire is not null) ExchangeLog.Opened(wire, target.Name, target);
        // The target's resilience -- retransmit, breaker, deadline -- sits at its exchange, beneath either channel, and
        // is the engine's: one pipeline per target's words, so a recomposed target with the same words keeps its breaker.
        return engine.CreateChannel(target, resilience, Substrate(path), FathomResilience.Named(target, resilience, Pipelines()), wire);
    }

    // The named pipelines as the engine should see them. A reload binds new option objects even for a pipeline whose
    // words did not change, and the engine keys a target's pipeline by them: handed on as they are, any change anywhere
    // in the config would build every such target a new pipeline and forget its breaker (design review DI-06).
    // So the object first seen for a name's words is the one handed on for as long as the words stay the same.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Words, FathomResilienceOptions Pipeline)> _pipelines = new(StringComparer.OrdinalIgnoreCase);
    // A reference, so a channel minted on another thread reads either the last graph's answer or this one's, never half of each.
    private Tuple<FathomConfig, IDictionary<string, FathomResilienceOptions>>? _settled;

    private IDictionary<string, FathomResilienceOptions> Pipelines()
    {
        FathomConfig graph = options.CurrentValue;
        if (Volatile.Read(ref _settled) is { } settled && ReferenceEquals(settled.Item1, graph)) return settled.Item2;
        if (graph.Resilience.Count == 0) return graph.Resilience;

        FathomConfig.ToDictionary(graph).TryGetValue(nameof(FathomConfig.Resilience), out object? written);
        var stable = new Dictionary<string, FathomResilienceOptions>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, FathomResilienceOptions pipeline) in graph.Resilience)
        {
            var said = new System.Text.StringBuilder();
            SnmpAgentHostFactory.Flatten((written as IReadOnlyDictionary<string, object?>)?.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value, string.Empty, said);
            string words = said.ToString();
            stable[name] = _pipelines.AddOrUpdate(name, (words, pipeline), (_, kept) => kept.Words == words ? kept : (words, pipeline)).Pipeline;
        }

        foreach (string gone in _pipelines.Keys.Where(name => !stable.ContainsKey(name))) _pipelines.TryRemove(gone, out _);
        Volatile.Write(ref _settled, Tuple.Create(graph, (IDictionary<string, FathomResilienceOptions>)stable));
        return stable;
    }
}
