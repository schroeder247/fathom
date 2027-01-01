// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Immutable;
using System.Net;
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A twin: the latest sample of every object it has been fed, answering as the device would.</b> It is a
/// sink — push a stream into it — and it is a channel — ask it, walk it, set it — so it stands wherever a
/// device stands. Fed by the plane and served, it is the proxy: managers read the twin, the device sees one
/// poll. Fed from history and served, it is a simulator. Placed as a target's channel inside an environment,
/// it is the network replayed in-process, with no socket at all.
/// </summary>
/// <remarks>
/// It holds no history and runs no loop: what it knows is the last sample per object, which is the same fold
/// as a poll's <c>Latest</c> and the plane's <c>Current</c>. A missing object answers with the SNMP exception
/// value, the way a device does; a walk is its state in OID order; a set writes into its state, so a served
/// twin is writable. Names resolve against its MIB, and every sample it keeps is deserialized by it.
/// </remarks>
public sealed class SnmpTwin : IFathomSampleSink, ISnmpChannel, IReadOnlyCollection<SnmpVariableSample>
{
    // Readers pin one revision for the entire PDU. Structural sharing keeps an ordinary poll logarithmic
    // and only changing membership copies the sorted index. No user predicate runs under a lock.
    internal sealed record Revision(ImmutableDictionary<Oid, SnmpVariableSample> Latest, ImmutableArray<Oid> Ordered)
    {
        internal Revision Put(Oid oid, SnmpVariableSample? sample)
        {
            if (sample is null)
            {
                int index = Ordered.BinarySearch(oid);
                return index < 0 ? this : new(Latest.Remove(oid), Ordered.RemoveAt(index));
            }

            ImmutableArray<Oid> keys = Latest.ContainsKey(oid) ? Ordered : Ordered.Insert(~Ordered.BinarySearch(oid), oid);
            return new(Latest.SetItem(oid, sample), keys);
        }

        internal bool TryGet(Oid oid, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SnmpVariableSample? sample)
            => Latest.TryGetValue(oid, out sample);

        internal SnmpVariableSample? Successor(Oid after, Func<Oid, bool>? visible)
        {
            int at = Ordered.BinarySearch(after);
            for (int i = at >= 0 ? at + 1 : ~at; i < Ordered.Length; i++)
                if (visible is null || visible(Ordered[i])) return Latest[Ordered[i]];
            return null;
        }
    }

    private Revision _state = new(ImmutableDictionary.Create<Oid, SnmpVariableSample>(null, ReferenceEqualityComparer.Instance), []);
    internal Revision Current => Volatile.Read(ref _state);

    // A prepared SET is private until it is published. AgentX may keep it across PDUs while polls go on publishing,
    // so it conflicts only with a change to something it was judged by, not with every later revision.
    internal sealed class Change(SnmpTwin twin, Revision before) : ISnmpSetTransaction
    {
        private readonly HashSet<Oid> _changed = [], _judged = [];
        private Revision _before = before;
        private Revision _after = before;
        private bool _committed;

        /// <summary>Read an instance the SET's outcome depends on: one whose value or presence must still hold at commit.</summary>
        internal bool TryGet(Oid oid, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SnmpVariableSample? sample)
        {
            _judged.Add(oid);
            return _before.TryGet(oid, out sample);
        }

        internal void Put(Oid oid, SnmpVariableSample? sample)
        {
            _changed.Add(oid);
            _after = _after.Put(oid, sample?.Deserialized(twin.Mib));
        }

        internal bool Commit()
        {
            if (_committed) return false;
            while (!twin.Publish(_before, _after))
            {
                // Carry the writes over to the later revision. Undo then restores what that revision held.
                Revision current = twin.Current;
                foreach (Oid oid in _judged)
                    if (current.Latest.GetValueOrDefault(oid)?.Value != _before.Latest.GetValueOrDefault(oid)?.Value) return false;
                Revision next = current;
                foreach (Oid oid in _changed) next = next.Put(oid, _after.Latest.GetValueOrDefault(oid));
                (_before, _after) = (current, next);
            }

            _committed = true;
            if (_changed.Count != 0) twin.Applied();
            return true;
        }

        ValueTask<bool> ISnmpSetTransaction.CommitAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Commit());

        ValueTask<bool> ISnmpSetTransaction.UndoAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Undo());

        ValueTask IAsyncDisposable.DisposeAsync() => ValueTask.CompletedTask;

        // Restore absent cells as well as values. Preserve unrelated samples received since commit.
        private bool Undo()
        {
            if (!_committed) return true;
            while (true)
            {
                Revision current = twin.Current;
                Revision restored = current;
                foreach (Oid oid in _changed)
                {
                    if (!ReferenceEquals(current.Latest.GetValueOrDefault(oid), _after.Latest.GetValueOrDefault(oid))) return false;
                    restored = restored.Put(oid, _before.Latest.GetValueOrDefault(oid));
                }
                if (!twin.Publish(current, restored)) continue;
                _committed = false;
                if (_changed.Count != 0) twin.Applied();
                return true;
            }
        }
    }

    private bool Publish(Revision expected, Revision next)
        => ReferenceEquals(Interlocked.CompareExchange(ref _state, next, expected), expected);

    private readonly TimeProvider _clock;
    private readonly long _started;
    internal uint UptimeTicks => unchecked((uint)(_clock.GetElapsedTime(_started).Ticks / (TimeSpan.TicksPerSecond / 100)));

    /// <summary>A twin of <paramref name="target"/>, empty until it is fed.</summary>
    /// <param name="target">Whose twin it is: the name it answers as, and where it is reached.</param>
    /// <param name="mib">The names it can be asked in; the standard corpus when <see langword="null"/>.</param>
    /// <param name="clock">The clock a set or a missing object is stamped with.</param>
    public SnmpTwin(SnmpTarget target, SnmpMib? mib = null, TimeProvider? clock = null)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Mib = mib ?? SnmpMib.Default;
        _clock = clock ?? TimeProvider.System;
        _started = _clock.GetTimestamp();
    }

    /// <summary>A twin seeded from a value set — a captured device, ready to serve.</summary>
    /// <param name="values">What it holds to begin with.</param>
    /// <param name="target">Whose twin it is; the set's target, or a nameless loopback one, when <see langword="null"/>.</param>
    /// <param name="clock">The clock a set or a missing object is stamped with.</param>
    public static SnmpTwin From(SnmpVariableSet values, SnmpTarget? target = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var twin = new SnmpTwin(
            target ?? values.Target ?? new SnmpTarget { Name = "twin", EndPoint = new IPEndPoint(IPAddress.Loopback, 0) },
            values.Mib,
            clock);
        DateTimeOffset at = twin._clock.GetUtcNow();
        // Build the initial sorted index once, even for a full device capture.
        var samples = twin.Current.Latest.ToBuilder();
        foreach (KeyValuePair<Oid, SnmpValue> entry in values)
            samples[entry.Key] = new SnmpVariableSample(entry.Key, entry.Value, at).Deserialized(twin.Mib);
        twin._state = new Revision(samples.ToImmutable(), [.. samples.Keys.Order()]);
        return twin;
    }

    /// <inheritdoc/>
    public SnmpTarget Target { get; }

    /// <summary>The names it answers in.</summary>
    public SnmpMib Mib { get; }

    /// <summary>How many objects it holds.</summary>
    public int Count => Current.Latest.Count;

    /// <summary>What it holds, as a value set — a snapshot, frozen at the call.</summary>
    public SnmpVariableSet Values => SnmpVariableSet.From(this, Mib, Target);

    /// <inheritdoc/>
    public ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default)
    {
        Write(sample);
        return ValueTask.CompletedTask;
    }

    /// <summary>Keep this sample as the latest of its object.</summary>
    internal void Write(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Failure is not null) return;                                   // a twin serves what its device said: a failed read leaves the last value standing
        SnmpVariableSample kept = sample.Deserialized(Mib);
        Revision current;
        do { current = Current; }
        while (!Publish(current, current.Put(kept.Object.Oid, kept)));
    }

    internal void Remove(Oid oid)
    {
        Revision current;
        do { current = Current; }
        while (!Publish(current, current.Put(oid, null)));
    }

    /// <summary>
    /// What it holds under <paramref name="subtree"/>, in OID order: a binary search to the first, then the sorted keys
    /// until one leaves the subtree -- what a table read from a served twin costs, rather than a walk of everything.
    /// </summary>
    internal IEnumerable<SnmpVariableSample> Under(Oid subtree)
    {
        Revision snapshot = Current;
        ImmutableArray<Oid> ordered = snapshot.Ordered;
        int at = ordered.BinarySearch(subtree);
        for (int i = at >= 0 ? at : ~at; i < ordered.Length && ordered[i].StartsWith(subtree); i++)
            yield return snapshot.Latest[ordered[i]];
    }

    /// <summary>
    /// Raised once a SET an agent serving this twin applied has been written, whole (RFC 3416 §4.2.5's phase 2 done):
    /// what keeps an object the RFC derives from a table -- a row count -- in step with rows a manager made or destroyed.
    /// </summary>
    internal event Action? Set;

    /// <summary>Say that a SET has been applied: <see cref="Set"/>.</summary>
    internal void Applied() => Set?.Invoke();

    /// <summary>The latest sample of that object, if it holds one.</summary>
    internal bool TryGet(Oid oid, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SnmpVariableSample? sample)
        => Current.TryGet(oid, out sample);

    /// <inheritdoc/>
    /// <remarks>A name means every instance it names, as it does on any channel that knows its MIB: <c>sysName</c> answers
    /// <c>sysName.0</c>, <c>ifDescr</c> every row; an instance answers exactly as written.</remarks>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return Mib.AskAsync(objects, HeldAsync, WalkAsync, cancellationToken);
    }

    // The instances themselves, exactly as asked.
    private async IAsyncEnumerable<SnmpVariableSample> HeldAsync(
        IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Revision snapshot = Current;
        foreach (SnmpObjectReference asked in objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask.ConfigureAwait(false);
            yield return snapshot.TryGet(asked.Oid, out SnmpVariableSample? held)
                ? held
                : new SnmpVariableSample(asked, SnmpValue.Exception(SmiType.NoSuchObject), _clock.GetUtcNow());
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        SnmpObjectReference prefix = Mib.Resolve(root);
        foreach (SnmpVariableSample sample in this.Where(sample => prefix.Covers(sample.Object)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask.ConfigureAwait(false);
            yield return sample;
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset at = _clock.GetUtcNow();
        SnmpVariableSample[] samples = [.. values.Select(write =>
            new SnmpVariableSample(write.Oid, write.Value, at) { Target = Target.Name }.Deserialized(Mib))];
        Revision current, next;
        do
        {
            current = next = Current;
            foreach (SnmpVariableSample sample in samples) next = next.Put(sample.Object.Oid, sample);
            cancellationToken.ThrowIfCancellationRequested();
        } while (!Publish(current, next));
        if (samples.Length != 0) Applied();

        foreach (SnmpVariableSample sample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask.ConfigureAwait(false);
            yield return sample;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Each object's successor among what the twin holds; past the last, <c>endOfMibView</c>, as an agent answers.</remarks>
    public IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return GetBulkAsync(objects, objects.Count, 0, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>RFC 3416 §4.2.3 over what the twin holds: the non-repeaters once, the rest row by row.</remarks>
    public IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
        IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
    {
        SnmpChannel.RequireBulk(objects, nonRepeaters, maxRepetitions);
        return SuccessorsAsync([.. Mib.Resolve(objects).Select(o => o.Oid)], Math.Min(nonRepeaters, objects.Count), maxRepetitions, cancellationToken);
    }

    private async IAsyncEnumerable<SnmpVariableSample> SuccessorsAsync(
        Oid[] asked, int nonRepeaters, int maxRepetitions, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (SnmpVariableSample next in Successors(Current, asked, nonRepeaters, maxRepetitions, visible: null))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask.ConfigureAwait(false);
            yield return next;
        }
    }

    /// <summary>
    /// <b>A GETBULK over what the twin holds, laid out as RFC 3416 §4.2.3 lays a response out</b>: one
    /// successor for each of the first <paramref name="nonRepeaters"/> objects, then repetition after
    /// repetition of the rest, every repeater in its place in every repetition.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The layout is positional — with N non-repeaters and R repeaters, repetition i of repeater r is binding
    /// N + ((i−1)·R) + r — because a manager has nothing but the position to tell it which object an answer
    /// belongs to. So a repeater that has run off the end is not dropped: it answers <c>endOfMibView</c> in
    /// its place, named by the last object it reached (or the one asked, if it reached none), in every
    /// repetition that follows. And the repetitions end with the first in which every repeater answered so,
    /// which the RFC allows and which is what bounds the walk: <paramref name="maxRepetitions"/> is the
    /// asker's number and may be 2³¹−1, while what is left to walk is the twin's.
    /// </para>
    /// <para>
    /// Lazy, and the one statement of the layout: the twin's own <see cref="GetBulkAsync"/> yields it as it
    /// stands, and an agent takes from it for as long as the bindings fit the requester's budget — stopping
    /// early leaves bindings off the end, which is the only place the RFC lets them be left off.
    /// </para>
    /// </remarks>
    /// <param name="snapshot">One revision shared by all columns.</param>
    /// <param name="asked">The request's objects, in its order.</param>
    /// <param name="nonRepeaters">How many of them, from the first, are answered once.</param>
    /// <param name="maxRepetitions">The most repetitions of the rest.</param>
    /// <param name="visible">The requester's view, or <see langword="null"/> for everything.</param>
    internal IEnumerable<SnmpVariableSample> Successors(
        Revision snapshot, IReadOnlyList<Oid> asked, int nonRepeaters, int maxRepetitions, Func<Oid, bool>? visible)
    {
        DateTimeOffset at = _clock.GetUtcNow();
        Oid[] cursors = [.. asked];
        SnmpVariableSample Next(int position)
        {
            if (snapshot.Successor(cursors[position], visible) is { } found)
            {
                cursors[position] = found.Object.Oid;
                return found;
            }

            return new SnmpVariableSample(cursors[position], SnmpValue.Exception(SmiType.EndOfMibView), at) { Target = Target.Name };
        }

        for (int i = 0; i < nonRepeaters; i++) yield return Next(i);

        // A repetition in which every repeater has run off the end is the last (RFC 3416 §4.2.3) -- and one
        // with no repeater in it at all is that already, so non-repeaters alone are never repeated.
        bool ended = false;
        for (int repetition = 0; repetition < maxRepetitions && !ended; repetition++)
        {
            ended = true;
            for (int i = nonRepeaters; i < cursors.Length; i++)
            {
                SnmpVariableSample next = Next(i);
                ended &= next.Value.IsException;
                yield return next;
            }
        }
    }

    /// <summary>
    /// What it holds, in OID order — a walk of the sorted keys, never a sort. A collection interface promises
    /// cheap enumeration, and a twin that sorted on every read would be promising what it does not do.
    /// </summary>
    public IEnumerator<SnmpVariableSample> GetEnumerator()
    {
        Revision snapshot = Current;
        foreach (Oid oid in snapshot.Ordered) yield return snapshot.Latest[oid];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Nothing to release: a twin owns no socket and runs no loop.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
