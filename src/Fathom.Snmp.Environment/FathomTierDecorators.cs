// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A decoration that keeps the tier it wraps.</b> One node decoration — logging, naming, anything that
/// wraps the verbs — applied to a scope, and applied again to every scope and target reached through
/// it, so <c>env.Logged(log).Scopes["dc-a"]["core-1"]</c> is still logged and still a target. The structure
/// passes through untouched; only behaviour is wrapped.
/// </summary>
/// <param name="inner">The scope wrapped.</param>
/// <param name="decorate">The decoration, applied to this node and to every node navigated to.</param>
/// <param name="wire">The same decoration for a target's channel, so a client the target mints carries it too; <see langword="null"/> when it is said on nodes only.</param>
internal class FathomDecoratedScope(IFathomScope inner, Func<IFathomNode, IFathomNode> decorate, Func<ISnmpChannel, ISnmpChannel>? wire = null) : IFathomScope, ISnmpFanOut, IMibNaming
{
    private readonly IFathomNode _behaviour = decorate(inner);

    /// <summary>The decoration, for the tiers beneath to apply again.</summary>
    protected Func<IFathomNode, IFathomNode> Decoration => decorate;

    /// <summary>The decoration for a channel lent from beneath, if it has one.</summary>
    internal Func<ISnmpChannel, ISnmpChannel>? WireDecoration => wire;

    SnmpMib? IMibNaming.NamingMib => (inner as IMibNaming)?.NamingMib;

    int ISnmpFanOut.Devices => inner is ISnmpFanOut below ? below.Devices : inner.Count;

    /// <inheritdoc/>
    public string Name => inner.Name;

    /// <inheritdoc/>
    /// <remarks>Each one decorated as its own tier, as what the indexers hand out is: a guard set here holds for everything reached from here.</remarks>
    public IReadOnlyList<IFathomNode> Children => [.. inner.Children.Select(Decorated)];

    // A child as the tier it is, still that tier.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a decoration owns nothing: what it wraps is the tree's, which disposes it")]
    private IFathomNode Decorated(IFathomNode child) => child switch
    {
        IFathomTargetNode target => new FathomDecoratedTargetNode(target, decorate, wire),
        IFathomEnvironment environment => new FathomDecoratedEnvironment(environment, decorate, wire),
        IFathomScope scope => new FathomDecoratedScope(scope, decorate, wire),
        ISnmpVariableScope branch => new SnmpDecoratedVariableScope(branch, decorate),
        _ => decorate(child),
    };

    /// <inheritdoc/>
    public FathomPollOverrides? PollOverrides => inner.PollOverrides;

    /// <inheritdoc/>
    public Microsoft.Extensions.Configuration.IConfiguration Configuration => inner.Configuration;

    /// <inheritdoc/>
    public FathomTargetCollection Targets => new(inner.Targets.Select(target => (IFathomTargetNode)new FathomDecoratedTargetNode(target, decorate, wire)), Name);

    /// <inheritdoc/>
    public FathomScopeCollection Scopes => new(inner.Scopes.Select(scope => new FathomDecoratedScope(scope, decorate, wire)));

    /// <inheritdoc/>
    public int Count => inner.Count;

    /// <inheritdoc/>
    public IFathomTargetNode this[int index] => new FathomDecoratedTargetNode(inner[index], decorate, wire);

    /// <inheritdoc/>
    public IFathomTargetNode this[string name] => new FathomDecoratedTargetNode(inner[name], decorate, wire);

    /// <inheritdoc/>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomTargetNode? node)
    {
        if (inner.TryGet(name, out IFathomTargetNode? found))
        {
            node = new FathomDecoratedTargetNode(found, decorate, wire);
            return true;
        }

        node = null;
        return false;
    }

    /// <inheritdoc/>
    public IFathomScope Where(Func<SnmpTarget, bool> predicate) => new FathomDecoratedScope(inner.Where(predicate), decorate, wire);

    /// <inheritdoc/>
    public IEnumerator<IFathomTargetNode> GetEnumerator()
        => inner.Select(target => (IFathomTargetNode)new FathomDecoratedTargetNode(target, decorate, wire)).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => _behaviour.GetAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
        => _behaviour.WalkAsync(root, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        => _behaviour.SetAsync(values, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Forwarded like the others, and for a reason worth stating: <c>QueryAsync</c> has a default
    /// implementation, so a decorator that did not forward it still compiled and still answered correctly --
    /// by falling back to <c>GetAsync</c>, which reaches the wrapped node through the unplanned verb and
    /// silently drops the pruning for everything beneath it. Correct, slower, and invisible.
    /// </remarks>
    public IAsyncEnumerable<SnmpVariableSample> QueryAsync(
        FathomQuery query, CancellationToken cancellationToken = default)
        => _behaviour.QueryAsync(query, cancellationToken);

    /// <inheritdoc/>
    public FathomMonitor Watch(FathomPollPlan plan) => _behaviour.Watch(plan);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _behaviour.DisposeAsync();   // the decoration forwards to what it wraps
}

/// <summary>A decorated target: the decorated scope of one, plus the target it reaches.</summary>
internal sealed class FathomDecoratedTargetNode(IFathomTargetNode inner, Func<IFathomNode, IFathomNode> decorate, Func<ISnmpChannel, ISnmpChannel>? wire = null)
    : FathomDecoratedScope(inner, decorate, wire), IFathomTargetNode, ISnmpTargetSource
{
    /// <inheritdoc/>
    public SnmpTarget Target => inner.Target;

    /// <inheritdoc/>
    public string? Path => inner.Path;

    /// <inheritdoc/>
    public FathomTargetResilience Resilience => inner.Resilience;

    /// <inheritdoc/>
    public SnmpVariableScopeCollection Variables
        => new(inner.Variables.Select(branch => new SnmpDecoratedVariableScope(branch, Decoration)), inner.Variables.Mib);

    /// <inheritdoc/>
    public IReadOnlyList<FathomPull> Pulls => inner.Pulls;

    /// <inheritdoc/>
    public FathomPollOverrides? Enforced => inner.Enforced;

    /// <inheritdoc/>
    public IReadOnlyList<FathomInForce> InForce => inner.InForce;

    /// <summary>The node this decorates: what a module client is minted from.</summary>
    internal IFathomTargetNode Undecorated => inner;
}

/// <summary>A decorated branch: the leaf, still the leaf, with its verbs wrapped.</summary>
internal sealed class SnmpDecoratedVariableScope(ISnmpVariableScope inner, Func<IFathomNode, IFathomNode> decorate) : ISnmpVariableScope
{
    private readonly IFathomNode _behaviour = decorate(inner);

    /// <inheritdoc/>
    public SnmpObjectReference Branch => inner.Branch;

    /// <inheritdoc/>
    public IReadOnlyList<IFathomNode> Children => inner.Children;

    /// <inheritdoc/>
    public FathomPollOverrides? PollOverrides => inner.PollOverrides;

    /// <inheritdoc/>
    public Microsoft.Extensions.Configuration.IConfiguration Configuration => inner.Configuration;

    /// <inheritdoc/>
    public FathomPollPlan Refine(FathomPollPlan plan) => inner.Refine(plan);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => _behaviour.GetAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
        => _behaviour.WalkAsync(root, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        => _behaviour.SetAsync(values, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Forwarded like the others, and for a reason worth stating: <c>QueryAsync</c> has a default
    /// implementation, so a decorator that did not forward it still compiled and still answered correctly --
    /// by falling back to <c>GetAsync</c>, which reaches the wrapped node through the unplanned verb and
    /// silently drops the pruning for everything beneath it. Correct, slower, and invisible.
    /// </remarks>
    public IAsyncEnumerable<SnmpVariableSample> QueryAsync(
        FathomQuery query, CancellationToken cancellationToken = default)
        => _behaviour.QueryAsync(query, cancellationToken);

    /// <inheritdoc/>
    public FathomMonitor Watch(FathomPollPlan plan) => _behaviour.Watch(plan);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _behaviour.DisposeAsync();
}

/// <summary>A decorated environment: the decorated root, still the root.</summary>
internal sealed class FathomDecoratedEnvironment(IFathomEnvironment inner, Func<IFathomNode, IFathomNode> decorate, Func<ISnmpChannel, ISnmpChannel>? wire = null)
    : FathomDecoratedScope(inner, decorate, wire), IFathomEnvironment
{
    /// <inheritdoc/>
    public SnmpMib Mib => inner.Mib;

    /// <inheritdoc/>
    public new IFathomScope this[string name] => TryGetValue(name, out IFathomScope? site) ? site : inner[name];   // the inner one says why not

    /// <inheritdoc/>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IFathomScope? site) => Scopes.TryGet(name, out site);
}
