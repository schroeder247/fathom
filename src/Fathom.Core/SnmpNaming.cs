// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// Lets a tree be asked in MIB names — <c>env.GetAsync("sysDescr.0")</c> — by resolving whatever arrives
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
    public static ISnmpNode WithNames(this ISnmpNode inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(mib);
        return new NamedNode(inner, mib);
    }

    /// <summary>This scope, and every scope and target reached through it, able to be asked in names.</summary>
    /// <param name="inner">The scope to wrap.</param>
    /// <param name="mib">The MIB names resolve against.</param>
    public static ISnmpScope WithNames(this ISnmpScope inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SnmpDecoratedScope(inner, node => node.WithNames(mib));
    }

    /// <inheritdoc cref="WithNames(ISnmpScope, SnmpMib)"/>
    public static ISnmpTargetNode WithNames(this ISnmpTargetNode inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SnmpDecoratedTargetNode(inner, node => node.WithNames(mib));
    }

    /// <inheritdoc cref="WithNames(ISnmpScope, SnmpMib)"/>
    public static ISnmpVariableScope WithNames(this ISnmpVariableScope inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SnmpDecoratedVariableScope(inner, node => node.WithNames(mib));
    }

    /// <inheritdoc cref="WithNames(ISnmpScope, SnmpMib)"/>
    public static ISnmpEnvironment WithNames(this ISnmpEnvironment inner, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SnmpDecoratedEnvironment(inner, node => node.WithNames(mib));
    }

    /// <summary>
    /// Resolve every unresolved reference, or say plainly which one could not be.
    /// </summary>
    /// <param name="mib">The MIB to resolve against.</param>
    /// <param name="objects">What the caller asked for.</param>
    public static IReadOnlyList<SnmpObjectReference> Resolve(
        this SnmpMib mib, IReadOnlyList<SnmpObjectReference> objects)
    {
        ArgumentNullException.ThrowIfNull(mib);
        ArgumentNullException.ThrowIfNull(objects);

        // The common case is that everything is already a position, so nothing is allocated for it.
        return objects.All(o => o.IsResolved) ? objects : [.. objects.Select(mib.Resolve)];
    }

    /// <summary>Resolve one reference, or throw naming it.</summary>
    /// <param name="mib">The MIB to resolve against.</param>
    /// <param name="reference">What the caller asked for.</param>
    public static SnmpObjectReference Resolve(this SnmpMib mib, SnmpObjectReference reference)
    {
        ArgumentNullException.ThrowIfNull(mib);
        if (reference.IsResolved) return reference;

        SnmpObjectReference resolved = mib.Reference(reference.Name);
        return resolved.IsResolved ? resolved : throw new SnmpUnknownObjectException(reference.Name);
    }

    private sealed class NamedNode(ISnmpNode inner, SnmpMib mib) : ISnmpNode
    {
        public IReadOnlyList<ISnmpNode> Children => inner.Children;

        public SnmpPollOverrides? PollOverrides => inner.PollOverrides;

        /// <inheritdoc/>
        public Microsoft.Extensions.Configuration.IConfiguration Configuration => inner.Configuration;

        public IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => inner.GetAsync(mib.Resolve(objects), cancellationToken);

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default)
            => inner.WalkAsync(mib.Resolve(root), cancellationToken);

        public SnmpMonitor Observe(SnmpPollPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            return inner.Observe(plan with { Objects = mib.Resolve(plan.Objects) });
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
