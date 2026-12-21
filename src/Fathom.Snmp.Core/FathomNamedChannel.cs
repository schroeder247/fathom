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
/// A name means one of three things, and only one: a channel profile (<c>Channels:</c>), minted by the factory; a
/// target in the tree, when the container composes one, which lends its own channel so the tree's breaker and the
/// injected channel's are the same breaker; or, without a tree, a target the graph declares, minted over the
/// process's <see cref="SnmpEngine"/> exactly as the tree would settle it. A name that is two of them, or none, is
/// refused naming what it found.
/// </para>
/// <para>
/// The view owns nothing a caller must release: what the factory minted for it is closed with the container, and a
/// lent channel stays its node's. Disposing it early is harmless, which is what lets the container hold it as a
/// singleton and a module client over it be one too.
/// </para>
/// </remarks>
internal sealed class FathomNamedChannel : ISnmpChannel, IFathomCircuit
{
    private readonly string _name;
    private readonly IServiceProvider _provider;
    private readonly IOptionsMonitor<FathomConfiguration> _options;
    // Whether the container composes a tree: asked once; the tree itself is resolved per call, the container's to close.
    private readonly bool _tree;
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
        _tree = provider.GetService<IServiceProviderIsService>()?.IsService(typeof(FathomEnvironments)) ?? false;
    }

    /// <summary>The view of the name <paramref name="key"/> is, checked once now so an unknown name fails at resolution.</summary>
    internal static FathomNamedChannel Following(IServiceProvider provider, object? key)
    {
        ArgumentNullException.ThrowIfNull(provider);
        string name = key as string
            ?? throw new InvalidOperationException($"a keyed SNMP channel is keyed by a device's name in the configuration; '{key}' is not a name");
        FathomNamedChannel channel = new(name, provider);
        _ = channel.Current;
        return channel;
    }

    /// <inheritdoc/>
    public SnmpTarget Target => Current.Target;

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

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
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

    // The device the name means under the live graph.
    private ISnmpChannel Current
    {
        get
        {
            FathomConfiguration graph = _options.CurrentValue;
            bool profile = graph.Channels.ContainsKey(_name);
            IFathomTargetNode? node = null;
            bool inTree = _tree && _provider.GetRequiredService<FathomEnvironments>().Targets.TryGetValue(_name, out node);
            if (profile && inTree)
                throw new InvalidOperationException($"'{_name}' is both a channel profile and a target in the tree; a name means one device, so rename one of them");
            if (inTree) return MibClients.Lend(node!);

            lock (_minting)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_minted is { } kept && ReferenceEquals(kept.Graph, graph)) return kept.Channel;
                ISnmpChannel channel = profile ? Factory.Create(_name) : Declared(graph);
                _minted = (graph, channel);
                return channel;
            }
        }
    }

    private ISnmpChannelFactory Factory => _provider.GetRequiredService<ISnmpChannelFactory>();

    // Without a tree: the target the graph declares by that name, settled exactly as the tree would settle it.
    private ISnmpChannel Declared(FathomConfiguration graph)
    {
        IReadOnlyList<(string Path, FathomEnvironmentComposition.SnmpSettled Settled)> all =
            FathomEnvironmentComposition.Settled(graph, _provider.GetService<SnmpMib>() ?? SnmpMib.Default);
        (string Path, FathomEnvironmentComposition.SnmpSettled Settled)[] named =
            [.. all.Where(one => string.Equals(one.Settled.Shaped.Target.Name, _name, StringComparison.OrdinalIgnoreCase))];
        if (named.Length > 1)
            throw new InvalidOperationException($"'{_name}' names {named.Length} targets, at {string.Join(", ", named.Select(one => one.Path))}; a name means one device, so rename one of them");
        if (named.Length == 0)
            throw new InvalidOperationException(!_tree
                ? $"no channel profile named '{_name}' is registered, and the configuration declares no target named '{_name}'"
                : $"no channel profile named '{_name}' is registered, and no target in the tree is named '{_name}'");

        FathomEnvironmentComposition.SnmpSettled settled = named[0].Settled;
        SnmpTarget target = settled.Shaped.Target;
        return Factory.Create(target, $"{settled.Parent}.{target.Name}", settled.Shaped.Resilience);
    }
}
