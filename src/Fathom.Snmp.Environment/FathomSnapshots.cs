// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// Materialising a read of a scope or a target in the tree: one set per target, addressed by name, or the target's own
/// set. The same verbs <see cref="SnmpSnapshot"/> gives any queryable source, over the tree's tiers.
/// </summary>
public static class FathomSnapshots
{
    /// <summary>
    /// <b>Snapshot a scope: one set per target</b>, addressed by name — <c>sets["core-1"]</c>. The walk is the
    /// scope's own merged walk (every target at once, so a site of fifty answers in the slowest one's time),
    /// grouped by the target that answered, so two targets of one name are two sets.
    /// </summary>
    /// <remarks>
    /// The scope overload of the one verb: a snapshot is the finished state at every layer, a set on a channel
    /// or a target and a collection on a scope (CONVENTIONS §6), so a scope never folds two devices into one
    /// set. Every target beneath the scope has a set, in tree order — empty when it held nothing under the branch.
    /// </remarks>
    /// <param name="scope">The scope to read: an environment, a site, the root.</param>
    /// <param name="branch">The subtree to walk on each target.</param>
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<SnmpVariableSetCollection> GetSubtreeAsync(
        this IFathomScope scope,
        SnmpObjectReference branch,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        mib ??= scope.NamesWith();
        return PerTarget(scope, await scope.WalkAsync(mib.Resolve(branch), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false), mib);
    }

    /// <summary>Read the named objects from every target in a scope at once: one set per target, addressed by name.</summary>
    /// <param name="scope">The scope to read.</param>
    /// <param name="objects">What to ask each target for.</param>
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<SnmpVariableSetCollection> GetVariablesAsync(
        this IFathomScope scope,
        IReadOnlyList<SnmpObjectReference> objects,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        mib ??= scope.NamesWith();
        return PerTarget(scope, await scope.GetAsync(mib.Resolve(objects), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false), mib);
    }

    /// <summary>Snapshot one target: its set. A target is a scope of one, so it gets the single set, not a collection.</summary>
    /// <param name="target">The target.</param>
    /// <param name="branch">The subtree to walk.</param>
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<SnmpVariableSet> GetSubtreeAsync(
        this IFathomTargetNode target,
        SnmpObjectReference branch,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).GetSubtreeAsync(branch, mib, cancellationToken);

    /// <summary>Read the named objects from one target: its set.</summary>
    /// <param name="target">The target.</param>
    /// <param name="objects">What to ask for.</param>
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<SnmpVariableSet> GetVariablesAsync(
        this IFathomTargetNode target,
        IReadOnlyList<SnmpObjectReference> objects,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).GetVariablesAsync(objects, mib, cancellationToken);

    /// <summary>Read a whole module from every target in a scope: one compiled object per target, by name.</summary>
    /// <remarks>
    /// The scope's own reads: one GET of the module's scalars across the scope, then each table walked across the targets
    /// that answered every read before it. A target that could not be read is asked once and left out -- absence is how a
    /// dictionary says it, as a typed read of every target says it -- never bound from nothing into a module that reads
    /// like a device with nothing to say (PHILOSOPHY-APPLIED §5.9ai). Its channel has said why (1002); a single target's
    /// read throws it.
    /// </remarks>
    /// <typeparam name="TSnapshot">The module's generated <c>Snapshot</c>.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<IReadOnlyDictionary<string, TSnapshot>> GetAsync<TSnapshot>(this IFathomScope scope, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
    {
        ArgumentNullException.ThrowIfNull(scope);
        scope.Targets.EnsureOnePerName(FathomScopeTypedReads.OnePerName);
        var dark = new HashSet<SnmpTarget>(ReferenceEqualityComparer.Instance);
        List<SnmpVariableSample> scalars = TSnapshot.Scalars.Count == 0 ? [] : await scope.GetAsync(TSnapshot.Scalars, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        dark.UnionWith(Dark(scope, scalars));

        var walked = new List<SnmpVariableSample>();
        foreach (SnmpObjectReference table in TSnapshot.Tables)
        {
            IFathomScope answering = scope.Where(target => !dark.Contains(target));
            List<SnmpVariableSample> rows;
            await using (answering.ConfigureAwait(false))
                rows = await answering.WalkAsync(table, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
            dark.UnionWith(Dark(scope, rows));
            walked.AddRange(rows);
        }

        var snapshots = new Dictionary<string, TSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (((IFathomTargetNode node, IReadOnlyList<SnmpVariableSample> said), (_, IReadOnlyList<SnmpVariableSample> rows)) in scalars.PerTarget(scope).Zip(walked.PerTarget(scope)))
            if (!dark.Contains(node.Target)) snapshots[node.Target.Name] = TSnapshot.Bind(SnmpVariableSet.From(said, target: node.Target), rows);
        return snapshots;
    }

    // The targets a read across a scope could not read: those whose answer is a failure.
    private static IEnumerable<SnmpTarget> Dark(IFathomScope scope, List<SnmpVariableSample> read)
        => read.PerTarget(scope).Where(static answer => SnmpSnapshot.FailureOf(answer.Answered) is not null).Select(static answer => answer.Node.Target);

    /// <summary>Read a whole module from one target into its compiled object.</summary>
    /// <typeparam name="TSnapshot">The module's generated <c>Snapshot</c>.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<TSnapshot> GetAsync<TSnapshot>(this IFathomTargetNode target, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
        => ((ISnmpQueryable)target).GetAsync<TSnapshot>(cancellationToken);

    // One GET for the module's scalars, one walk per table; the walks' samples together, since each table's

    private static SnmpVariableSetCollection PerTarget(IFathomScope scope, List<SnmpVariableSample> samples, SnmpMib mib)
        => new([.. samples.PerTarget(scope).Select(answer => SnmpVariableSet.From(answer.Answered, mib, answer.Node.Target))]);
}
