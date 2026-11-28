// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// Materialising a read. A snapshot is a stream whose time axis has been spent, so it is one verb over
/// anything queryable — a channel, a variable branch, a target, a whole scope.
/// </summary>
/// <remarks>
/// An extension on the interface rather than a method on any one rung, which is the Flow Audit's rule: an
/// operator over a stream belongs on the stream's interface, so every upstream narrowing composes with it
/// for free and no rung has to grow a verb its neighbours then lack.
/// </remarks>
public static class SnmpSnapshot
{
    /// <summary>Walk <paramref name="branch"/> and materialise what comes back.</summary>
    /// <param name="source">What to read.</param>
    /// <param name="branch">The subtree to walk.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<SnmpVariableSet> SnapshotAsync(
        this ISnmpQueryable source,
        SnmpObjectReference branch,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        mib ??= SnmpMib.Default;

        var samples = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in
            source.WalkAsync(mib.Resolve(branch), cancellationToken).ConfigureAwait(false))
            samples.Add(sample);

        SnmpSingleTarget.Ensure(samples, nameof(SnapshotAsync));
        return SnmpVariableSet.From(samples, mib, (source as ISnmpTargetNode)?.Target);
    }

    /// <summary>Read the named objects and materialise what comes back.</summary>
    /// <param name="source">What to read.</param>
    /// <param name="objects">What to ask for.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<SnmpVariableSet> ReadAsync(
        this ISnmpQueryable source,
        IReadOnlyList<SnmpObjectReference> objects,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        mib ??= SnmpMib.Default;

        var samples = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in
            source.GetAsync(mib.Resolve(objects), cancellationToken).ConfigureAwait(false))
            samples.Add(sample);

        SnmpSingleTarget.Ensure(samples, nameof(ReadAsync));
        return SnmpVariableSet.From(samples, mib, (source as ISnmpTargetNode)?.Target);
    }

    /// <summary>
    /// <b>Snapshot a scope: one set per target</b>, addressed by name — <c>sets["core-1"]</c>. The walk is the
    /// scope's own merged walk (every target at once, so a site of fifty answers in the slowest one's time),
    /// grouped by the target each sample is stamped with.
    /// </summary>
    /// <remarks>
    /// The scope overload of the one verb: a snapshot is the finished state at every layer, a set on a channel
    /// or a target and a collection on a scope (CONVENTIONS §6), so a scope never folds two devices into one
    /// set. Every target beneath the scope has a set, in tree order — empty when it held nothing under the branch.
    /// </remarks>
    /// <param name="scope">The scope to read: an environment, a site, the root.</param>
    /// <param name="branch">The subtree to walk on each target.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<SnmpVariableSetCollection> SnapshotAsync(
        this ISnmpScope scope,
        SnmpObjectReference branch,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        mib ??= SnmpMib.Default;
        return PerTarget(scope, await GatherAsync(scope.WalkAsync(mib.Resolve(branch), cancellationToken)).ConfigureAwait(false), mib);
    }

    /// <summary>Read the named objects from every target in a scope at once: one set per target, addressed by name.</summary>
    /// <param name="scope">The scope to read.</param>
    /// <param name="objects">What to ask each target for.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<SnmpVariableSetCollection> ReadAsync(
        this ISnmpScope scope,
        IReadOnlyList<SnmpObjectReference> objects,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        mib ??= SnmpMib.Default;
        return PerTarget(scope, await GatherAsync(scope.GetAsync(mib.Resolve(objects), cancellationToken)).ConfigureAwait(false), mib);
    }

    /// <summary>Snapshot one target: its set. A target is a scope of one, so it gets the single set, not a collection.</summary>
    /// <param name="target">The target.</param>
    /// <param name="branch">The subtree to walk.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<SnmpVariableSet> SnapshotAsync(
        this ISnmpTargetNode target,
        SnmpObjectReference branch,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).SnapshotAsync(branch, mib, cancellationToken);

    /// <summary>Read the named objects from one target: its set.</summary>
    /// <param name="target">The target.</param>
    /// <param name="objects">What to ask for.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<SnmpVariableSet> ReadAsync(
        this ISnmpTargetNode target,
        IReadOnlyList<SnmpObjectReference> objects,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).ReadAsync(objects, mib, cancellationToken);

    /// <summary>
    /// <b>Read a whole module into its compiled object</b>: <c>IfMib.Snapshot ifMib = await device.SnapshotAsync&lt;IfMib.Snapshot&gt;()</c>,
    /// then <c>ifMib.IfTable[3].IfDescr</c>. One GET for the scalars and one walk per table; from there it is
    /// plain objects.
    /// </summary>
    /// <typeparam name="TSnapshot">The module's generated <c>Snapshot</c>.</typeparam>
    /// <param name="source">A channel or a target.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<TSnapshot> SnapshotAsync<TSnapshot>(this ISnmpQueryable source, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
    {
        ArgumentNullException.ThrowIfNull(source);
        (List<SnmpVariableSample> scalars, List<SnmpVariableSample> walked) = await ModuleAsync<TSnapshot>(source, cancellationToken).ConfigureAwait(false);
        SnmpSingleTarget.Ensure([.. scalars, .. walked], nameof(SnapshotAsync));
        return TSnapshot.Bind(SnmpVariableSet.From(scalars), walked);
    }

    /// <summary>Read a whole module from every target in a scope: one compiled object per target, by name.</summary>
    /// <typeparam name="TSnapshot">The module's generated <c>Snapshot</c>.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<IReadOnlyDictionary<string, TSnapshot>> SnapshotAsync<TSnapshot>(this ISnmpScope scope, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
    {
        ArgumentNullException.ThrowIfNull(scope);
        (List<SnmpVariableSample> scalars, List<SnmpVariableSample> walked) = await ModuleAsync<TSnapshot>(scope, cancellationToken).ConfigureAwait(false);
        ILookup<string?, SnmpVariableSample> scalarsOf = scalars.ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);
        ILookup<string?, SnmpVariableSample> walkedOf = walked.ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);

        var snapshots = new Dictionary<string, TSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (ISnmpTargetNode node in scope.Targets)
            snapshots[node.Target.Name] = TSnapshot.Bind(SnmpVariableSet.From(scalarsOf[node.Target.Name], target: node.Target), [.. walkedOf[node.Target.Name]]);
        return snapshots;
    }

    /// <summary>Read a whole module from one target into its compiled object.</summary>
    /// <typeparam name="TSnapshot">The module's generated <c>Snapshot</c>.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<TSnapshot> SnapshotAsync<TSnapshot>(this ISnmpTargetNode target, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
        => ((ISnmpQueryable)target).SnapshotAsync<TSnapshot>(cancellationToken);

    // One GET for the module's scalars, one walk per table; the walks' samples together, since each table's
    // shaping keeps only its own entry.
    private static async Task<(List<SnmpVariableSample> Scalars, List<SnmpVariableSample> Walked)> ModuleAsync<TSnapshot>(ISnmpQueryable source, CancellationToken cancellationToken)
        where TSnapshot : IMibSnapshot<TSnapshot>
    {
        List<SnmpVariableSample> scalars = TSnapshot.Scalars.Count == 0 ? [] : await GatherAsync(source.GetAsync(TSnapshot.Scalars, cancellationToken)).ConfigureAwait(false);
        var walked = new List<SnmpVariableSample>();
        foreach (SnmpObjectReference table in TSnapshot.Tables)
            walked.AddRange(await GatherAsync(source.WalkAsync(table, cancellationToken)).ConfigureAwait(false));
        return (scalars, walked);
    }

    private static async Task<List<SnmpVariableSample>> GatherAsync(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        var gathered = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in samples.ConfigureAwait(false)) gathered.Add(sample);
        return gathered;
    }

    // Every target beneath the scope, in tree order, with what it answered -- grouped by the stamp the tree put
    // on each sample on its way up, so nothing about where a sample came from is guessed.
    private static SnmpVariableSetCollection PerTarget(ISnmpScope scope, List<SnmpVariableSample> samples, SnmpMib mib)
    {
        ILookup<string?, SnmpVariableSample> byTarget = samples.ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);
        return new SnmpVariableSetCollection(
            [.. scope.Targets.Select(node => SnmpVariableSet.From(byTarget[node.Target.Name], mib, node.Target))]);
    }
}
