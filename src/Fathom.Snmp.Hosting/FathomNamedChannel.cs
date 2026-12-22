// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The device a name means, as a channel that follows it</b> — what <c>[FromKeyedServices("core-1")] ISnmpChannel</c>
/// injects, and what a keyed module client holds. One per name for the container's life, as a named
/// <c>HttpClient</c>'s handler is the factory's and not the caller's: every call asks the live configuration which
/// device the name means now, so a reload that moves the device, changes its credentials or recomposes the tree is
/// followed without a new resolution.
/// </summary>
/// <remarks>
/// <para>
/// A name means one device the configuration declares. With a tree, the tree's node lends its own channel, so the
/// tree's breaker and the injected channel's are the same breaker; without one, the factory mints a channel to the
/// declared target over the process's <see cref="SnmpEngine"/>, settled exactly as the tree would settle it. A name
/// that two targets share, or none has, is refused naming what it found.
/// </para>
/// <para>
/// The view owns nothing a caller must release: what the factory minted for it is closed with the container, and a
/// lent channel stays its node's. Disposing it is harmless and ends nothing, <c>await using</c> included, as disposing
/// a factory's <c>HttpClient</c> never ends its handler: that is what lets the container hold it as a singleton
/// and a module client over it be one too. A channel from <see cref="ISnmpChannelFactory.Create(string)"/> is the
/// other rule, the caller's own to dispose. Safe to call from any thread.
/// </para>
/// </remarks>
internal sealed class FathomNamedChannel : ISnmpChannel, IFathomCircuit, IMibNaming
{
    private readonly string _name;
    private readonly IServiceProvider _provider;
    private readonly IOptionsMonitor<FathomConfiguration> _options;
    // The tree's side of a name, when the container composes one; it resolves the tree per call, the container's to close.
    private readonly IFathomChannelLender? _lender;
    private readonly Lock _minting = new();

    // What the factory minted for the graph it was minted under. A reload writes a new graph, so a new graph is a new mint;
    // the tree's lent channel is never kept here, because the tree recomposes on its own schedule.
    private (FathomConfiguration Graph, ISnmpChannel Channel)? _minted;
    private bool _disposed;

    private FathomNamedChannel(string name, IServiceProvider provider)
    {
        _name = name;
        _provider = provider;
        _options = provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>();
        _lender = provider.GetService<IFathomChannelLender>();
    }

    /// <summary>The view of the name <paramref name="key"/> is, checked once now so an unknown name fails at resolution.</summary>
    internal static FathomNamedChannel Following(IServiceProvider provider, object? key)
    {
        ArgumentNullException.ThrowIfNull(provider);
        string name = key as string
            ?? throw new InvalidOperationException($"a keyed SNMP channel is keyed by a device's name in the configuration; '{key}' is not a name");
        FathomNamedChannel channel = new(name, provider);
        _ = channel.Current;
        provider.GetRequiredService<FathomNamedChannels>().Own(channel);
        return channel;
    }

    /// <inheritdoc/>
    public SnmpTarget Target => Current.Target;

    /// <summary>What the device's channel names with now: the container's MIB, the modules its configuration loads included.</summary>
    SnmpMib? IMibNaming.NamingMib => Current.NamesWith();

    /// <inheritdoc/>
    public FathomCircuit Circuit => (Current as IFathomCircuit)?.Circuit ?? FathomCircuit.None;

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => Current.GetAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
        => Current.WalkAsync(root, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        => Current.SetAsync(values, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetNextAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => Current.GetNextAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
        IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
        => Current.GetBulkAsync(objects, nonRepeaters, maxRepetitions, cancellationToken);

    /// <summary>Ends nothing: the view is the container's, and every holder of the name shares it (design review DI-05).</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The container's own close, at its end: what the factory minted for this name is released.</summary>
    internal ValueTask CloseAsync()
    {
        ISnmpChannel? minted;
        lock (_minting)
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            minted = _minted?.Channel;
            _minted = null;
        }

        return minted?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    // The device the name means under the live graph: the tree's own node when there is a tree, else the declared target.
    private ISnmpChannel Current
    {
        get
        {
            FathomConfiguration graph = _options.CurrentValue;
            if (_lender?.Lend(_name) is { } lent) return lent;

            lock (_minting)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_minted is { } kept && ReferenceEquals(kept.Graph, graph)) return kept.Channel;
                ISnmpChannel channel = _provider.GetRequiredService<ISnmpChannelFactory>().Create(_name);
                ISnmpChannel? superseded = _minted?.Channel;
                _minted = (graph, channel);
                // The graph before this one is no longer in force, so what was minted under it is released; the wire
                // beneath is the engine's and stays. Its decorators release what they hold, and none of ours blocks.
                if (superseded is not null) _ = superseded.DisposeAsync().AsTask().ContinueWith(static closed => _ = closed.Exception, TaskScheduler.Default);
                return channel;
            }
        }
    }
}

/// <summary>
/// <b>Who closes the keyed channels</b>: the container, once, at its end. A view's own <c>DisposeAsync</c> ends
/// nothing, so a caller's <c>await using</c> cannot take a name away from everyone else who holds it.
/// </summary>
internal sealed class FathomNamedChannels : IAsyncDisposable
{
    private readonly System.Collections.Concurrent.ConcurrentBag<FathomNamedChannel> _views = [];

    internal void Own(FathomNamedChannel view) => _views.Add(view);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        while (_views.TryTake(out FathomNamedChannel? view)) await view.CloseAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// <b>The tree's side of a name</b>: a target node's own channel, lent, when the container composes a tree and the tree
/// holds the name. The layer above registers it (<c>AddFathom</c>), so a keyed channel finds the tree's node first and the
/// tree's breaker and the injected channel's are one breaker; without a tree there is none, and the factory mints.
/// </summary>
internal interface IFathomChannelLender
{
    /// <summary>The node's channel under <paramref name="name"/>, lent so disposing it closes nothing; <see langword="null"/> when the tree has no such target.</summary>
    /// <param name="name">The target's name.</param>
    ISnmpChannel? Lend(string name);
}
