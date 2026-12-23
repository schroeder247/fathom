// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A number a device reported, with its unit.</b> What a sample becomes once it is read as a quantity rather
/// than a wire value: an integer, a gauge, a counter, a tick count as seconds. The shape every analysis takes
/// in — a rate, a summary, a spike detector, ML.NET's <c>LoadFromEnumerable</c> — and the one they hand on.
/// </summary>
/// <param name="Object">What was measured.</param>
/// <param name="Value">The quantity.</param>
/// <param name="Unit">Its unit, from the module's UNITS clause when there is one (<c>bytes/s</c> after a rate).</param>
/// <param name="At">When it was read, by the clock of the node that polled.</param>
public sealed record FathomMeasurement(SnmpObjectReference Object, double Value, string? Unit, DateTimeOffset At)
{
    /// <summary>The target that produced it.</summary>
    public string? Target { get; init; }

    /// <summary>The scope it belongs to.</summary>
    public string? Scope { get; init; }

    /// <summary>The environment it belongs to.</summary>
    public string? Environment { get; init; }

    /// <summary>The series this belongs to: one device's one object, over time.</summary>
    public string Series => $"{Environment}/{Scope}/{Target}/{Object.Name}";

    /// <summary>
    /// <b>Whether this measurement's interval can be trusted</b> (RFC 2578 §7.1.6). A counter difference means
    /// something only across an interval with no discontinuity; <see langword="true"/> says the series was
    /// re-seeded during it — the counter went backwards — so the value covers an unknown span and a consumer
    /// should not alarm on it.
    /// </summary>
    /// <remarks>
    /// A consumer could not previously ask. The spike sink saw a fabricated rate and a real one as the same
    /// kind of number, which is why <b>E1</b> was a severity-1 defect rather than a tidiness one.
    /// </remarks>
    public bool Discontinuity { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"{Series} = {Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}{(Unit is null ? "" : " " + Unit)} @ {At:HH:mm:ss}";
}

/// <summary>One series over one window: how many, the least, the most, the mean, the last.</summary>
/// <param name="Series">The series.</param>
/// <param name="Object">What was measured.</param>
/// <param name="Start">When the window opened.</param>
/// <param name="Width">How wide it is.</param>
/// <param name="Count">How many measurements fell in it.</param>
/// <param name="Min">The least.</param>
/// <param name="Max">The most.</param>
/// <param name="Mean">The mean.</param>
/// <param name="Last">The last.</param>
/// <param name="Unit">Their unit.</param>
public sealed record FathomSeriesSummary(string Series, SnmpObjectReference Object, DateTimeOffset Start, TimeSpan Width, int Count, double Min, double Max, double Mean, double Last, string? Unit)
{
    /// <summary>The target that produced it.</summary>
    public string? Target { get; init; }

    /// <summary>The scope it belongs to.</summary>
    public string? Scope { get; init; }

    /// <summary>The environment it belongs to.</summary>
    public string? Environment { get; init; }

    /// <summary>When the window closed.</summary>
    public DateTimeOffset End => Start + Width;
}

/// <summary>
/// <b>What only the SDK can do to the stream, done once; the rest is LINQ.</b> The MIB says which value is
/// a counter and what its unit is, and the wire says when a counter wrapped — so a rate, a quantity with a
/// unit, and a per-window summary are the SDK's to provide. A window is cut by the sample's own clock, never
/// a timer, so a replay from the store summarises exactly as the live plane did. From here on the stream is
/// <see cref="IAsyncEnumerable{T}"/> and anything that reads one — async LINQ, Channels, TPL Dataflow, ML.NET
/// — takes it from here.
/// </summary>
public static class FathomAnalysis
{
    /// <summary>The samples that are quantities, as quantities: integers, gauges and counters as they are, a tick count as seconds. Text, addresses and OIDs are left out.</summary>
    /// <param name="samples">The stream.</param>
    public static IAsyncEnumerable<FathomMeasurement> Measurements(this IAsyncEnumerable<SnmpVariableSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return samples.Select(Measure).OfType<FathomMeasurement>();   // the quantities, a sample that is not one passed by
    }

    /// <summary>One sample as a quantity, or <see langword="null"/> when it is not one.</summary>
    /// <param name="sample">The sample.</param>
    public static FathomMeasurement? Measure(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        (double value, string? unit) = sample.Value.Type switch
        {
            SmiType.Integer => (sample.Value.AsInt64(), sample.Definition?.Units),
            SmiType.Gauge32 or SmiType.Counter32 => ((double)sample.Value.As<uint>(), sample.Definition?.Units),
            SmiType.Counter64 => ((double)sample.Value.As<ulong>(), sample.Definition?.Units),
            SmiType.TimeTicks => (sample.Value.As<TimeSpan>().TotalSeconds, "s"),
            _ => (double.NaN, null),
        };
        return double.IsNaN(value) ? null : new FathomMeasurement(sample.Object, value, unit, sample.At) { Target = sample.Target, Scope = sample.Scope, Environment = sample.Environment };
    }

    /// <summary>
    /// <b>Counters as rates.</b> A counter only means something as a difference over time (RFC 2578 §7.1.6), and
    /// the wire says when one wrapped: a Counter32 that went down went past 2³², a Counter64 past 2⁶⁴. Each
    /// series' first sample yields nothing; every later one yields the change per second since the sample
    /// before it, in the object's unit per second. Everything that is not a counter passes through as a
    /// measurement unchanged.
    /// </summary>
    /// <param name="samples">The stream.</param>
    public static IAsyncEnumerable<FathomMeasurement> Rates(this IAsyncEnumerable<SnmpVariableSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return RateAsync(samples);
    }

    /// <summary>
    /// The shortest interval a rate can honestly be computed over — one <c>TimeTicks</c>, SNMP's own clock
    /// resolution (RFC 2578 §7.1.8: hundredths of a second).
    /// </summary>
    /// <remarks>
    /// Two samples closer together than the protocol can distinguish do not describe an interval; they
    /// describe the sampler's clock. Dividing by that interval produces an arbitrarily large number — 100
    /// counts one tick apart is a billion per second — which is an artefact, not a measurement, and the spike
    /// sink cannot tell the difference. The floor is the protocol's resolution rather than a chosen number,
    /// so it is a fact about SNMP and not a tuning knob.
    /// </remarks>
    private static readonly TimeSpan MeasurableInterval = TimeSpan.FromMilliseconds(10);

    private static async IAsyncEnumerable<FathomMeasurement> RateAsync(IAsyncEnumerable<SnmpVariableSample> samples, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var previous = new Dictionary<string, (ulong Count, DateTimeOffset At, bool Broken)>(StringComparer.Ordinal);

        // WHEN EACH AGENT STARTED, which is what its clock actually tells you: sysUpTime is how long it has
        // been up, so `sample.At - uptime` is the moment it came up -- and an agent coming up discontinues
        // every counter it serves (RFC 2578 §7.1.6). That is precisely the "reported discontinuity" the rate
        // arithmetic below already knows how to use, for every counter in every MIB, taken from a sample the
        // stream already carries rather than from an extra read.
        //
        // It answers both halves of E1 with one number. A boot that falls INSIDE the interval means the agent
        // restarted during it and the decrease is a reset: no rate. A boot BEFORE the interval means nothing
        // restarted and a decrease can only be a wrap: an exact modular difference, which is the rate that
        // used to be thrown away.
        var bootedAt = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            string agent = $"{sample.Environment}/{sample.Scope}/{sample.Target}";

            if (sample.Object.Oid == SnmpNotifications.SysUpTime0 && sample.Value.Type is SmiType.TimeTicks)
            {
                // Recomputed from each reading rather than remembered once: an agent that restarts moves this
                // forward on its own, with no restart-detection to get wrong. A couple of seconds of jitter
                // between readings only matters for an interval of the same order, where it errs towards
                // silence -- the safe direction, and the one this whole entry exists to choose.
                bootedAt[agent] = sample.At - sample.Value.As<TimeSpan>();
            }

            if (sample.Value.Type is not (SmiType.Counter32 or SmiType.Counter64))
            {
                if (Measure(sample) is { } plain) yield return plain;
                continue;
            }

            // The agent's own answer, on the sample, where the arithmetic below already knows to look for it.
            // A device that reports its own discontinuity (ifCounterDiscontinuityTime) keeps saying so; this
            // only fills in the agent-wide one nothing else was producing.
            // The device's own answer wins where it gives one (ifCounterDiscontinuityTime); this fills in the
            // agent-wide one that nothing was producing.
            SnmpVariableSample counter = sample.DiscontinuityAt is null && bootedAt.TryGetValue(agent, out DateTimeOffset booted)
                ? sample with { DiscontinuityAt = booted }
                : sample;

            ulong count = Counted(counter.Value);
            string series = $"{counter.Environment}/{counter.Scope}/{counter.Target}/{counter.Object.Name}";
            bool seen = previous.TryGetValue(series, out (ulong Count, DateTimeOffset At, bool Broken) before);

            if (seen && PerSecond(before.Count, before.At, counter) is { } rate)
            {
                yield return new FathomMeasurement(counter.Object, rate, counter.Definition?.Units is { Length: > 0 } units ? $"{units}/s" : "1/s", counter.At)
                {
                    Target = counter.Target,
                    Scope = counter.Scope,
                    Environment = counter.Environment,
                    Discontinuity = before.Broken && count >= before.Count,
                };
            }

            // E2: the baseline only ever moves forward. It was assigned unconditionally, so a sample arriving
            // late -- a retransmit, a slow poll overtaken by the next -- rewound the series and the following
            // interval was measured from the wrong place.
            if (!seen || counter.At > before.At)
                previous[series] = (count, counter.At, Broken: seen && count < before.Count);
        }
    }

    /// <summary>How fast a counter went up between two readings of it, a second; <see langword="null"/> when they do not say.</summary>
    /// <param name="before">What it counted.</param>
    /// <param name="since">When.</param>
    /// <param name="counter">The later reading.</param>
    internal static double? PerSecond(ulong before, DateTimeOffset since, SnmpVariableSample counter)
    {
        if (counter.At - since < MeasurableInterval) return null;
        double seconds = (counter.At - since).TotalSeconds;
        ulong count = Counted(counter.Value);
        // The counter advanced, so the difference is the difference -- no case analysis, and exact for Counter64, which the
        // old `double` arithmetic was not above 2^53.
        if (count >= before) return (count - before) / seconds;

        // It went down. A wrap and a reset are indistinguishable on the wire -- both are "smaller than last time" -- so the
        // device is the only thing that can tell them apart, and it does so in ifCounterDiscontinuityTime (RFC 2863 §3.1.5)
        // or sysUpTime. When it reports a discontinuity that predates this interval, nothing restarted during the interval
        // and the decrease is a genuine wrap: the mod-2^n difference is then exact, and unchecked subtraction *is* that
        // difference. With no indicator, or one inside the interval, silence: the bytes moved are unknown -- the heuristic
        // this replaced reported 43 M/s for a reboot and the spike sink alarmed on it (E1).
        if (counter.DiscontinuityAt is not { } reported || reported > since) return null;
        return (counter.Value.Type is SmiType.Counter32 ? unchecked((uint)count - (uint)before) : unchecked(count - before)) / seconds;
    }

    /// <summary><paramref name="sample"/> with its <see cref="SnmpVariableSample.Rate"/> since <paramref name="before"/>, when both are readings of one counter.</summary>
    /// <param name="sample">The reading.</param>
    /// <param name="before">The one before it.</param>
    internal static SnmpVariableSample Rated(SnmpVariableSample sample, SnmpVariableSample before)
        => sample.Value.Type is SmiType.Counter32 or SmiType.Counter64 && before.Value.Type == sample.Value.Type && PerSecond(Counted(before.Value), before.At, sample) is { } rate
            ? sample with { Rate = rate } : sample;

    private static ulong Counted(SnmpValue value) => value.Type is SmiType.Counter32 ? value.As<uint>() : value.As<ulong>();

    /// <summary>
    /// <b>Each series summarised per window.</b> Windows are cut by the measurements' own clock — <c>[start,
    /// start + width)</c> aligned to the width — and a window's summaries are yielded once a measurement past
    /// its end arrives, so a late one within the width still lands in its own; what is open when the stream
    /// ends is yielded then.
    /// </summary>
    /// <param name="measurements">The stream.</param>
    /// <param name="width">How wide a window is.</param>
    public static IAsyncEnumerable<FathomSeriesSummary> Summaries(this IAsyncEnumerable<FathomMeasurement> measurements, TimeSpan width)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(width, TimeSpan.Zero);
        return SummariseAsync(measurements, width);
    }

    private static async IAsyncEnumerable<FathomSeriesSummary> SummariseAsync(IAsyncEnumerable<FathomMeasurement> measurements, TimeSpan width, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var open = new SortedDictionary<DateTimeOffset, Dictionary<string, Running>>();
        DateTimeOffset closed = DateTimeOffset.MinValue;
        await foreach (FathomMeasurement m in measurements.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            DateTimeOffset start = new(m.At.UtcTicks - m.At.UtcTicks % width.Ticks, TimeSpan.Zero);
            if (start < closed) continue;                                                    // later than its window by more than the width: its window is gone
            // Everything whose window closed before this measurement's window opened is done.
            while (open.Count > 0 && open.Keys.First() + width <= start)
            {
                DateTimeOffset done = open.Keys.First();
                foreach (Running running in open[done].Values) yield return running.Summary(done, width);
                open.Remove(done);
                closed = done + width;
            }

            if (!open.TryGetValue(start, out Dictionary<string, Running>? window)) open[start] = window = new Dictionary<string, Running>(StringComparer.Ordinal);
            if (!window.TryGetValue(m.Series, out Running? series)) window[m.Series] = series = new Running(m);
            series.Add(m);
        }

        foreach ((DateTimeOffset start, Dictionary<string, Running> window) in open)
            foreach (Running running in window.Values) yield return running.Summary(start, width);
    }

    /// <summary>The plane's windows, summarised per series — the same as <see cref="Summaries(IAsyncEnumerable{FathomMeasurement}, TimeSpan)"/> over <see cref="FathomDataPlane.Windows"/>.</summary>
    /// <param name="windows">The windows.</param>
    public static IAsyncEnumerable<FathomSeriesSummary> Summaries(this IAsyncEnumerable<SnmpVariableSampleBatch> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        return SummariseAsync(windows);
    }

    private static async IAsyncEnumerable<FathomSeriesSummary> SummariseAsync(IAsyncEnumerable<SnmpVariableSampleBatch> windows, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (SnmpVariableSampleBatch window in windows.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            var series = new Dictionary<string, Running>(StringComparer.Ordinal);
            foreach (SnmpVariableSample sample in window)
            {
                if (Measure(sample) is not { } m) continue;
                if (!series.TryGetValue(m.Series, out Running? running)) series[m.Series] = running = new Running(m);
                running.Add(m);
            }

            foreach (Running running in series.Values) yield return running.Summary(window.Start, window.Width);
        }
    }

    private sealed class Running(FathomMeasurement first)
    {
        private int _count;
        private double _min = double.PositiveInfinity, _max = double.NegativeInfinity, _sum, _last;

        public void Add(FathomMeasurement m)
        {
            _count++;
            if (m.Value < _min) _min = m.Value;
            if (m.Value > _max) _max = m.Value;
            _sum += m.Value;
            _last = m.Value;
        }

        public FathomSeriesSummary Summary(DateTimeOffset start, TimeSpan width)
            => new(first.Series, first.Object, start, width, _count, _min, _max, _sum / _count, _last, first.Unit) { Target = first.Target, Scope = first.Scope, Environment = first.Environment };
    }
}
