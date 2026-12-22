// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Diagnostics.Buffering;

namespace Fathom;

/// <summary>
/// <b>What the tree measures.</b> One <see cref="Meter"/>, <c>Fathom.Snmp.Environment</c>: how long polls and
/// recompositions take, failures among them; what the sinks were handed; and, read at collection over what stands, the
/// targets the tree holds and the data plane's readers and losses. From the host's <see cref="IMeterFactory"/> when there
/// is one, so a test's collector and an application's exporter each see only their own container's numbers; on the
/// package's own meter otherwise, so a tree built in code reports too.
/// </summary>
/// <remarks>
/// A poll's duration does not name its device unless <see cref="PerDevice"/> says so. A series per device is what an
/// estate of ten thousand cannot afford, and OpenTelemetry's SDK folds a metric's series past its limit (2,000 by
/// default) into one. Which device it was is on the poll's span, its log event, and <c>FathomContext.Status</c>, always.
/// </remarks>
public sealed class FathomEnvironmentMetrics
{
    /// <summary>The meter's name.</summary>
    public const string MeterName = "Fathom.Snmp.Environment";

    private static readonly Meter Shared = new(FathomTelemetry.MeterOf<FathomEnvironmentMetrics>());

    private readonly Meter _meter;
    private readonly Histogram<double> _polls;
    private readonly Histogram<double> _reconciles;
    private readonly Counter<long> _samples;
    private readonly Counter<long> _failures;
    private readonly GlobalLogBuffer? _buffer;
    private int _targets, _readers, _dropped;

    /// <summary>The instruments, on a meter from the host's factory or on the package's own.</summary>
    /// <param name="meters">The host's factory; the package's own meter when <see langword="null"/>.</param>
    /// <param name="buffer">The host's log buffer, when it has one: a failed poll flushes it, so the wire trace that led there is emitted.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a meter from IMeterFactory is the factory's to dispose, with the container -- the documented contract of the factory")]
    public FathomEnvironmentMetrics(IMeterFactory? meters = null, GlobalLogBuffer? buffer = null)
    {
        _buffer = buffer;
        _meter = meters?.Create(FathomTelemetry.MeterOf<FathomEnvironmentMetrics>()) ?? Shared;
        _polls = _meter.CreateHistogram(FathomTelemetryNames.PollDuration, unit: "s", description: "How long a poll tick's read took.", advice: FathomTelemetry.Seconds);
        _reconciles = _meter.CreateHistogram(FathomTelemetryNames.ReconcileDuration, unit: "s", description: "How long composing the tree again took.", advice: FathomTelemetry.Seconds);
        _samples = _meter.CreateCounter<long>(FathomTelemetryNames.SinkSamples, unit: "{sample}", description: "Samples handed to a sink, by sink.");
        _failures = _meter.CreateCounter<long>(FathomTelemetryNames.SinkFailures, unit: "{failure}", description: "Sinks that ended in failure, by sink and error type.");
    }

    /// <summary>
    /// Whether a poll's duration names the node that polled (<see cref="FathomTelemetryNames.TagNode"/>): the
    /// configuration's <c>Telemetry:PerDevice</c>, followed live by the tree composed from it. Off by default.
    /// </summary>
    public bool PerDevice { get; set; }

    /// <summary>A poll's tick was taken, and answered or failed.</summary>
    /// <param name="node">Which node polled.</param>
    /// <param name="took">How long its read took.</param>
    /// <param name="failure">What went wrong; <see langword="null"/> when it answered.</param>
    public void Polled(string node, TimeSpan took, Exception? failure = null)
    {
        var tags = new TagList();
        if (PerDevice) tags.Add(FathomTelemetryNames.TagNode, node);
        if (failure is not null) tags.Add(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure));
        _polls.Record(took.TotalSeconds, tags);
        // What the buffer held -- the wire at Trace, say -- is exactly what a failure makes worth reading.
        if (failure is not null) _buffer?.Flush();
    }

    /// <summary>The tree was composed again, or refused to be.</summary>
    internal void Reconciled(TimeSpan took, Exception? failure = null)
    {
        var tags = new TagList();
        if (failure is not null) tags.Add(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure));
        _reconciles.Record(took.TotalSeconds, tags);
    }

    /// <summary>A sink was handed a sample.</summary>
    internal void Handed(string sink) => _samples.Add(1, new KeyValuePair<string, object?>(FathomTelemetryNames.TagSink, sink));

    /// <summary>A sink ended in failure.</summary>
    internal void SinkFailed(string sink, Exception failure)
        => _failures.Add(1, new KeyValuePair<string, object?>(FathomTelemetryNames.TagSink, sink), new KeyValuePair<string, object?>(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure)));

    /// <summary>
    /// The tree's targets, read when an exporter collects: an up-down counter over what the environment holds right
    /// now, so a discovered target arriving or a configuration losing one changes the number with nothing counting.
    /// Once per instance; a later call is ignored.
    /// </summary>
    /// <param name="count">How many targets the environment holds.</param>
    public void Targets(Func<int> count)
    {
        ArgumentNullException.ThrowIfNull(count);
        if (Interlocked.Exchange(ref _targets, 1) == 0)
            _meter.CreateObservableUpDownCounter(FathomTelemetryNames.Targets, count, unit: "{target}", description: "Targets the environment holds right now.");
    }

    /// <summary>The plane's readers, read when an exporter collects. Once per instance.</summary>
    /// <param name="count">How many readers are attached to the plane.</param>
    public void Readers(Func<int> count)
    {
        ArgumentNullException.ThrowIfNull(count);
        if (Interlocked.Exchange(ref _readers, 1) == 0)
            _meter.CreateObservableUpDownCounter(FathomTelemetryNames.PlaneReaders, count, unit: "{reader}", description: "Readers attached to the data plane right now.");
    }

    /// <summary>
    /// What the plane's readers dropped because they fell behind, read when an exporter collects: an observable
    /// counter over the plane's own count, so nothing mirrors it. Once per instance.
    /// </summary>
    /// <param name="count">How many samples they have dropped.</param>
    public void Dropped(Func<long> count)
    {
        ArgumentNullException.ThrowIfNull(count);
        if (Interlocked.Exchange(ref _dropped, 1) == 0)
            _meter.CreateObservableCounter(FathomTelemetryNames.PlaneDropped, count, unit: "{sample}", description: "Samples the data plane's readers dropped because they fell behind, the oldest first.");
    }
}
