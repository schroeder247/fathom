// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>The data plane: the integration point, and where processing begins.</b> Everything from the
/// environment down is acquisition — a stateless pipe that, told to watch, yields
/// <see cref="SnmpVariableSample"/>s named, typed and stamped. Everything done <i>with</i> the data starts
/// here. The plane owns the one poll the config's variables declare (<see cref="FathomPollPlan.Declared"/>,
/// observed at the root), or any watch it is given, and multiplexes it; the config's watches are named
/// views of it (<see cref="Watch"/>): a cmdlet, a store, a detector and an exporter all enumerate this same instance,
/// each on its own bounded channel, and the tree is read once.
/// </summary>
/// <remarks>
/// It is the stream (<see cref="IAsyncEnumerable{T}"/> — the subscription is the enumeration; there is no
/// callback list), the live state (<see cref="Current"/>), and the time axis (<see cref="Windows"/>). A
/// detector is a <c>Select</c> over it with a predictor — ML.NET's <c>PredictionEngine.Predict</c> is that
/// delegate, and needs nothing here. Disposing the plane ends the poll; DI does that with the container.
/// <para>
/// <b>Threads and ownership.</b> Safe to share: any number of readers may enumerate it at once from any thread, each
/// on its own bounded channel, so a slow reader holds back nobody else and the tree is still read once. A reader
/// stops by its cancellation token or by leaving its <c>await foreach</c>. The plane owns its poll; the tree it
/// watches stays its owner's.
/// </para>
/// </remarks>
public sealed class FathomDataPlane : IAsyncEnumerable<SnmpVariableSample>, IAsyncDisposable
{
    private readonly FathomMonitor _monitor;
    private readonly List<(CancellationTokenSource Stop, Task Reading)> _readers = [];
    private readonly Lock _reading = new();

    /// <summary>A plane over one watch: what <paramref name="source"/> yields for <paramref name="plan"/>, polled from now on.</summary>
    /// <param name="source">The environment — or any node; the plane does not care how deep.</param>
    /// <param name="plan">What to poll, and how often by default; the tree's levels have their word.</param>
    public FathomDataPlane(IFathomPollable source, FathomPollPlan plan)
        : this((source ?? throw new ArgumentNullException(nameof(source))).Watch(plan ?? throw new ArgumentNullException(nameof(plan))))
    {
    }

    /// <summary>A plane over one watch of several sources — environments, scopes, anything pollable — merged.</summary>
    /// <param name="plan">What to poll.</param>
    /// <param name="sources">What to watch.</param>
    public static FathomDataPlane Over(FathomPollPlan plan, params IEnumerable<IFathomPollable> sources)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(sources);
        return new FathomDataPlane(FathomMonitor.Merge(sources.Select(source => source.Watch(plan))));
    }

    /// <summary>A plane over a poll already running.</summary>
    /// <param name="monitor">The watch.</param>
    /// <param name="logger">
    /// Where a reader says it fell behind (1032) and, once it has caught up, how many samples it dropped (1033);
    /// silent when <see langword="null"/>, and counted in <see cref="DroppedCount"/> either way.
    /// </param>
    public FathomDataPlane(FathomMonitor monitor, ILogger? logger = null)
    {
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        if (logger is not null) monitor.Logging(logger);
    }

    /// <summary>
    /// How many samples the plane's readers have dropped because they fell behind (<see cref="FathomMonitor.DroppedCount"/>):
    /// a reader that cannot keep up costs itself its oldest samples, never the polls a missed tick. The hosted plane
    /// reports it as <c>fathom.plane.dropped</c>.
    /// </summary>
    public long DroppedCount => _monitor.DroppedCount;

    private IReadOnlyDictionary<string, FathomWatch> _watches = new Dictionary<string, FathomWatch>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The config's watches, by name: the subscriptions over this plane. A watch is a view, so it costs the devices
    /// nothing — what is polled is the tree's variables — and the hosted plane follows the config's.
    /// </summary>
    public IReadOnlyDictionary<string, FathomWatch> Watches => Volatile.Read(ref _watches);

    /// <summary>Put these watches in place of the ones the plane had: what a changed config says.</summary>
    /// <param name="watches">The watches, read.</param>
    public void Subscribe(IEnumerable<FathomWatch> watches)
    {
        ArgumentNullException.ThrowIfNull(watches);
        Volatile.Write(ref _watches, watches.ToDictionary(watch => watch.Name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <b>The samples the watch called <paramref name="name"/> admits</b>, from the moment the reader attaches: a stream
    /// like the plane itself, so LINQ composes over it. The watch is looked up per sample, so a reader stays attached
    /// across a reload and reads the watch as it stands.
    /// </summary>
    /// <param name="name">The watch's name.</param>
    /// <exception cref="KeyNotFoundException">The plane has no watch of that name.</exception>
    public IAsyncEnumerable<SnmpVariableSample> Watch(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!Watches.ContainsKey(name)) throw new KeyNotFoundException($"the plane has no watch named '{name}'; it has {(Watches.Count == 0 ? "none" : string.Join(", ", Watches.Keys.Order(StringComparer.OrdinalIgnoreCase)))}");
        return this.Where(sample => Watches.TryGetValue(name, out FathomWatch? watch) && watch.Admits(sample));
    }

    private IDisposable? _following;

    /// <summary>What the plane follows — its subscription to the config — ended when the plane is.</summary>
    /// <param name="following">The subscription.</param>
    internal void Following(IDisposable? following) => _following = following;

    /// <summary>
    /// A plane over any stream of samples — a replay from a store, a recording, a test's array — so windows,
    /// predicates and serving work over history exactly as they do live.
    /// </summary>
    /// <param name="samples">The stream.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the plane owns the monitor and disposes it")]
    public static FathomDataPlane Over(IAsyncEnumerable<SnmpVariableSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return new FathomDataPlane(FathomMonitor.Over(samples));
    }

    /// <summary>
    /// Serve what the plane sees: one twin per target, each on its own socket, fed for as long as the plane
    /// runs. Managers read the twins; each device still sees the one poll.
    /// </summary>
    /// <param name="bind">Where a target's twin listens, by target name; any free loopback port when <see langword="null"/>.</param>
    /// <param name="community">The community every twin answers; anyone when <see langword="null"/>.</param>
    /// <param name="mib">The names the twins answer in.</param>
    public SnmpServedTwins Serve(Func<string, System.Net.IPEndPoint>? bind = null, string? community = null, SnmpMib? mib = null)
        => SnmpServe.Serve(this, bind, community, mib);

    /// <summary>The most recent sample of every object polled — live state, accurate whether or not anyone is reading.</summary>
    public IEnumerable<SnmpVariableSample> Current => _monitor.Current;

    /// <summary>How many polls run beneath — one per (target, cadence), whatever the number of consumers.</summary>
    public int Leaves => _monitor.Leaves;

    /// <summary>How many consumers are enumerating right now.</summary>
    public int Readers => _monitor.Readers;

    // Where(string) and Select(string) used to live here, which made a text query a property of a WATCH.
    // But a watch is only a read repeated on an interval, so the same words belong to any stream of samples:
    // they are extensions on IAsyncEnumerable<SnmpVariableSample> now (FathomSampleQueries), which a one-time
    // read, a walk, a table and replayed history all are -- and which this type keeps by being one.
    /// <summary>
    /// Rules on the data: when a sample says this, log that. The plane reads itself once for all of them and
    /// each rule logs its message with the sample's full provenance when it becomes true of an object, and again
    /// when it is over (<see cref="FathomAlerts.Alerts"/>), under <paramref name="logger"/>'s category —
    /// <c>Fathom.Rules.{environment}</c> for the hosted plane. Disposing the result stops them.
    /// </summary>
    /// <param name="logger">Where matches go.</param>
    /// <param name="rules">The rules.</param>
    public IDisposable Log(ILogger logger, params IEnumerable<FathomLogRule> rules)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(rules);
        return Log(logger, new FathomLogTap(logger, [.. rules]));
    }

    /// <summary>The same, through a tap its caller keeps: a changed config gives it new rules and it goes on reading.</summary>
    internal IDisposable Log(ILogger logger, FathomLogTap tap)
    // Stopped by finishing: a sample already polled is still judged, so a reload or a stop never costs an alert.
    {
        _rules = tap;
        return Read("rules", logger, stop => tap.WriteAsync(Buffered(FathomMonitor.Buffer, stop), CancellationToken.None));
    }

    private FathomLogTap? _rules;

    /// <summary>How far the plane's rules have read, from now on: for a reader that stops with what they say of its last sample. Dispose it when it has.</summary>
    public FathomJudged Judging() => new(_rules);

    /// <summary>
    /// <b>The observed policies, applied.</b> The plane reads itself once for them: every sample goes to the
    /// device it came from, which judges it against the observed policies armed there; when one takes effect
    /// or is released the root routes its polls again, and the readers already attached see the device at its
    /// new cadence, with its new watches, or not at all. Disposing the result stops it.
    /// </summary>
    /// <param name="root">The tree the samples came from.</param>
    /// <param name="clock">The clock a policy's hold is measured on; the system clock by default.</param>
    /// <param name="audit">Where an activation, a release and an audit are said; silent when <see langword="null"/>.</param>
    public IDisposable Enforce(FathomEnvironments root, TimeProvider? clock = null, ILogger? audit = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        return Read("policies", audit, stop => new FathomPolicyTap(root, clock ?? TimeProvider.System, audit, stop).WriteAsync(this, stop));
    }

    // One reader of the plane, beside the others: stopped by the handle it returns, which also forgets it (a reload
    // asks again, and the plane must not keep every reader it ever had). A reader that fails is said with its name and
    // ends alone; the plane, its other readers and the plane's own disposal go on.
    private Reading Read(string name, ILogger? logger, Func<CancellationToken, Task> read)
    {
        var stop = new CancellationTokenSource();
        Task reading = Task.Run(async () =>
        {
            using FathomTelemetry.Detached _ = FathomTelemetry.Detach();                 // a reader outlives whoever attached it
            try { await read(stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* stopped */ }
#pragma warning disable CA1031 // the reader's failure is its own, said here; it must not surface as the plane's, in DisposeAsync
            catch (Exception failure) { if (logger is not null) FathomLog.ReaderFailed(logger, failure, name); }
#pragma warning restore CA1031
        }, CancellationToken.None);
        var entry = (stop, reading);
        lock (_reading) _readers.Add(entry);
        return new Reading(this, entry);
    }

    // One sample to the device it came from; a change in what is in force there re-routes the tree. A denial
    // is lifted by time alone -- the device is not polled while it holds -- so one is followed by a timer.
    private sealed class FathomPolicyTap(FathomEnvironments root, TimeProvider clock, ILogger? audit, CancellationToken stopped) : IFathomSampleSink
    {
        public async ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sample);
            if (sample.Failure is not null) return;                       // a failure says nothing of the value a policy judges
            if (sample.Environment is null || sample.Target is null) return;
            if (!root.TryGetValue(sample.Environment, out FathomEnvironment? environment)) return;
            if (!environment.TryGet(sample.Target, out IFathomTargetNode? node) || node is not FathomTargetNode target) return;
            bool changed = target.Observed(sample, clock, audit);
            if (changed) await root.RerouteAsync(cancellationToken).ConfigureAwait(false);
            // A denial in force is lifted by time alone, so a timer follows it; a later match extends the
            // hold, and the timer, when it fires, re-arms itself for what is left rather than giving up.
            if (changed && target.Denied) Lift(target);
        }

        private void Lift(FathomTargetNode target)
        {
            // Measured from the match, not from now: the sample was judged when it arrived, and this runs
            // after the re-route, however long that took -- the hold is the policy's word, not the plane's lag.
            if (target.DeniedUntil() is not { } until) return;
            // Armed only once its stop registration exists, so the lift can let go of both: a timer and a registration
            // per denial used to be held for the plane's whole life.
            CancellationTokenRegistration registration = default;
            ITimer? timer = null;
            timer = clock.CreateTimer(_ =>
            {
                if (stopped.IsCancellationRequested) return;
                if (target.Expired(clock, audit))
                {
                    registration.Dispose();
                    timer?.Dispose();
                    _ = RerouteAsync(target.Target.Name);
                    return;
                }

                // Matched again since: the hold moved. Wait out the rest of it.
                if (target.DeniedUntil() is { } later) timer?.Change(Remaining(later), Timeout.InfiniteTimeSpan);
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            registration = stopped.Register(timer.Dispose);
            timer.Change(Remaining(until), Timeout.InfiniteTimeSpan);
        }

        // The re-route a lifted hold asks for, on the timer's thread: a failure is said (1035), where it was dropped.
        private async Task RerouteAsync(string target)
        {
            try { await root.RerouteAsync(stopped).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stopped.IsCancellationRequested) { /* the plane stopped */ }
#pragma warning disable CA1031 // a hold that could not be lifted is said, and the plane goes on: the next change routes again
            catch (Exception failure) { if (audit is not null) FathomLog.HoldLiftFailed(audit, failure, target); }
#pragma warning restore CA1031
        }

        private TimeSpan Remaining(DateTimeOffset until)
        {
            TimeSpan due = until - clock.GetUtcNow();
            return due < TimeSpan.Zero ? TimeSpan.Zero : due;
        }
    }

    private sealed class Reading(FathomDataPlane plane, (CancellationTokenSource Stop, Task Reading) entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (plane._reading) if (!plane._readers.Remove(entry)) return;    // the plane is stopping it itself
            entry.Stop.Cancel();
            _ = entry.Reading.ContinueWith(_ => entry.Stop.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>The stream cut into windows of <paramref name="width"/> by the samples' own clock; see <see cref="SnmpVariableSampleStreams.Windows"/>.</summary>
    /// <param name="width">How wide a window is.</param>
    public IAsyncEnumerable<SnmpVariableSampleBatch> Windows(TimeSpan width) => _monitor.Windows(width);

    /// <summary>What the polls beneath the plane know about themselves right now, folded (<see cref="FathomMonitor.Status"/>).</summary>
    public FathomPollStatus Status => _monitor.Status;

    /// <summary>Read the firehose. Every reader gets the whole stream from the moment it attaches.</summary>
    /// <param name="cancellationToken">Stops this reader; the poll is unaffected.</param>
    public IAsyncEnumerator<SnmpVariableSample> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => _monitor.GetAsyncEnumerator(cancellationToken);

    /// <inheritdoc cref="FathomMonitor.WithBuffer"/>
    public IAsyncEnumerable<SnmpVariableSample> WithBuffer(int capacity) => _monitor.WithBuffer(capacity);

    /// <inheritdoc cref="FathomMonitor.Buffered"/>
    internal IAsyncEnumerable<SnmpVariableSample> Buffered(int capacity, CancellationToken finishing) => _monitor.Buffered(capacity, finishing);

    private int _disposed;

    /// <summary>End the poll and complete every reader, the rules included. Once: the host stops the plane, then the container disposes it.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _following?.Dispose();
        (CancellationTokenSource Stop, Task Reading)[] rules;
        lock (_reading)
        {
            rules = [.. _readers];
            _readers.Clear();
        }

        try
        {
            foreach ((CancellationTokenSource stop, Task reading) in rules)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                await reading.ConfigureAwait(false);                                     // a reader ends quietly: Read caught its failure
                stop.Dispose();
            }
        }
        finally
        {
            await _monitor.DisposeAsync().ConfigureAwait(false);                         // the polls stop, whatever a reader did
        }
    }

}

/// <summary>
/// <b>A watch: a subscription to the plane.</b> Which samples (<see cref="Where"/>), the sinks they feed, and the rules
/// that log on them. A watch never causes a poll; what is polled is the tree's variables.
/// </summary>
/// <param name="Name">What the config calls it.</param>
/// <param name="Where">Which samples; every sample when <see langword="null"/>.</param>
/// <param name="Sinks">The sinks it feeds, by name.</param>
/// <param name="Rules">The rules on the samples it admits.</param>
public sealed record FathomWatch(string Name, Func<SnmpVariableSample, bool>? Where, IReadOnlyList<string> Sinks, IReadOnlyList<FathomLogRule> Rules)
{
    /// <summary>Whether this watch admits <paramref name="sample"/>. A predicate that throws on a value of the wrong kind does not.</summary>
    /// <param name="sample">The sample.</param>
    public bool Admits(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (Where is null) return true;
        try { return Where(sample); }
        catch (Exception failure) when (failure is InvalidOperationException or InvalidCastException or FormatException or OverflowException) { return false; }
    }
}
