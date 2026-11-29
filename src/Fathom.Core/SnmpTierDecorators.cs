// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A decoration that keeps the tier it wraps.</b> One node decoration — logging, naming, anything that
/// wraps the three verbs — applied to a scope, and applied again to every scope and target reached through
/// it, so <c>env.Logged(log).Scopes["dc-a"]["core-1"]</c> is still logged and still a target. The structure
/// passes through untouched; only behaviour is wrapped.
/// </summary>
/// <param name="inner">The scope wrapped.</param>
/// <param name="decorate">The decoration, applied to this node and to every node navigated to.</param>
internal class SnmpDecoratedScope(ISnmpScope inner, Func<ISnmpNode, ISnmpNode> decorate) : ISnmpScope
{
    private readonly ISnmpNode _behaviour = decorate(inner);

    /// <summary>The decoration, for the tiers beneath to apply again.</summary>
    protected Func<ISnmpNode, ISnmpNode> Decoration => decorate;

    /// <inheritdoc/>
    public string Name => inner.Name;

    /// <inheritdoc/>
    public IReadOnlyList<ISnmpNode> Children => inner.Children;

    /// <inheritdoc/>
    public SnmpPollOverrides? PollOverrides => inner.PollOverrides;

    /// <inheritdoc/>
    public Microsoft.Extensions.Configuration.IConfiguration Configuration => inner.Configuration;

    /// <inheritdoc/>
    public SnmpTargetCollection Targets => inner.Targets;

    /// <inheritdoc/>
    public SnmpScopeCollection Scopes => new(inner.Scopes.Select(scope => new SnmpDecoratedScope(scope, decorate)));

    /// <inheritdoc/>
    public int Count => inner.Count;

    /// <inheritdoc/>
    public ISnmpTargetNode this[int index] => new SnmpDecoratedTargetNode(inner[index], decorate);

    /// <inheritdoc/>
    public ISnmpTargetNode this[string name] => new SnmpDecoratedTargetNode(inner[name], decorate);

    /// <inheritdoc/>
    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ISnmpTargetNode? node)
    {
        if (inner.TryGet(name, out ISnmpTargetNode? found))
        {
            node = new SnmpDecoratedTargetNode(found, decorate);
            return true;
        }

        node = null;
        return false;
    }

    /// <inheritdoc/>
    public ISnmpScope Where(Func<SnmpTarget, bool> predicate) => new SnmpDecoratedScope(inner.Where(predicate), decorate);

    /// <inheritdoc/>
    public IEnumerator<ISnmpTargetNode> GetEnumerator()
        => inner.Select(target => (ISnmpTargetNode)new SnmpDecoratedTargetNode(target, decorate)).GetEnumerator();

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
    /// <remarks>
    /// Forwarded like the other two, and for a reason worth stating: <c>QueryAsync</c> has a default
    /// implementation, so a decorator that did not forward it still compiled and still answered correctly --
    /// by falling back to <c>GetAsync</c>, which reaches the wrapped node through the unplanned verb and
    /// silently drops the pruning for everything beneath it. Correct, slower, and invisible.
    /// </remarks>
    public IAsyncEnumerable<SnmpVariableSample> QueryAsync(
        SnmpQuery query, CancellationToken cancellationToken = default)
        => _behaviour.QueryAsync(query, cancellationToken);

    /// <inheritdoc/>
    public SnmpMonitor Observe(SnmpPollPlan plan) => _behaviour.Observe(plan);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _behaviour.DisposeAsync();   // the decoration forwards to what it wraps
}

/// <summary>A decorated target: the decorated scope of one, plus the target it reaches.</summary>
internal sealed class SnmpDecoratedTargetNode(ISnmpTargetNode inner, Func<ISnmpNode, ISnmpNode> decorate)
    : SnmpDecoratedScope(inner, decorate), ISnmpTargetNode
{
    /// <inheritdoc/>
    public SnmpTarget Target => inner.Target;

    /// <inheritdoc/>
    public SnmpVariableScopeCollection Variables
        => new(inner.Variables.Select(branch => new SnmpDecoratedVariableScope(branch, Decoration)), inner.Variables.Mib);

    /// <inheritdoc/>
    public IReadOnlySet<string> Watches => inner.Watches;

    /// <inheritdoc/>
    public SnmpPollOverrides? Enforced => inner.Enforced;

    /// <summary>The node this decorates: what a module client is minted from.</summary>
    internal ISnmpTargetNode Undecorated => inner;
}

/// <summary>A decorated branch: the leaf, still the leaf, with its verbs wrapped.</summary>
internal sealed class SnmpDecoratedVariableScope(ISnmpVariableScope inner, Func<ISnmpNode, ISnmpNode> decorate) : ISnmpVariableScope
{
    private readonly ISnmpNode _behaviour = decorate(inner);

    /// <inheritdoc/>
    public SnmpObjectReference Branch => inner.Branch;

    /// <inheritdoc/>
    public IReadOnlyList<ISnmpNode> Children => inner.Children;

    /// <inheritdoc/>
    public SnmpPollOverrides? PollOverrides => inner.PollOverrides;

    /// <inheritdoc/>
    public Microsoft.Extensions.Configuration.IConfiguration Configuration => inner.Configuration;

    /// <inheritdoc/>
    public SnmpPollPlan Refine(SnmpPollPlan plan) => inner.Refine(plan);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        => _behaviour.GetAsync(objects, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
        => _behaviour.WalkAsync(root, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Forwarded like the other two, and for a reason worth stating: <c>QueryAsync</c> has a default
    /// implementation, so a decorator that did not forward it still compiled and still answered correctly --
    /// by falling back to <c>GetAsync</c>, which reaches the wrapped node through the unplanned verb and
    /// silently drops the pruning for everything beneath it. Correct, slower, and invisible.
    /// </remarks>
    public IAsyncEnumerable<SnmpVariableSample> QueryAsync(
        SnmpQuery query, CancellationToken cancellationToken = default)
        => _behaviour.QueryAsync(query, cancellationToken);

    /// <inheritdoc/>
    public SnmpMonitor Observe(SnmpPollPlan plan) => _behaviour.Observe(plan);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _behaviour.DisposeAsync();
}

/// <summary>A decorated environment: the decorated root, still the root.</summary>
internal sealed class SnmpDecoratedEnvironment(ISnmpEnvironment inner, Func<ISnmpNode, ISnmpNode> decorate)
    : SnmpDecoratedScope(inner, decorate), ISnmpEnvironment
{
    /// <inheritdoc/>
    public SnmpMib Mib => inner.Mib;

    /// <inheritdoc/>
    public new ISnmpScope this[string name] => TryGetValue(name, out ISnmpScope? site) ? site : inner[name];   // the inner one says why not

    /// <inheritdoc/>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ISnmpScope? site) => Scopes.TryGet(name, out site);
}
