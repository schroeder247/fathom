// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0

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
        return resolved.IsResolved ? resolved : throw mib.Unknown(reference.Name);
    }

    /// <summary>
    /// <b>The instance a write of this reference changes.</b> A scalar's name means its one instance, <c>.0</c>
    /// (RFC 2578 §7.1.12): <c>sysLocation</c> writes <c>sysLocation.0</c>, as it reads it. Anything else is written
    /// exactly as given — a column's instance names its row (<c>ifAdminStatus.3</c>); a column alone names no one
    /// instance, and the agent says so. What a confirmation names, so it names what will change.
    /// </summary>
    /// <param name="mib">The MIB that says what the reference is.</param>
    /// <param name="reference">What the caller asked to write.</param>
    public static SnmpObjectReference Instance(this SnmpMib mib, SnmpObjectReference reference)
    {
        ArgumentNullException.ThrowIfNull(mib);
        SnmpObjectReference resolved = mib.Resolve(reference);
        return mib.Find(resolved.Oid) is { Kind: MibNodeKind.Scalar } scalar && scalar.Oid == resolved.Oid
            ? new SnmpObjectReference($"{scalar.Name}.0", resolved.Oid.Append(0))
            : resolved;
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

        public FathomMonitor Observe(FathomPollPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            return inner.Observe(plan with { Objects = mib.Resolve(plan.Objects) });
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
