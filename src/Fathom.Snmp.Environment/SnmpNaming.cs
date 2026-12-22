// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// Lets a tree be asked in MIB names — <c>env.GetAsync("sysDescr")</c> — by resolving whatever arrives
/// unresolved before it travels any further down.
/// </summary>
/// <remarks>
/// <para>
/// A bare string becomes a <see cref="SnmpObjectReference"/> through an implicit conversion at the call
/// site, which has no MIB to consult, so it arrives carrying a name and no OID. Without this the request
/// went out asking for an empty OID and quietly returned nothing — a wrong answer that looks like an empty
/// one, which is the worst kind.
/// </para>
/// <para>
/// It resolves at the <b>top</b> and once. Everything below then sees positions only, which is what lets a
/// variable branch decide what it covers by comparing arcs, and keeps names off the polling path entirely.
/// </para>
/// </remarks>
public static class SnmpNaming
{
    /// <summary>This node, but able to be asked in names.</summary>
    /// <param name="inner">The node to wrap.</param>
    /// <param name="mib">The MIB names resolve against.</param>
    public static IFathomNode WithNames(this IFathomNode inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(mib);
        return new NamedNode(inner, mib);
    }

    /// <summary>This scope, and every scope and target reached through it, able to be asked in names.</summary>
    /// <param name="inner">The scope to wrap.</param>
    /// <param name="mib">The MIB names resolve against.</param>
    public static IFathomScope WithNames(this IFathomScope inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new FathomDecoratedScope(inner, node => node.WithNames(mib));
    }

    /// <inheritdoc cref="WithNames(IFathomScope, SnmpMib)"/>
    public static IFathomTargetNode WithNames(this IFathomTargetNode inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new FathomDecoratedTargetNode(inner, node => node.WithNames(mib));
    }

    /// <inheritdoc cref="WithNames(IFathomScope, SnmpMib)"/>
    public static ISnmpVariableScope WithNames(this ISnmpVariableScope inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SnmpDecoratedVariableScope(inner, node => node.WithNames(mib));
    }

    /// <inheritdoc cref="WithNames(IFathomScope, SnmpMib)"/>
    public static IFathomEnvironment WithNames(this IFathomEnvironment inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new FathomDecoratedEnvironment(inner, node => node.WithNames(mib));
    }

    private sealed class NamedNode(IFathomNode inner, SnmpMib mib) : IFathomNode
    {
        public IReadOnlyList<IFathomNode> Children => inner.Children;

        public FathomPollOverrides? PollOverrides => inner.PollOverrides;

        /// <inheritdoc/>
        public Microsoft.Extensions.Configuration.IConfiguration Configuration => inner.Configuration;

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => inner.AskAsync(mib, objects, cancellationToken);                       // a name means every instance it names

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
            => inner.WalkAsync(mib.Resolve(root), cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> SetAsync(
            IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => SnmpWrites.Through(inner, mib, "node", values, cancellationToken);

        public FathomMonitor Observe(FathomPollPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            return inner.Observe(plan with { Objects = mib.Resolve(plan.Objects) });
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
