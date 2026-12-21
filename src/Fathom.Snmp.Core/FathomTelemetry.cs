// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Fathom;

/// <summary>
/// <b>What every package's telemetry shares</b>: a source and a meter named and versioned by the assembly that owns
/// them, a duration's buckets, a span that failed, and work that belongs to no caller. The instruments and the spans
/// themselves are each package's own.
/// </summary>
internal static class FathomTelemetry
{
    /// <summary>
    /// Buckets for what an SNMP operation takes, in seconds: a LAN answer in milliseconds, a WAN one in tens to
    /// hundreds, a timeout and its retries in seconds. The framework's default boundaries are for milliseconds, and
    /// would put every duration here into the first bucket or two.
    /// </summary>
    public static InstrumentAdvice<double> Seconds { get; } = new() { HistogramBucketBoundaries = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30] };

    /// <summary>The source of the assembly <typeparamref name="T"/> is in, named after it.</summary>
    public static ActivitySource SourceOf<T>() => new(NameOf(typeof(T).Assembly), VersionOf(typeof(T).Assembly));

    /// <summary>
    /// What a meter of the assembly <typeparamref name="T"/> is in is made with. Versioned, so a collector that sees two
    /// releases' instruments in one fleet can tell them apart.
    /// </summary>
    public static MeterOptions MeterOf<T>() => new(NameOf(typeof(T).Assembly)) { Version = VersionOf(typeof(T).Assembly) };

    private static string NameOf(Assembly assembly) => assembly.GetName().Name!;

    private static string? VersionOf(Assembly assembly) => assembly.GetName().Version?.ToString();

    /// <summary>The span's operation failed: the error's type, as the metric beside it is tagged, and why.</summary>
    /// <param name="activity">The span; nothing when nobody listens.</param>
    /// <param name="failure">What went wrong.</param>
    public static void Fail(this Activity? activity, Exception failure)
        => activity?.SetTag(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure)).SetStatus(ActivityStatusCode.Error, failure.Message);

    /// <summary>
    /// Leaves the ambient span until disposed: what a loop, a timer or a change callback does before it works. Each is
    /// started by whoever happened to be running -- a request that added a target, the host's own start -- and carries
    /// that caller's span with it, so without this its work would join a trace that ended long ago, for good.
    /// </summary>
    public static Detached Detach()
    {
        var detached = new Detached(Activity.Current);
        Activity.Current = null;
        return detached;
    }

    /// <summary>The ambient span that was left, put back when disposed.</summary>
    internal readonly struct Detached(Activity? ambient) : IDisposable
    {
        public void Dispose() => Activity.Current = ambient;
    }
}
