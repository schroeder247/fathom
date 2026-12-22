// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// <b>A node polling on its own heartbeat.</b> What a node that owns a schedule starts when it is told to
/// observe: a <see cref="PeriodicTimer"/> at the plan's interval, after the plan's offset, each tick reading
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
/// again on the next, because one bad tick must not stop the cadence.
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
    // exist yet — the race a fake clock advanced right after Observe used to lose.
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
        // The first tick is one interval in, after the offset — NOT immediate, and that is a decision. Observe
        // schedules; GetAsync reads NOW, at any depth, and the composite already offers it.
        if (plan.Offset > TimeSpan.Zero) _first = Task.Delay(plan.Offset + plan.Interval, clock, _stop.Token);
        else _timer = new PeriodicTimer(plan.Interval, clock);
        // Said once the cadence is armed, so "polling every 1s" in the log is true when it is read.
        FathomLog.Polling(_logger, _node, plan.Objects.Count, plan.Interval.TotalSeconds, plan.Offset.TotalSeconds);
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Start polling <paramref name="plan"/> against <paramref name="source"/>, as a monitor that owns the poll.</summary>
    /// <param name="plan">Fully resolved by the time it arrives — every level has had its word.</param>
    /// <param name="source">What to read on each tick.</param>
    /// <param name="clock">The clock the cadence runs on.</param>
    /// <param name="logger">Where the ticks report; silent when <see langword="null"/>.</param>
    /// <param name="node">What the poll calls itself in its events; the source's name when <see langword="null"/>.</param>
    /// <param name="metrics">Where the poll measures itself; the package's own meter when <see langword="null"/>.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The monitor owns the poll and disposes it; nothing else holds it.")]
    public static FathomMonitor Start(FathomPollPlan plan, ISnmpQueryable source, TimeProvider clock, ILogger? logger = null, string? node = null, FathomEnvironmentMetrics? metrics = null)
        => FathomMonitor.Over(new FathomPoll(plan, source, clock, logger, node, metrics));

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
        try
        {
            await foreach (SnmpVariableSample sample in _source.GetAsync(_plan.Objects, stop).ConfigureAwait(false))
            {
                Latest[sample.Object] = sample;                                          // true even with no reader
                foreach (KeyValuePair<Subscription, byte> reader in _readers) reader.Key.Write(sample);   // lock-free; .Keys locks and copies
            }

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
            foreach (SnmpObjectReference asked in _plan.Objects)
            {
                SnmpVariableSample failed = SnmpVariableSample.FromFailure(asked, failure, at);
                foreach (KeyValuePair<Subscription, byte> reader in _readers) reader.Key.Write(failed);
            }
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
