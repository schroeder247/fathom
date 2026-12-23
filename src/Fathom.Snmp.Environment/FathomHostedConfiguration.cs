// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>What the config declares runs with the host: the tree's half.</b> Registered by <c>AddFathom</c>, after
/// the devices' half (<see cref="SnmpHostedConfiguration"/>) has resolved discovery and bound the agents and receivers:
/// when the host starts, the tree is composed, the data plane the <c>watches</c> section declares begins watching,
/// the sinks the watches name are fed and identification runs on its cadence — without anyone resolving them first.
/// When the host stops, the plane ends its polls gracefully, within the host's shutdown timeout. Polling is
/// autonomous: it begins with the host, never with the first consumer.
/// </summary>
internal sealed class FathomHostedConfiguration(
    IOptionsMonitor<FathomConfig> options,
    FathomEnvironments root,
    FathomEnvironmentMetrics metrics,
    IServiceProvider plane) : IHostedService, IAsyncDisposable
{
    private FathomDataPlane? _plane;
    private IDisposable? _following;
    private readonly Lock _identifyGate = new();
    private CancellationTokenSource? _identifying;
    private Task? _identification;
    private SnmpIdentifyOptions? _identified;
    private Feeding? _feeding;
    private readonly List<Task> _sinks = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FathomAlerting> _alerting = new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;
    private Task _ending = Task.CompletedTask;                                           // every feeding ended and not yet finished
    private readonly CancellationTokenSource _patience = new();                          // cancelled when the host will wait no longer
    // The sinks and their token change on the host's thread at start and stop and on a change callback's at a reload,
    // which may run at once: what is running is read and replaced under this, and awaited outside it.
    private readonly System.Threading.Lock _feedingGate = new();

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        FathomConfig configuration = options.CurrentValue;
        // A `watch` section written into a running config starts polling then, not when a consumer first
        // asks for the plane: the plane is autonomous, and this is the one place that knows the host is up.
        _following = options.OnChange(next => { if (_plane is null && Pulls(next)) _plane = plane.GetRequiredService<FathomDataPlane>(); });
        // Discovered targets were resolved by the devices' half, which started first, so a started host has them.
        _ = root;                                                                        // composed by being asked for
        root.Reconcile(configuration);                                                        // with what discovery found, if it was asked for first
        // The plane is the one thing resolved late: it refuses to exist for a config that watches nothing.
        if (Pulls(configuration)) _plane = plane.GetRequiredService<FathomDataPlane>();

        // The sinks the config's watches name are fed from the plane, from now; a changed config feeds them again.
        Feed(configuration, starting: true);
        _following = Chain(_following, options.OnChange(next => Feed(next, starting: false)));

        // Identification runs beside the host, not before it: a device slow to answer sysORTable must not
        // hold the host's start, and the tree it recomposes is the one already running. An Identify section written
        // into the running config starts it then; a changed one restarts it on its new cadence, a removed one stops it.
        Identify(configuration.Identify);
        _following = Chain(_following, options.OnChange(next => Identify(next.Identify)));
        return Task.CompletedTask;
    }

    // The identification the config asks for, now: the pass running for the same words is left running.
    private void Identify(SnmpIdentifyOptions? identify)
    {
        lock (_identifyGate)
        {
            if (identify?.Every == _identified?.Every && identify?.Hops == _identified?.Hops && (identify is null) == (_identified is null)) return;
            if (_identifying is { } before)
            {
                before.Cancel();                                                         // the pass before ends, and its source with it
                _ = (_identification ?? Task.CompletedTask).ContinueWith(_ => before.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                _identifying = null;
            }

            _identified = identify;
            if (identify is null) return;
            _identifying = new CancellationTokenSource();
            _identification = IdentifyAsync(identify, _identifying.Token);
        }
    }

    /// <summary>What a sink of a kind the host has not registered is refused with.</summary>
    /// <param name="name">The sink's name in the config.</param>
    /// <param name="kind">The kind it names.</param>
    /// <param name="registered">The kinds the host has.</param>
    internal static string Unregistered(string name, string kind, IReadOnlyCollection<string> registered)
        => $"Fathom:Sinks:{name}:Kind: '{kind}' is not a registered sink kind; the host registers {(registered.Count == 0 ? "none" : string.Join(", ", registered.Order(StringComparer.Ordinal)))} (AddFathomSink)";

    /// <summary>Every declared sink, made from its kind and fed the samples of the watches that name it, through its own <c>Where</c>; the ones fed before are stopped first.</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = FathomPredicates.TextRunsUnderAot)]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = FathomPredicates.GrammarIsKept)]
    private void Feed(FathomConfig configuration, bool starting)
    {
        ILogger log = (plane.GetService<ILoggerFactory>() ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance).CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, null));
        // Everything the config asks for is made before anything running is stopped: a changed config
        // that names a kind nobody registered, or a Where that does not parse, is refused whole -- at start
        // as the failure it is, later as a logged refusal that leaves the sinks fed as they were.
        List<(string Name, FathomSinkKind Kind, Func<CancellationToken, Task> Run, string Where)> made = [];
        var next = new Feeding();
        if (_plane is { } fed)
        {
            Dictionary<string, FathomSinkKind> kinds = plane.GetServices<FathomSinkKind>().GroupBy(k => k.Kind, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            try
            {
                IReadOnlyList<FathomWatch> watches = FathomEnvironmentComposition.Watches(configuration);
                FathomSecretReader secrets = plane.GetRequiredService<FathomSecretReader>().For(configuration);
                foreach ((string name, FathomSinkOptions sinkOptions) in configuration.Sinks)
                {
                    if (!kinds.TryGetValue(sinkOptions.Kind, out FathomSinkKind? kind)) throw new InvalidOperationException(Unregistered(name, sinkOptions.Kind, kinds.Keys));
                    // Fed by the watches that name it, and by nothing else: a sink no watch names receives nothing.
                    FathomWatch[] feeding = [.. watches.Where(watch => watch.Sinks.Contains(name, StringComparer.OrdinalIgnoreCase))];
                    if (feeding.Length == 0) continue;
                    IAsyncEnumerable<SnmpVariableSample> samples = fed.Buffered(sinkOptions.Buffer ?? FathomMonitor.Buffer, next.Finishing).Where(sample => feeding.Any(watch => watch.Admits(sample)));
                    samples = Admitted(samples, name, sinkOptions);
                    string from = $" from {string.Join(", ", feeding.Select(watch => watch.Name))}";
                    IFathomSink sink = kind.Create(plane, name, Opened(name, sinkOptions, secrets));
                    // Counted as it is handed over: the sink reads the stream, so what passed is what it took.
                    Func<CancellationToken, Task> run = token => sink.RunAsync(samples.Select(sample => { metrics.Handed(name); return sample; }), token);
                    if (sink is IFathomAlertSink alerted)
                    {
                        // One that takes alerts takes what the rules of its watches say, and not every sample. What has been
                        // raised is kept by the sink's name, so a changed config does not send it all again.
                        FathomLogRule[] rules = [.. feeding.SelectMany(watch => watch.Rules)];
                        if (rules.Length == 0) throw new InvalidOperationException($"Fathom:Sinks:{name}: a {kind.Kind} sink takes alerts, and no watch that feeds it ({string.Join(", ", feeding.Select(watch => watch.Name))}) has Rules to raise one");
                        IAsyncEnumerable<SnmpVariableSample> judged = Admitted(fed.Buffered(sinkOptions.Buffer ?? FathomMonitor.Buffer, next.Finishing), name, sinkOptions);
                        FathomAlerting alerting = _alerting.GetOrAdd(name, static _ => new FathomAlerting());
                        run = token =>
                        {
                            alerting.Follow(rules);
                            return alerted.RunAsync(alerting.JudgeAsync(judged, token).Select(alert => { metrics.Handed(name); return alert; }), token);
                        };
                    }

                    made.Add((name, kind, run, sinkOptions.Where is { Length: > 0 } ? $"{from} where {sinkOptions.Where}" : from));
                }
            }
            catch (InvalidOperationException refused) when (!starting)
            {
                FathomLog.SinksRefused(log, refused);
                next.Dispose();
                return;
            }
        }

        EndFeeding();                                                                           // a reload: the old sinks wind down beside the new
        if (made.Count == 0)
        {
            next.Dispose();
            return;
        }

        using System.Threading.Lock.Scope gate = _feedingGate.EnterScope();
        _feeding = next;
        CancellationToken token = next.Stopping;
        foreach ((string name, FathomSinkKind kind, Func<CancellationToken, Task> run, string where) in made)
        {
            FathomLog.SinkStarted(log, name, kind.Kind, where);
            _sinks.Add(Task.Run(async () =>
            {
                using FathomTelemetry.Detached _ = FathomTelemetry.Detach();                    // a sink outlives the reload that fed it
                try { await run(token).ConfigureAwait(false); }
                // Stopped only when this token says so: a sink's own deadline (an HttpClient timeout is a
                // TaskCanceledException) is that sink failing, and is said, not taken for a stop.
                catch (OperationCanceledException) when (token.IsCancellationRequested) { /* stopped */ }
#pragma warning disable CA1031 // a sink that fails is this sink's failure, said with its name; the plane and the other sinks continue
                catch (Exception failure)
                {
                    FathomLog.SinkFailed(log, failure, name, kind.Kind);
                    metrics.SinkFailed(name, failure);
                }
#pragma warning restore CA1031
            }, CancellationToken.None));
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = FathomPredicates.TextRunsUnderAot)]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = FathomPredicates.GrammarIsKept)]
    private static IAsyncEnumerable<SnmpVariableSample> Admitted(IAsyncEnumerable<SnmpVariableSample> samples, string name, FathomSinkOptions sink)
    {
        try { return sink.Where is { Length: > 0 } where ? samples.Where(where) : samples; }
        catch (ArgumentException refused) { throw new InvalidOperationException($"Fathom:Sinks:{name}:Where: {refused.Message}", refused); }
    }

    // The sink's options with the settings that refer to a secret read, for the sink alone; the config keeps the reference.
    private static FathomSinkOptions Opened(string name, FathomSinkOptions said, FathomSecretReader secrets)
    {
        var opened = new FathomSinkOptions { Kind = said.Kind, Where = said.Where, Buffer = said.Buffer };
        foreach ((string setting, string value) in said.Settings) opened.Settings[setting] = secrets.Read(value, $"Fathom:Sinks:{name}:Settings:{setting}")?.Reveal() ?? value;
        return opened;
    }

    // How the sinks fed together are ended: finishing ends their streams once what is waiting has been read, stopping
    // cancels them where they are.
    private sealed class Feeding : IDisposable
    {
        private readonly CancellationTokenSource _finishing = new();
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken Finishing => _finishing.Token;

        public CancellationToken Stopping => _stopping.Token;

        public Task FinishAsync() => _finishing.CancelAsync();

        public Task StopAsync() => _stopping.CancelAsync();

        public void Dispose()
        {
            _finishing.Dispose();
            _stopping.Dispose();
        }
    }

    // Ends the sinks' streams: what was already polled is still theirs to write -- the samples waiting in a sink's buffer
    // and the store's last batch, the minute of history it promises to keep -- and StopAsync awaits it, before the host
    // disposes the container under them. After a reload the old sinks finish beside the new ones, and a stop waits for
    // those too. A sink still going when the host's patience runs out is cancelled, and flushes as it does then. Each sink
    // catches its own cancellation and failure, so an ending never faults.
    private void EndFeeding()
    {
        lock (_feedingGate)
        {
            if (_feeding is null) return;
            _ending = Task.WhenAll(_ending, EndAsync(_feeding, [.. _sinks]));
            _sinks.Clear();
            _feeding = null;                                                             // a reload that starts new sinks right after never sees the old source
        }

        async Task EndAsync(Feeding feeding, Task[] sinks)
        {
            CancellationToken patience = _patience.Token;                                // read before the first await: a disposed source has none to give
            Task ended = Task.WhenAll(sinks);
            await feeding.FinishAsync().ConfigureAwait(false);
            try { await ended.WaitAsync(patience).ConfigureAwait(false); }
            catch (OperationCanceledException) { await feeding.StopAsync().ConfigureAwait(false); }
            await ended.ConfigureAwait(false);
            feeding.Dispose();                                                           // never while a sink may still be reading its tokens
        }
    }

    private static Both Chain(IDisposable? first, IDisposable? second) => new(first, second);

    private sealed class Both(IDisposable? first, IDisposable? second) : IDisposable
    {
        public void Dispose()
        {
            first?.Dispose();
            second?.Dispose();
        }
    }

    private async Task IdentifyAsync(SnmpIdentifyOptions identify, CancellationToken stopping)
    {
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();                            // each pass is a trace of its own, not the host's start's
        TimeProvider clock = plane.GetService<TimeProvider>() ?? TimeProvider.System;
        ILogger log = (plane.GetService<ILoggerFactory>() ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance).CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, null));
        try
        {
            // Once now, then on the cadence: a PeriodicTimer, the core's one shape for a cadence (CONVENTIONS §3), so a
            // slow pass delays the next tick rather than pushing every later one back by its own length.
            using PeriodicTimer? cadence = identify.Every is { } every ? new PeriodicTimer(every, clock) : null;
            do
            {
                // One pass that fails is that pass, said (1036); the next runs on the cadence. It used to end the
                // cadence for good, and the failure surfaced only when the host stopped.
                try
                {
                    if (FathomEnvironments.NeighborSources(options.CurrentValue).Any()) await root.ExploreAsync(identify.Hops, stopping).ConfigureAwait(false);
                    else await root.IdentifyAsync(stopping).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // a pass that fails is said and the cadence goes on; the host is not the pass's to end
                catch (Exception failure) when (failure is not OperationCanceledException || !stopping.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    FathomLog.IdentifyPassFailed(log, failure);
                }
            }
            while (cadence is not null && await cadence.WaitForNextTickAsync(stopping).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // the host stopped
        }
    }

    /// <summary>Whether the config polls anything at all: one variable naming one object is a plane.</summary>
    internal static bool Pulls(FathomConfig configuration) => FathomSettlement.Pulls(configuration);

    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _following?.Dispose();
        _following = null;
        // The sinks finish what they hold within the host's shutdown budget, as BackgroundService waits for its work.
        EndFeeding();
        try { await _ending.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { await _patience.CancelAsync().ConfigureAwait(false); }          // the host's patience ran out first; it says so itself
        if (_identifying is { } identifying)
        {
            await identifying.CancelAsync().ConfigureAwait(false);
            if (_identification is { } identification) await identification.ConfigureAwait(false);
            identifying.Dispose();
            _identifying = null;
            _identification = null;
        }

        if (_plane is { } plane) await plane.DisposeAsync().ConfigureAwait(false);
        _plane = null;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _following?.Dispose();
        _following = null;
        EndFeeding();
        await _patience.CancelAsync().ConfigureAwait(false);                             // disposed without being stopped: nothing is waited for
        _patience.Dispose();
        if (_identifying is not null) await _identifying.CancelAsync().ConfigureAwait(false);
        _identifying?.Dispose();
        _identifying = null;
        if (_plane is not null) await _plane.DisposeAsync().ConfigureAwait(false);
        _plane = null;
    }
}
