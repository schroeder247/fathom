// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// <b>A node polling on its own heartbeat.</b> What a node that owns a schedule starts when it is told to
/// watch: a <see cref="PeriodicTimer"/> at the plan's interval, after the plan's offset, each tick reading
/// the plan's objects from the node's source, writing the latest sample of each object (so
/// <see cref="FathomMonitor.Current"/> is true with nobody reading) and writing each sample into every attached
/// reader's channel (so a slow consumer costs its own dropped samples and never a missed poll, and never
/// costs another reader anything). There is no registry and no shared clock: the poll is the node's, and it
/// ends with the monitor.
/// </summary>
/// <remarks>
/// The only hand-written loop in the core, and the smallest it can be: the adapter that makes a periodic
/// timer a sequence of reads. Reads never overlap: a read that outlasts its interval stretches the loop, and
/// the tick it missed is taken the moment it finishes (<see cref="PeriodicTimer"/> coalesces missed ticks
/// into one), so a slow target never piles requests onto itself and never falls out of cadence for good. A
/// source that throws — before it returns a sequence or while enumerating — answers this tick with a failure for
/// each object it asked (<see cref="SnmpVariableSample.Failure"/>), after whatever it yielded first, and is asked
/// again on the next, because one bad tick must not stop the cadence. A tick's samples go to the readers together, when the
/// tick has them all: each can then say what the rest of its row said (<see cref="SnmpVariableSample.Column"/>), whichever
/// column the device sent first.
/// </remarks>
internal sealed class FathomPoll : IAsyncDisposable
{
    private readonly FathomPollPlan _plan;
    private readonly ISnmpQueryable _source;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly string _node;
    private long _tick;
    private readonly FathomFailureStreak _streak = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Subscription, byte> _readers = new();
    // The first tick's timer is created HERE, synchronously, so time cannot move past a timer that does not
    // exist yet — the race a fake clock advanced right after Watch used to lose.
    private readonly PeriodicTimer? _timer;
    private readonly Task? _first;
    private readonly Task _loop;
    private int _disposed;

    private static readonly FathomEnvironmentMetrics Unhosted = new();
    private readonly FathomEnvironmentMetrics _metrics;
    private readonly System.Threading.Lock _status = new();
    private long _ticks, _failures;
    private DateTimeOffset? _lastTickAt, _lastFailureAt;
    private TimeSpan? _lastDuration;
    private string? _lastFailure;

    /// <summary>What this poll knows about itself right now.</summary>
    public FathomPollStatus Status
    {
        get
        {
            lock (_status)
                return new FathomPollStatus(
                    1,
                    _lastTickAt is { } at && (_lastFailureAt is null || at > _lastFailureAt) ? 1 : 0,
                    _source is IFathomCircuit { Circuit: FathomCircuit.Open or FathomCircuit.Isolated } ? 1 : 0,
                    _ticks, _failures, _lastTickAt, _lastDuration, _lastFailureAt, _lastFailure);
        }
    }

    private FathomPoll(FathomPollPlan plan, ISnmpQueryable source, TimeProvider clock, ILogger? logger, string? node, FathomEnvironmentMetrics? metrics)
    {
        _metrics = metrics ?? Unhosted;
        _plan = plan;
        _source = source;
        _clock = clock;
        _logger = logger ?? NullLogger.Instance;
        _node = node ?? Describe(source);
        // The first tick is one interval in, after the offset — NOT immediate, and that is a decision. Watch
        // schedules; GetAsync reads NOW, at any depth, and the composite already offers it.
        if (plan.Offset > TimeSpan.Zero) _first = Task.Delay(plan.Offset + plan.Interval, clock, _stop.Token);
        else _timer = new PeriodicTimer(plan.Interval, clock);
        // Said once the cadence is armed, so "polling every 1s" in the log is true when it is read.
        FathomLog.Polling(_logger, _node, plan.Objects.Count, plan.Interval.TotalSeconds, plan.Offset.TotalSeconds);
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    // Every poll running over a source, by what it reads and how often: the source holds them, so they go when it does.
    private static readonly ConditionalWeakTable<object, Dictionary<Reading, FathomPoll>> Running = [];

    // What makes two polls of one source the same poll. Not the offset: it says when a poll first ticks, and one already
    // ticking answers both. The MIB is part of it, because the samples carry its names.
    private readonly record struct Reading(FathomPollPlan Plan, TimeProvider Clock, SnmpMib? Mib);

    private Reading _key;
    private Dictionary<Reading, FathomPoll>? _among;
    private int _shares;

    /// <summary>
    /// <b>Watch what <paramref name="plan"/> reads, through the one poll of it.</b> The first watcher starts the poll; another of
    /// the same objects as often, of the same source, joins it, and the device is asked once for them all. The poll ends with
    /// the last of the monitors.
    /// </summary>
    /// <param name="plan">Fully resolved by the time it arrives — every level has had its word.</param>
    /// <param name="source">What to read on each tick.</param>
    /// <param name="clock">The clock the cadence runs on.</param>
    /// <param name="logger">Where the ticks report; silent when <see langword="null"/>.</param>
    /// <param name="node">What the poll calls itself in its events; the source's name when <see langword="null"/>.</param>
    /// <param name="metrics">Where the poll measures itself; the package's own meter when <see langword="null"/>.</param>
    /// <param name="of">Whose poll it is, when <paramref name="source"/> is a view made for this call; the source when <see langword="null"/>.</param>
    /// <param name="mib">What the view names with, when it is one.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The monitors share the poll, and the last one disposed ends it.")]
    public static FathomMonitor Start(FathomPollPlan plan, ISnmpQueryable source, TimeProvider clock, ILogger? logger = null, string? node = null, FathomEnvironmentMetrics? metrics = null, object? of = null, SnmpMib? mib = null)
    {
        var key = new Reading(new FathomPollPlan(plan.Objects, plan.Interval), clock, mib);
        Dictionary<Reading, FathomPoll> among = Running.GetValue(of ?? source, static _ => []);
        lock (among)
        {
            if (!among.TryGetValue(key, out FathomPoll? poll))
                among[key] = poll = new FathomPoll(plan, source, clock, logger, node, metrics) { _key = key, _among = among };
            poll._shares++;
            return FathomMonitor.Over(new FathomPollShare(poll));
        }
    }

    /// <summary>One monitor fewer; the last one ends the poll.</summary>
    internal async ValueTask ReleaseAsync()
    {
        lock (_among!)
        {
            if (--_shares > 0) return;
            _among.Remove(_key);
        }

        await DisposeAsync().ConfigureAwait(false);
    }

    private static string Describe(ISnmpQueryable source) => source switch
    {
        ISnmpChannel channel => channel.Target.Name,
        IFathomScope scope => scope.Name,
        _ => source.GetType().Name,
    };

    /// <summary>The most recent sample of each object, written by the poll and never by a reader.</summary>
    public ConcurrentDictionary<SnmpObjectReference, SnmpVariableSample> Latest { get; } = new();

    /// <summary>How many readers are attached right now — a reader sees what arrives after it attaches.</summary>
    public int Readers => _readers.Count;

    /// <summary>
    /// Attach a reader's channel: every sample from now on is written to it, stamped as the reader's path
    /// asks, and <paramref name="completed"/> is called once when this poll ends. Disposing the result detaches.
    /// </summary>
    /// <param name="writer">The reader's channel.</param>
    /// <param name="stamp">The provenance the nodes between this poll and the reader add, or <see langword="null"/>.</param>
    /// <param name="completed">Called once when the poll ends.</param>
    public IDisposable Attach(ChannelWriter<SnmpVariableSample> writer, Func<SnmpVariableSample, SnmpVariableSample>? stamp, Action completed)
    {
        var subscription = new Subscription(writer, stamp, completed);
        _readers[subscription] = 0;
        if (Volatile.Read(ref _disposed) != 0) subscription.Complete();   // attached after the poll ended
        return new Detach(this, subscription);
    }

    private async Task RunAsync(CancellationToken stop)
    {
        // The cadence is nobody's: a poll started by a request, or by the span of the reload that added its target,
        // would otherwise put every tick it ever takes into that one trace.
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();
        try
        {
            PeriodicTimer timer;
            if (_first is not null)
            {
                await _first.ConfigureAwait(false);
                timer = new PeriodicTimer(_plan.Interval, _clock);   // anchored at the first tick, so the cadence keeps the offset
                await ReadAsync(stop).ConfigureAwait(false);
            }
            else
            {
                timer = _timer!;
            }

            using (timer)
                while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
                    await ReadAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    private async Task ReadAsync(CancellationToken stop)
    {
        // One try around both the call and the enumeration: a source may throw BEFORE it returns a sequence
        // (a disposed socket, a rejected argument) or while enumerating, and either is one bad tick. The
        // channel beneath has already logged it; the cadence's job is to ask again next tick.
        long tick = Interlocked.Increment(ref _tick);
        long started = _clock.GetTimestamp();
        // The tick's span, and the root of its trace: every exchange the read costs is a child of it, so one trace is one tick.
        using Activity? activity = FathomEnvironmentTracing.Source.StartActivity(FathomTelemetryNames.SpanPoll);
        activity?.SetTag(FathomTelemetryNames.TagNode, _node).SetTag(FathomTelemetryNames.TagTick, tick);
        List<SnmpVariableSample> answered = [];
        try
        {
            await foreach (SnmpVariableSample read in _source.GetAsync(_plan.Objects, stop).ConfigureAwait(false))
            {
                // A counter says how fast it went up since the poll before, here where the one before is held once.
                SnmpVariableSample sample = Latest.TryGetValue(read.Object, out SnmpVariableSample? before) ? FathomAnalysis.Rated(read, before) : read;
                Latest[sample.Object] = sample;                                          // true even with no reader
                answered.Add(sample);
            }

            Publish(answered);

            TimeSpan took = _clock.GetElapsedTime(started);
            if (_streak.Answered() is > 0 and long failed) FathomLog.PollRecovered(_logger, _node, tick, failed);
            _metrics.Polled(_node, took);
            lock (_status)
            {
                _ticks++;
                _lastTickAt = _clock.GetUtcNow();
                _lastDuration = took;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Publish(answered);
            throw;
        }
#pragma warning disable CA1031 // one bad tick must not stop the cadence; it is logged with its id and asked again
        catch (Exception failure)
#pragma warning restore CA1031
        {
            TimeSpan took = _clock.GetElapsedTime(started);
            if (_streak.Failed() is var failures && failures == 1) FathomLog.PollFailed(_logger, failure, _node, tick);
            else FathomLog.PollFailedAgain(_logger, _node, tick, failures, failure.Message);
            _metrics.Polled(_node, took, failure);
            activity.Fail(failure);
            DateTimeOffset at = _clock.GetUtcNow();
            lock (_status)
            {
                _ticks++;
                _failures++;
                _lastFailureAt = at;
                _lastFailure = $"{failure.GetType().Name}: {failure.Message}";
            }

            // The tick's answer: a failure for each object it asked, to every reader, where it used to say nothing --
            // so a reader can tell a device that failed from one that was silent. Not into Latest: Current is what
            // the device said, and it said nothing.
            Publish(answered);
            foreach (SnmpObjectReference asked in _plan.Objects)
            {
                SnmpVariableSample failed = SnmpVariableSample.FromFailure(asked, failure, at);
                foreach (KeyValuePair<Subscription, byte> reader in _readers) reader.Key.Write(failed);
            }
        }
    }

    // Latest keeps the samples as they were read: one that carried its poll would keep the whole of a poll for a row long gone.
    private void Publish(List<SnmpVariableSample> answered)
    {
        if (answered.Count == 0 || _readers.IsEmpty) return;
        var rows = new SnmpPollRows(answered);
        foreach (SnmpVariableSample sample in answered)
        {
            SnmpVariableSample published = sample with { Poll = rows };
            foreach (KeyValuePair<Subscription, byte> reader in _readers) reader.Key.Write(published);   // lock-free; .Keys locks and copies
        }
    }

    /// <summary>One reader's channel, the stamps its path adds, and what to tell it when the poll ends.</summary>
    private sealed class Subscription(ChannelWriter<SnmpVariableSample> writer, Func<SnmpVariableSample, SnmpVariableSample>? stamp, Action completed)
    {
        private int _completed;

        public void Write(SnmpVariableSample sample) => writer.TryWrite(stamp?.Invoke(sample) ?? sample);

        public void Complete()
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0) completed();
        }
    }

    private sealed class Detach(FathomPoll poll, Subscription subscription) : IDisposable
    {
        public void Dispose() => poll._readers.TryRemove(subscription, out _);
    }

    /// <summary>Stop the poll, wait for a read in flight, and tell every reader it has ended.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        await _stop.CancelAsync().ConfigureAwait(false);
        try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { /* stopping */ }
        foreach (KeyValuePair<Subscription, byte> reader in _readers) reader.Key.Complete();
        _timer?.Dispose();
        _stop.Dispose();
    }
}

/// <summary>
/// One monitor's part in a poll: its own readers, told when this monitor ends though the poll may go on for others.
/// </summary>
/// <param name="poll">The poll shared.</param>
internal sealed class FathomPollShare(FathomPoll poll) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Reader, byte> _readers = new();
    private int _disposed;

    /// <inheritdoc cref="FathomPoll.Status"/>
    public FathomPollStatus Status => poll.Status;

    /// <inheritdoc cref="FathomPoll.Latest"/>
    public ConcurrentDictionary<SnmpObjectReference, SnmpVariableSample> Latest => poll.Latest;

    /// <summary>How many readers this monitor has.</summary>
    public int Readers => _readers.Count;

    /// <inheritdoc cref="FathomPoll.Attach"/>
    public IDisposable Attach(ChannelWriter<SnmpVariableSample> writer, Func<SnmpVariableSample, SnmpVariableSample>? stamp, Action completed)
    {
        var reader = new Reader(this, completed);
        _readers[reader] = 0;
        reader.Attached = poll.Attach(writer, stamp, reader.Complete);
        if (Volatile.Read(ref _disposed) != 0) reader.Complete();                             // attached after the monitor ended
        return reader;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await poll.ReleaseAsync().ConfigureAwait(false);                                      // the last share waits for a read in flight, so its sample is the readers'
        foreach (Reader reader in _readers.Keys)
        {
            reader.Attached?.Dispose();
            reader.Complete();
        }
    }

    private sealed class Reader(FathomPollShare share, Action completed) : IDisposable
    {
        private int _completed;

        public IDisposable? Attached { get; set; }

        public void Complete()
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0) completed();
        }

        public void Dispose()
        {
            Attached?.Dispose();
            share._readers.TryRemove(this, out _);
        }
    }
}
