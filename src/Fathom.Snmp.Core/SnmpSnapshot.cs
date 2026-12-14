// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<SnmpVariableSet> SnapshotAsync(
        this ISnmpQueryable source,
        SnmpObjectReference branch,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        mib ??= source.NamesWith();

        List<SnmpVariableSample> samples = await source.WalkAsync(mib.Resolve(branch), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);

        SnmpSingleTarget.Ensure(samples, nameof(SnapshotAsync));
        return SnmpVariableSet.From(samples, mib, (source as IFathomTargetNode)?.Target);
    }

    /// <summary>
    /// Walk <paramref name="branch"/> and materialise what comes back, reporting as it goes: every
    /// <see cref="SnmpReadProgress.Every"/> objects and once at the end, with the object the walk has reached.
    /// </summary>
    /// <param name="source">What to read.</param>
    /// <param name="branch">The subtree to walk.</param>
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="progress">Where to report; the BCL's <see cref="IProgress{T}"/>, so a UI or a shell bridges it to its own thread.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<SnmpVariableSet> SnapshotAsync(
        this ISnmpQueryable source,
        SnmpObjectReference branch,
        SnmpMib? mib,
        IProgress<SnmpReadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        mib ??= source.NamesWith();
        SnmpObjectReference root = mib.Resolve(branch);
        string activity = $"Walking {root.Name}";
        var samples = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in source.WalkAsync(root, cancellationToken).ConfigureAwait(false))
        {
            samples.Add(sample);
            if (samples.Count % SnmpReadProgress.Every == 0) progress?.Report(new SnmpReadProgress(activity, sample.Object.Name, samples.Count, 0, 1));
        }

        progress?.Report(new SnmpReadProgress(activity, null, samples.Count, 1, 1));
        SnmpSingleTarget.Ensure(samples, nameof(SnapshotAsync));
        return SnmpVariableSet.From(samples, mib, (source as IFathomTargetNode)?.Target);
    }

    /// <summary>Read the named objects and materialise what comes back.</summary>
    /// <param name="source">What to read.</param>
    /// <param name="objects">What to ask for.</param>
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<SnmpVariableSet> ReadAsync(
        this ISnmpQueryable source,
        IReadOnlyList<SnmpObjectReference> objects,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        mib ??= source.NamesWith();

        List<SnmpVariableSample> samples = await source.GetAsync(mib.Resolve(objects), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);

        SnmpSingleTarget.Ensure(samples, nameof(ReadAsync));
        return SnmpVariableSet.From(samples, mib, (source as IFathomTargetNode)?.Target);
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
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    public static async ValueTask<SnmpVariableSetCollection> SnapshotAsync(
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
    public static async ValueTask<SnmpVariableSetCollection> ReadAsync(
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
    public static ValueTask<SnmpVariableSet> SnapshotAsync(
        this IFathomTargetNode target,
        SnmpObjectReference branch,
        SnmpMib? mib = null,
        CancellationToken cancellationToken = default)
        => ((ISnmpQueryable)target).SnapshotAsync(branch, mib, cancellationToken);

    /// <summary>Read the named objects from one target: its set.</summary>
    /// <param name="target">The target.</param>
    /// <param name="objects">What to ask for.</param>
    /// <param name="mib">How to name the OIDs; by default the MIB the source names with (a tier's own, a client's with its module), or the standard corpus when it has none.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<SnmpVariableSet> ReadAsync(
        this IFathomTargetNode target,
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

    /// <summary>
    /// Read a whole module into its compiled object, reporting each step — the scalars' GET, then each table's
    /// walk, with the objects read so far — as one of <c>1 + tables</c>.
    /// </summary>
    /// <typeparam name="TSnapshot">The module's generated <c>Snapshot</c>.</typeparam>
    /// <param name="source">A channel or a target.</param>
    /// <param name="progress">Where to report.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static async ValueTask<TSnapshot> SnapshotAsync<TSnapshot>(this ISnmpQueryable source, IProgress<SnmpReadProgress>? progress, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
    {
        ArgumentNullException.ThrowIfNull(source);
        (List<SnmpVariableSample> scalars, List<SnmpVariableSample> walked) = await ModuleAsync<TSnapshot>(source, cancellationToken, progress).ConfigureAwait(false);
        SnmpSingleTarget.Ensure([.. scalars, .. walked], nameof(SnapshotAsync));
        return TSnapshot.Bind(SnmpVariableSet.From(scalars), walked);
    }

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
    public static async ValueTask<IReadOnlyDictionary<string, TSnapshot>> SnapshotAsync<TSnapshot>(this IFathomScope scope, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
    {
        ArgumentNullException.ThrowIfNull(scope);
        var dark = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<SnmpVariableSample> scalars = TSnapshot.Scalars.Count == 0 ? [] : await scope.GetAsync(TSnapshot.Scalars, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        dark.UnionWith(Dark(scalars));

        var walked = new List<SnmpVariableSample>();
        foreach (SnmpObjectReference table in TSnapshot.Tables)
        {
            IFathomScope answering = scope.Where(target => !dark.Contains(target.Name));
            List<SnmpVariableSample> rows;
            await using (answering.ConfigureAwait(false))
                rows = await answering.WalkAsync(table, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
            dark.UnionWith(Dark(rows));
            walked.AddRange(rows);
        }

        ILookup<string?, SnmpVariableSample> scalarsOf = scalars.ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);
        ILookup<string?, SnmpVariableSample> walkedOf = walked.ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);
        var snapshots = new Dictionary<string, TSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (IFathomTargetNode node in scope.Targets.Where(node => !dark.Contains(node.Target.Name)))
            snapshots[node.Target.Name] = TSnapshot.Bind(SnmpVariableSet.From(scalarsOf[node.Target.Name], target: node.Target), [.. walkedOf[node.Target.Name]]);
        return snapshots;
    }

    // The targets a read across a scope could not read: the names its failures are stamped with.
    private static IEnumerable<string> Dark(IEnumerable<SnmpVariableSample> read)
        => read.Where(sample => sample.Failure is not null).Select(sample => sample.Target).OfType<string>();

    /// <summary>Read a whole module from one target into its compiled object.</summary>
    /// <typeparam name="TSnapshot">The module's generated <c>Snapshot</c>.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    public static ValueTask<TSnapshot> SnapshotAsync<TSnapshot>(this IFathomTargetNode target, CancellationToken cancellationToken = default)
        where TSnapshot : IMibSnapshot<TSnapshot>
        => ((ISnmpQueryable)target).SnapshotAsync<TSnapshot>(cancellationToken);

    // One GET for the module's scalars, one walk per table; the walks' samples together, since each table's
    // shaping keeps only its own entry.
    private static async Task<(List<SnmpVariableSample> Scalars, List<SnmpVariableSample> Walked)> ModuleAsync<TSnapshot>(ISnmpQueryable source, CancellationToken cancellationToken, IProgress<SnmpReadProgress>? progress = null)
        where TSnapshot : IMibSnapshot<TSnapshot>
    {
        string activity = $"Reading {TSnapshot.Definition.Name}";
        int steps = 1 + TSnapshot.Tables.Count;
        progress?.Report(new SnmpReadProgress(activity, "scalars", 0, 0, steps));
        List<SnmpVariableSample> scalars = TSnapshot.Scalars.Count == 0 ? [] : await source.GetAsync(TSnapshot.Scalars, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        var walked = new List<SnmpVariableSample>();
        int done = 1;
        foreach (SnmpObjectReference table in TSnapshot.Tables)
        {
            progress?.Report(new SnmpReadProgress(activity, table.Name, scalars.Count + walked.Count, done, steps));
            walked.AddRange(await source.WalkAsync(table, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false));
            done++;
        }

        progress?.Report(new SnmpReadProgress(activity, null, scalars.Count + walked.Count, steps, steps));
        return (scalars, walked);
    }

    /// <summary>
    /// <b>A read across a scope, gathered per target</b>: what each target answered -- its values, or its failure, one
    /// sample for each object asked (PHILOSOPHY-APPLIED §5.9ai) -- keyed by where the tree stamped each sample from on its
    /// way up (<see cref="Origin"/>), so one name in two environments is two targets.
    /// </summary>
    /// <param name="read">The scope's own read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    internal static async ValueTask<ILookup<string, SnmpVariableSample>> PerOriginAsync(IAsyncEnumerable<SnmpVariableSample> read, CancellationToken cancellationToken)
        => await read.ToLookupAsync(sample => Origin(sample.Environment, sample.Target), StringComparer.OrdinalIgnoreCase, cancellationToken).ConfigureAwait(false);

    /// <summary>Where a target's samples come from, as a read through the tree stamps them: its environment, and its name.</summary>
    /// <param name="environment">The environment stamp; <see langword="null"/> for a read beneath one.</param>
    /// <param name="target">The target's name.</param>
    internal static string Origin(string? environment, string? target) => $"{environment}|{target}";

    /// <summary>Why a target's answer is not one, when it is not: the failure its samples carry.</summary>
    /// <param name="answered">One target's samples.</param>
    internal static Exception? FailureOf(IEnumerable<SnmpVariableSample> answered)
        => answered.Select(sample => sample.Failure).FirstOrDefault(failure => failure is not null);

    // Every target beneath the scope, in tree order, with what it answered -- grouped by the stamp the tree put
    // on each sample on its way up, so nothing about where a sample came from is guessed.
    private static SnmpVariableSetCollection PerTarget(IFathomScope scope, List<SnmpVariableSample> samples, SnmpMib mib)
    {
        ILookup<string?, SnmpVariableSample> byTarget = samples.ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);
        return new SnmpVariableSetCollection(
            [.. scope.Targets.Select(node => SnmpVariableSet.From(byTarget[node.Target.Name], mib, node.Target))]);
    }
}

/// <summary>
/// <b>How far a read has got</b>, for a progress bar: what it is doing, the object it has reached, how many objects it
/// has read, and — where the read has countable steps (a module's GET and walks) — how many of them are done.
/// </summary>
/// <param name="Activity">What the read is: <c>Walking ifTable</c>, <c>Reading IF-MIB</c>.</param>
/// <param name="Current">The object or step it has reached; <see langword="null"/> once it is done.</param>
/// <param name="Samples">The objects read so far.</param>
/// <param name="Completed">The steps done.</param>
/// <param name="Total">The steps there are; 1 for a read of one step.</param>
public sealed record SnmpReadProgress(string Activity, string? Current, long Samples, int Completed, int Total)
{
    /// <summary>How many objects a walk reads between reports.</summary>
    public const int Every = 50;

    /// <summary>How far, as a percentage of the steps.</summary>
    public int PercentComplete => Total <= 0 ? 0 : Math.Clamp(Completed * 100 / Total, 0, 100);
}
