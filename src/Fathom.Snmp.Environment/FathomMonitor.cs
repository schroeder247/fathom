// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>What <see cref="IFathomPollable.Watch"/> hands back.</b> A monitor is a live view of everything beneath
/// the node that produced it — and it composes, which is the whole point: a scope's monitor <i>is</i> its
/// targets' monitors merged, so no level ever writes a fan-out.
/// </summary>
/// <remarks>
/// <para>
/// The algebra is deliberately small and total. <see cref="Empty"/> is the identity, <see cref="Merge(IEnumerable{FathomMonitor})"/> is
/// associative and flattens, and a branch that does not match a plan returns <see cref="Empty"/> rather than
/// forcing the caller to write a condition. That is how OID filtering "falls out": non-matching branches
/// contribute nothing and vanish in the merge.
/// </para>
/// <para>
/// <b>The collection is the merge, literally.</b> A reader of a merged monitor holds one bounded channel, and
/// every poll beneath the monitor writes into it — stamped with the names of the nodes between — so there is
/// no merge operator, no pump per leaf and nothing that can be disposed early into a hang. (Ix's
/// <c>Merge</c> was the first choice and was rejected on evidence: over live streams its early disposal
/// waits for reads that never end — <c>IxProbeTests</c>.) A leaf over an arbitrary sequence, which is what a
/// decorator produces, is read by one pump per reader instead, so the same reader contract holds everywhere.
/// </para>
/// <para>
/// <b>A live merge follows its tree.</b> The monitor the environment hands out is a merge whose children can
/// be replaced while readers are attached: when the configuration changes, the environment routes the plan again
/// and the merge keeps the leaves that are unchanged, starts the ones that are new and stops the ones that
/// are gone — and every reader already enumerating sees the new leaves' samples on the channel it already
/// holds. A live merge ends its readers only when it is disposed, never because it happens to have no leaves
/// at the moment.
/// </para>
/// <para>
/// A merged monitor <b>owns</b> what it merged. Disposing the environment's monitor tears the whole subtree
/// down, because the parent created the children by asking them to watch.
/// </para>
/// <para>
/// <b>Threads.</b> Safe to share: readers attach and leave from any thread, each with its own bounded channel, and
/// a monitor may be disposed while they read, which ends them.
/// </para>
/// </remarks>
public sealed class FathomMonitor : IAsyncEnumerable<SnmpVariableSample>, IAsyncDisposable
{
    /// <summary>
    /// How far a reader may fall behind before its oldest samples are dropped, unless it says (<see cref="WithBuffer"/>):
    /// 1,048,576. Samples arrive a poll at a time, and one table of one large switch is thousands of them, so the buffer
    /// holds a whole estate's tick rather than a moment of it: at 1,024 a 200-port switch's <c>ifTable</c> alone, some 4,200
    /// samples, lost most of itself on the way to the history (beta round 3). It grows with what waits in it, so a reader
    /// that keeps up pays for none of it, and it is a bound: a reader that has stopped cannot take the process's memory.
    /// </summary>
    internal const int Buffer = 1 << 20;

    private IReadOnlyList<FathomMonitor> _children;
    private readonly FathomPollShare? _poll;
    private readonly IAsyncEnumerable<SnmpVariableSample>? _source;
    private readonly IAsyncDisposable? _owned;
    private readonly Func<IEnumerable<SnmpVariableSample>>? _current;
    private readonly Func<SnmpVariableSample, SnmpVariableSample>? _stamp;
    private readonly LiveMerge? _live;
    private int _pumps;
    private int _disposed;
    private long _dropped;
    private ILogger? _logger;

    private FathomMonitor(
        IReadOnlyList<FathomMonitor> children,
        FathomPollShare? poll,
        IAsyncEnumerable<SnmpVariableSample>? source,
        IAsyncDisposable? owned,
        Func<IEnumerable<SnmpVariableSample>>? current = null,
        Func<SnmpVariableSample, SnmpVariableSample>? stamp = null,
        LiveMerge? live = null)
    {
        _children = children;
        _poll = poll;
        _source = source;
        _owned = owned;
        _current = current;
        _stamp = stamp;
        _live = live;
    }

    /// <summary>
    /// How many samples this monitor's readers have dropped because they fell behind. Each live reader holds its own
    /// buffer, and a full one gives its oldest sample up to the newest, so a slow reader never makes a poll wait
    /// (PHILOSOPHY-APPLIED §5.3); this is that discard, counted, across every reader of this monitor since it was made.
    /// A replay read at the reader's own pace drops nothing.
    /// </summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>Where this monitor's readers say they fell behind and caught up: the plane that holds it, when it has a logger.</summary>
    /// <param name="logger">The logger.</param>
    internal void Logging(ILogger logger) => _logger = logger;

    /// <summary>How many readers are attached beneath this monitor.</summary>
    public int Readers => _poll?.Readers ?? (_source is not null ? Volatile.Read(ref _pumps) : _live?.ReaderCount ?? _children.Sum(child => child.Readers));

    /// <summary>The latest sample of every object beneath this monitor, stamped as a reader would see it.</summary>
    public IEnumerable<SnmpVariableSample> Current =>
        Stamped(_current?.Invoke() ?? _children.SelectMany(child => child.Current));

    /// <summary>This monitor, stamping every sample with the node it passed through.</summary>
    /// <param name="node">The node's name.</param>
    /// <param name="tier">Which stamp the node sets; <see cref="FathomTier.None"/> stamps nothing.</param>
    public FathomMonitor StampedBy(string node, FathomTier tier)
    {
        ArgumentNullException.ThrowIfNull(node);
        return tier is FathomTier.None ? this : Stamping(sample => sample.StampedBy(node, tier));
    }

    /// <summary>This monitor, stamping every sample as its target does: the target's name and tags.</summary>
    /// <param name="target">The target.</param>
    public FathomMonitor StampedBy(Snmp.SnmpTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Stamping(sample => sample.StampedBy(target));
    }

    private FathomMonitor Stamping(Func<SnmpVariableSample, SnmpVariableSample> stamp)
        => IsEmpty ? this : new FathomMonitor([this], null, null, null, null, stamp);

    private IEnumerable<SnmpVariableSample> Stamped(IEnumerable<SnmpVariableSample> samples)
        => _stamp is { } stamp ? samples.Select(stamp) : samples;

    /// <summary>The identity: watches nothing, ends at once, vanishes in a merge.</summary>
    public static FathomMonitor Empty { get; } = new([], null, null, null);

    /// <summary>Whether this monitor has nothing beneath it and never will.</summary>
    public bool IsEmpty => _poll is null && _source is null && _live is null && _children.Count == 0;

    /// <summary>
    /// What the polls beneath this monitor know about themselves right now, folded: a leaf's own counters, a
    /// merge's sum with the latest tick and failure among them. A monitor over a foreign stream has no poll
    /// and reports <see cref="FathomPollStatus.None"/>.
    /// </summary>
    public FathomPollStatus Status => _poll?.Status ?? FathomPollStatus.Fold(_children.Select(child => child.Status));

    /// <summary>How many polls or sources are beneath this monitor.</summary>
    public int Leaves => _poll is not null || _source is not null ? 1 : _children.Sum(child => child.Leaves);

    internal static FathomMonitor Over(FathomPollShare poll) => new([], poll, null, poll, () => poll.Latest.Values);

    /// <summary>A monitor over any sequence of samples — what a decorator, a store or a replay hands in.</summary>
    /// <param name="source">The samples.</param>
    /// <param name="owned">What to dispose with the monitor.</param>
    /// <param name="current">How to answer <see cref="Current"/>; nothing when <see langword="null"/>.</param>
    public static FathomMonitor Over(
        IAsyncEnumerable<SnmpVariableSample> source,
        IAsyncDisposable? owned = null,
        Func<IEnumerable<SnmpVariableSample>>? current = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new FathomMonitor([], null, source, owned, current);
    }

    /// <summary>This monitor, passing on only the samples of the objects <paramref name="covers"/> admits.</summary>
    /// <param name="covers">Which objects.</param>
    internal FathomMonitor Within(Func<SnmpObjectReference, bool> covers)
        => IsEmpty ? this : Over(((IAsyncEnumerable<SnmpVariableSample>)this).Where(sample => covers(sample.Object)), this, () => Current.Where(sample => covers(sample.Object)));

    /// <summary>A merge whose children can be replaced while readers are attached; see the remarks on this type.</summary>
    /// <param name="children">What it holds to begin with.</param>
    /// <param name="disposed">Told when the merge is disposed, so whatever routes for it can forget it.</param>
    internal static FathomMonitor Live(IEnumerable<FathomLiveChild> children, Action<FathomMonitor>? disposed = null)
    {
        var live = new LiveMerge(disposed);
        var monitor = new FathomMonitor([], null, null, null, live: live);
        live.Replace(children, monitor);
        return monitor;
    }

    /// <summary>
    /// Replace what a live merge holds: children whose key and identity are unchanged are kept, running; the
    /// rest are started or stopped, and every attached reader follows. Returns how many were added, removed and kept.
    /// </summary>
    /// <param name="children">What it should hold now.</param>
    internal async ValueTask<(int Added, int Removed, int Kept)> ReplaceAsync(IEnumerable<FathomLiveChild> children)
    {
        if (_live is null) throw new InvalidOperationException("only a live merge can be replaced");
        (int added, int removed, int kept, List<FathomMonitor> retired) = _live.Replace(children, this);
        foreach (FathomMonitor monitor in retired) await monitor.DisposeAsync().ConfigureAwait(false);
        return (added, removed, kept);
    }

    /// <summary>The merge of several monitors: one reader, every leaf beneath, the empties gone.</summary>
    /// <param name="children">What to merge.</param>
    public static FathomMonitor Merge(IEnumerable<FathomMonitor> children)
    {
        ArgumentNullException.ThrowIfNull(children);

        var flattened = new List<FathomMonitor>();
        foreach (FathomMonitor child in children)
        {
            if (child.IsEmpty) continue;                       // identity: contributes nothing, owns nothing
            // Splice a plain merge; never splice a stamped node, which carries a name its children do not, nor
            // a live one, whose children change.
            if (child._poll is null && child._source is null && child._stamp is null && child._live is null) flattened.AddRange(child._children);
            else flattened.Add(child);
        }

        return flattened.Count switch
        {
            0 => Empty,
            1 => flattened[0],
            _ => new FathomMonitor(flattened, null, null, null),   // a merge holds no state of its own; it folds its children's
        };
    }

    /// <inheritdoc cref="Merge(IEnumerable{FathomMonitor})"/>
    public static FathomMonitor Merge(params FathomMonitor[] children) => Merge((IEnumerable<FathomMonitor>)children);

    /// <inheritdoc/>
    public IAsyncEnumerator<SnmpVariableSample> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => ReadAllAsync(new Terms(Buffer, CancellationToken.None), cancellationToken).GetAsyncEnumerator(cancellationToken);

    /// <summary>
    /// This monitor's stream, each reader of it holding at most <paramref name="capacity"/> samples it has not read yet in
    /// place of 1,048,576: fewer for a live view that wants the latest, more for a reader that must outlast a longer stall.
    /// A full buffer gives its oldest sample up to the newest, counted in <see cref="DroppedCount"/>; the polls never wait.
    /// </summary>
    /// <param name="capacity">How many samples may wait for the reader.</param>
    public IAsyncEnumerable<SnmpVariableSample> WithBuffer(int capacity) => Buffered(capacity, CancellationToken.None);

    /// <summary>
    /// <see cref="WithBuffer"/>, ended by <paramref name="finishing"/> as the monitor's own end would end it: nothing more
    /// arrives, and the reader still reads what was waiting. Cancelling the reader instead abandons it.
    /// </summary>
    /// <param name="capacity">How many samples may wait for the reader.</param>
    /// <param name="finishing">Ends the stream once what is waiting has been read.</param>
    internal IAsyncEnumerable<SnmpVariableSample> Buffered(int capacity, CancellationToken finishing)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        return ReadAllAsync(new Terms(capacity, finishing), CancellationToken.None);
    }

    // What one reader asked for: how many samples may wait for it, and what ends its stream once they are read.
    private readonly record struct Terms(int Capacity, CancellationToken Finishing);

    private async IAsyncEnumerable<SnmpVariableSample> ReadAllAsync(Terms terms, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (IsEmpty) yield break;
        // A monitor already disposed has nothing left to end a reader, so one attaching now would wait forever (beta DEV-002).
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // A tree that comes down to one finite source -- a replay, a store's history, a recording -- is read at the
        // reader's pace, its stamps applied as a merge applies them. The buffer below is the LIVE readers': a slow
        // reader of samples that keep coming wants the latest, so it drops the oldest. Pumped into it, a replay lost
        // every sample its reader had not caught up to, and said nothing.
        if (SingleSource(null) is ({ } leaf, var stamp))
        {
            // Nothing waits here but the source's own next sample, so finishing is leaving.
            using var leaving = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, terms.Finishing);
            await foreach (SnmpVariableSample sample in leaf.ReadSourceAsync(leaving.Token).ConfigureAwait(false))
                yield return stamp?.Invoke(sample) ?? sample;
            yield break;
        }

        // A full buffer gives its oldest sample up to the newest, because the poll never waits on a reader. The
        // item-dropped callback is the one place that discard is seen -- the writer's TryWrite answers true either way
        // -- so it is counted there, on the writing side. The reader says so on its own side, below.
        long dropped = 0;
        Channel<SnmpVariableSample> reader = Channel.CreateBounded<SnmpVariableSample>(
            new BoundedChannelOptions(terms.Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ =>
            {
                Interlocked.Increment(ref dropped);
                Interlocked.Increment(ref _dropped);
            });
        var completion = new Completion(() => reader.Writer.TryComplete());
        var attachments = new List<IDisposable>();
        using var pumps = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            Attach(reader.Writer, null, attachments, completion, pumps.Token);
            completion.Arm(attachments.Count);   // the stream ends when the LAST leaf has
            using CancellationTokenRegistration finished = terms.Finishing.UnsafeRegister(static writer => ((ChannelWriter<SnmpVariableSample>)writer!).TryComplete(), reader.Writer);

            // Said once a stretch of drops begins and once it ends -- the buffer empty again -- never once a sample: a
            // reader that has fallen behind drops as fast as the polls write, and a line each time would be a second flood.
            long said = 0;
            bool behind = false;
            await foreach (SnmpVariableSample sample in reader.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                long lost = Interlocked.Read(ref dropped);
                if (!behind && lost != said)
                {
                    behind = true;
                    if (_logger is { } logger) FathomLog.ReaderFellBehind(logger, terms.Capacity);
                }
                else if (behind && reader.Reader.Count == 0)
                {
                    behind = false;
                    if (_logger is { } logger) FathomLog.ReaderCaughtUp(logger, lost - said);
                    said = lost;
                }

                yield return sample;
            }
        }
        finally
        {
            await pumps.CancelAsync().ConfigureAwait(false);
            foreach (IDisposable attachment in attachments) attachment.Dispose();
        }
    }

    // A child's stamp is applied before its parent's — the same order the query path stamps in.
    private Func<SnmpVariableSample, SnmpVariableSample>? Beneath(Func<SnmpVariableSample, SnmpVariableSample>? stamp)
        => _stamp is { } own
            ? (stamp is null ? own : sample => stamp(own(sample)))
            : stamp;

    // The one leaf beneath this node and the stamps on the way down to it, when the tree's only leaf is a source.
    private (FathomMonitor? Leaf, Func<SnmpVariableSample, SnmpVariableSample>? Stamp) SingleSource(Func<SnmpVariableSample, SnmpVariableSample>? stamp)
    {
        Func<SnmpVariableSample, SnmpVariableSample>? mine = Beneath(stamp);
        if (_source is not null) return (this, mine);
        return _poll is null && _live is null && _children is [var only] ? only.SingleSource(mine) : (null, null);
    }

    // A source leaf read directly, counted among its readers as a pump is.
    private async IAsyncEnumerable<SnmpVariableSample> ReadSourceAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _pumps);
        try
        {
            await foreach (SnmpVariableSample sample in _source!.WithCancellation(cancellationToken).ConfigureAwait(false))
                yield return sample;
        }
        finally
        {
            Interlocked.Decrement(ref _pumps);
        }
    }

    private void Attach(
        ChannelWriter<SnmpVariableSample> writer,
        Func<SnmpVariableSample, SnmpVariableSample>? stamp,
        List<IDisposable> attachments,
        Completion completion,
        CancellationToken pumps)
    {
        Func<SnmpVariableSample, SnmpVariableSample>? mine = Beneath(stamp);

        if (_poll is not null) attachments.Add(_poll.Attach(writer, mine, completion.Done));
        else if (_source is not null) attachments.Add(Pump(_source, writer, mine, completion, pumps));
        else if (_live is not null) attachments.Add(_live.Attach(writer, mine, completion, pumps));   // one leaf to the reader, however many beneath
        else foreach (FathomMonitor child in _children) child.Attach(writer, mine, attachments, completion, pumps);
    }

    // A leaf over an arbitrary sequence has nothing to attach to, so this reader reads it: one pump, ended by
    // the reader's own token, its failure handed to the reader as the channel's fault.
    private Pumping Pump(
        IAsyncEnumerable<SnmpVariableSample> source,
        ChannelWriter<SnmpVariableSample> writer,
        Func<SnmpVariableSample, SnmpVariableSample>? stamp,
        Completion completion,
        CancellationToken stop)
    {
        Interlocked.Increment(ref _pumps);
        Task pump = Task.Run(async () =>
        {
            try
            {
                await foreach (SnmpVariableSample sample in source.WithCancellation(stop).ConfigureAwait(false))
                    writer.TryWrite(stamp?.Invoke(sample) ?? sample);
            }
            catch (OperationCanceledException)
            {
                // the reader left
            }
#pragma warning disable CA1031 // the pump is the reader's proxy: whatever the source throws is the reader's to see, as the channel's fault
            catch (Exception failure)
#pragma warning restore CA1031
            {
                writer.TryComplete(failure);
            }
            finally
            {
                Interlocked.Decrement(ref _pumps);
                completion.Done();
            }
        }, CancellationToken.None);
        return new Pumping(pump);
    }

    private sealed class Pumping(Task pump) : IDisposable
    {
        public void Dispose() => _ = pump;
    }

    // Counts the leaves a reader waits for; completes the reader once, when the last is done or when told to.
    private sealed class Completion(Action complete)
    {
        private int _remaining;
        private bool _armed;
        private int _completed;

        public void Done()
        {
            if (Interlocked.Decrement(ref _remaining) == 0 && Volatile.Read(ref _armed)) Complete();
        }

        public void Arm(int leaves)
        {
            Volatile.Write(ref _armed, true);
            if (Interlocked.Add(ref _remaining, leaves) == 0) Complete();
        }

        /// <summary>Done regardless of what remains — a leaf detached before it could say so.</summary>
        public void Cancel() => Complete();

        private void Complete()
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0) complete();
        }
    }

    // The state of a live merge: its children by key, and every reader attached to it, each holding its own
    // attachments per child so a child can be swapped beneath the reader.
    private sealed class LiveMerge(Action<FathomMonitor>? disposed)
    {
        private readonly System.Threading.Lock _gate = new();
        private readonly Dictionary<string, (object Identity, FathomMonitor Monitor)> _children = new(StringComparer.Ordinal);
        private readonly List<LiveReader> _readers = [];
        private bool _ended;                                      // disposed: its own leaf is released, for every reader to come too

        public int ReaderCount { get { lock (_gate) return _readers.Count; } }

        public (int Added, int Removed, int Kept, List<FathomMonitor> Retired) Replace(IEnumerable<FathomLiveChild> children, FathomMonitor owner)
        {
            lock (_gate)
            {
                var wanted = new Dictionary<string, FathomLiveChild>(StringComparer.Ordinal);
                foreach (FathomLiveChild child in children) wanted.TryAdd(child.Key, child);

                var retired = new List<FathomMonitor>();
                foreach (string key in _children.Keys.ToArray())
                {
                    if (wanted.TryGetValue(key, out FathomLiveChild same) && ReferenceEquals(same.Identity, _children[key].Identity)) continue;
                    foreach (LiveReader reader in _readers) reader.Detach(key);
                    retired.Add(_children[key].Monitor);
                    _children.Remove(key);
                }

                int added = 0;
                foreach (FathomLiveChild child in wanted.Values)
                {
                    if (_children.ContainsKey(child.Key)) continue;
                    FathomMonitor monitor = child.Watch();
                    _children[child.Key] = (child.Identity, monitor);
                    foreach (LiveReader reader in _readers) reader.Attach(child.Key, monitor);
                    added++;
                }

                owner._children = [.. _children.Values.Select(entry => entry.Monitor)];
                return (added, retired.Count, _children.Count - added, retired);
            }
        }

        public LiveReader Attach(ChannelWriter<SnmpVariableSample> writer, Func<SnmpVariableSample, SnmpVariableSample>? stamp, Completion parent, CancellationToken pumps)
        {
            lock (_gate)
            {
                var reader = new LiveReader(this, writer, stamp, new Completion(parent.Done), pumps);
                reader.Inner.Arm(_children.Count + (_ended ? 0 : 1)); // + the leaf this merge itself holds until it is disposed
                foreach ((string key, (_, FathomMonitor monitor)) in _children) reader.Attach(key, monitor, counted: true);
                _readers.Add(reader);
                return reader;
            }
        }

        public async ValueTask DisposeAsync(FathomMonitor owner)
        {
            List<FathomMonitor> children;
            LiveReader[] readers;
            lock (_gate)
            {
                children = [.. _children.Values.Select(entry => entry.Monitor)];
                _children.Clear();
                readers = [.. _readers];
                _ended = true;
            }

            foreach (FathomMonitor child in children) await child.DisposeAsync().ConfigureAwait(false);
            foreach (LiveReader reader in readers) reader.Inner.Done();   // the merge's own leaf, released
            disposed?.Invoke(owner);
        }

        public void Forget(LiveReader reader)
        {
            lock (_gate) _readers.Remove(reader);
        }
    }

    // One reader of a live merge: the channel it holds, and its attachments to each child, by key.
    private sealed class LiveReader(
        LiveMerge merge,
        ChannelWriter<SnmpVariableSample> writer,
        Func<SnmpVariableSample, SnmpVariableSample>? stamp,
        Completion inner,
        CancellationToken pumps) : IDisposable
    {
        private readonly Dictionary<string, (List<IDisposable> Attachments, Completion Completion)> _attached = new(StringComparer.Ordinal);

        public Completion Inner => inner;

        public void Attach(string key, FathomMonitor child, bool counted = false)
        {
            if (!counted) inner.Arm(1);                              // one more leaf to wait for
            var completion = new Completion(inner.Done);            // the child is one leaf to this reader, however many beneath it
            var attachments = new List<IDisposable>();
            child.Attach(writer, stamp, attachments, completion, pumps);
            completion.Arm(attachments.Count);
            _attached[key] = (attachments, completion);
        }

        public void Detach(string key)
        {
            if (!_attached.Remove(key, out (List<IDisposable> Attachments, Completion Completion) entry)) return;
            foreach (IDisposable attachment in entry.Attachments) attachment.Dispose();
            entry.Completion.Cancel();                              // it will not say so itself once detached
        }

        public void Dispose()
        {
            merge.Forget(this);
            foreach (string key in _attached.Keys.ToArray()) Detach(key);
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_live is not null) await _live.DisposeAsync(this).ConfigureAwait(false);
        else foreach (FathomMonitor child in _children) await child.DisposeAsync().ConfigureAwait(false);
        if (_owned is not null) await _owned.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>One child of a live merge: what it is keyed by, whose it is, and how to watch it.</summary>
/// <param name="Key">The key: where in the tree, and with what plan.</param>
/// <param name="Identity">The node itself; a different instance under the same key is a different child.</param>
/// <param name="Watch">How to start it.</param>
internal readonly record struct FathomLiveChild(string Key, object Identity, Func<FathomMonitor> Watch);
