// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>A guard on a level holds for everything beneath it</b>: <c>site.AsReadOnly()</c> and
/// <c>site.WithinSubtree("system")</c> say on a scope what <see cref="SnmpChannelDecorators"/> says on one channel, and what
/// is reached from there — a scope, a target, a branch, a module client — is guarded the same.
/// </summary>
/// <remarks>
/// What comes back is a view: the tree it was asked of is unchanged, and whoever holds that still reads and writes as it
/// did. A refusal is a <see cref="SnmpRefusedException"/>, thrown before anything is sent to any device.
/// </remarks>
public static class FathomGuards
{
    /// <summary>This scope, with writes refused here, on everything reached from it, and on every client a target beneath it mints.</summary>
    /// <param name="scope">What to guard.</param>
    public static IFathomScope AsReadOnly(this IFathomScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return new FathomDecoratedScope(scope, static node => new ReadOnlyNode(node), static channel => channel.AsReadOnly());
    }

    /// <summary>This scope, confined to one or more subtrees, with everything reached from it.</summary>
    /// <param name="scope">What to confine.</param>
    /// <param name="subtrees">Where it may read and write. A MIB name or a dotted OID.</param>
    public static IFathomScope WithinSubtree(this IFathomScope scope, params SnmpObjectReference[] subtrees)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(subtrees);
        var confinement = new SnmpConfinement(scope.NamesWith(), subtrees);
        return new FathomDecoratedScope(scope, node => new ConfinedNode(node, confinement), channel => channel.Within(confinement));
    }

    /// <summary>This environment, with writes refused here, on everything reached from it, and on every client a target beneath it mints.</summary>
    /// <param name="environment">What to guard.</param>
    public static IFathomEnvironment AsReadOnly(this IFathomEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return new FathomDecoratedEnvironment(environment, static node => new ReadOnlyNode(node), static channel => channel.AsReadOnly());
    }

    /// <summary>This environment, confined to one or more subtrees, with everything reached from it.</summary>
    /// <param name="environment">What to confine.</param>
    /// <param name="subtrees">Where it may read and write. A MIB name or a dotted OID.</param>
    public static IFathomEnvironment WithinSubtree(this IFathomEnvironment environment, params SnmpObjectReference[] subtrees)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(subtrees);
        var confinement = new SnmpConfinement(environment.NamesWith(), subtrees);
        return new FathomDecoratedEnvironment(environment, node => new ConfinedNode(node, confinement), channel => channel.Within(confinement));
    }

    /// <summary>This target, with writes refused here, on everything reached from it, and on every client a target beneath it mints.</summary>
    /// <param name="target">What to guard.</param>
    public static IFathomTargetNode AsReadOnly(this IFathomTargetNode target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new FathomDecoratedTargetNode(target, static node => new ReadOnlyNode(node), static channel => channel.AsReadOnly());
    }

    /// <summary>This target, confined to one or more subtrees, with everything reached from it.</summary>
    /// <param name="target">What to confine.</param>
    /// <param name="subtrees">Where it may read and write. A MIB name or a dotted OID.</param>
    public static IFathomTargetNode WithinSubtree(this IFathomTargetNode target, params SnmpObjectReference[] subtrees)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(subtrees);
        var confinement = new SnmpConfinement(target.NamesWith(), subtrees);
        return new FathomDecoratedTargetNode(target, node => new ConfinedNode(node, confinement), channel => channel.Within(confinement));
    }

    /// <summary>This branch, with writes refused here.</summary>
    /// <param name="branch">What to guard.</param>
    public static ISnmpVariableScope AsReadOnly(this ISnmpVariableScope branch)
    {
        ArgumentNullException.ThrowIfNull(branch);
        return new SnmpDecoratedVariableScope(branch, static node => new ReadOnlyNode(node));
    }

    /// <summary>This branch, confined to one or more subtrees.</summary>
    /// <param name="branch">What to confine.</param>
    /// <param name="subtrees">Where it may read and write. A MIB name or a dotted OID.</param>
    public static ISnmpVariableScope WithinSubtree(this ISnmpVariableScope branch, params SnmpObjectReference[] subtrees)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(subtrees);
        var confinement = new SnmpConfinement(branch.NamesWith(), subtrees);
        return new SnmpDecoratedVariableScope(branch, node => new ConfinedNode(node, confinement));
    }

    private static string Name(IFathomNode node) => node switch
    {
        IFathomScope scope => scope.Name,
        ISnmpVariableScope branch => branch.Branch.Name,
        _ => node.GetType().Name,
    };

    /// <summary>Every verb passed to the node beneath, so a guard says only what it guards.</summary>
    private abstract class GuardedNode(IFathomNode inner) : IFathomNode
    {
        protected IFathomNode Inner => inner;

        public IReadOnlyList<IFathomNode> Children => inner.Children;

        public FathomPollOverrides? PollOverrides => inner.PollOverrides;

        public IConfiguration Configuration => inner.Configuration;

        public virtual IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => inner.GetAsync(objects, cancellationToken);

        public virtual IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => inner.WalkAsync(root, cancellationToken);

        public virtual IAsyncEnumerable<SnmpVariableSample> QueryAsync(FathomQuery query, CancellationToken cancellationToken = default)
            => inner.QueryAsync(query, cancellationToken);

        public virtual IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => inner.SetAsync(values, cancellationToken);

        public virtual FathomMonitor Watch(FathomPollPlan plan) => inner.Watch(plan);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class ReadOnlyNode(IFathomNode inner) : GuardedNode(inner)
    {
        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
            => throw new SnmpRefusedException($"'{Name(Inner)}' is read-only; SET is refused");
    }

    private sealed class ConfinedNode(IFathomNode inner, SnmpConfinement confinement) : GuardedNode(inner)
    {
        private SnmpObjectReference Checked(SnmpObjectReference reference) => confinement.Checked(reference, Name(Inner));

        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objects);
            return base.GetAsync([.. objects.Select(Checked)], cancellationToken);
        }

        public override IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => base.WalkAsync(Checked(root), cancellationToken);

        public override IAsyncEnumerable<SnmpVariableSample> QueryAsync(FathomQuery query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            FathomQuery asked = query.Resolve(confinement.Mib);
            if (asked.Walks is { } root) Checked(root);
            else foreach (SnmpObjectReference reference in asked.Objects) Checked(reference);
            return base.QueryAsync(asked, cancellationToken);
        }

        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(values);
            foreach (Varbind value in values) Checked(new SnmpObjectReference(value.Oid));
            return base.SetAsync(values, cancellationToken);
        }

        // What a plan names is refused outside, an object asked for by a watch included: passed on and filtered, that watch
        // yielded nothing, for ever (beta BRK-012, DEV-007). Everything the configuration polls names nothing, and is not this
        // caller's to refuse, so of that the confined view passes on what is inside.
        public override FathomMonitor Watch(FathomPollPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            plan = plan with { Objects = [.. plan.Objects.Select(Checked)] };
            return !plan.IsDeclared ? base.Watch(plan) : base.Watch(plan).Within(polled => confinement.Covers(confinement.Mib.Resolve(polled)));
        }
    }
}
