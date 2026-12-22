// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Fathom;

/// <summary>
/// What the hosting layer traces and measures, on a source and a meter both named <c>Fathom.Snmp.Hosting</c>: a name
/// discovery resolved, a changed configuration taken or refused. The meter is the host's factory's when there is one, so
/// a test's collector sees its own container, and the package's own otherwise.
/// </summary>
internal static class FathomHostingTelemetry
{
    private static readonly Meter Shared = new(FathomTelemetry.MeterOf<FathomConfiguration>());

    public static ActivitySource Source { get; } = FathomTelemetry.SourceOf<FathomConfiguration>();

    // A configuration's layer is built before any container is, so it has no factory to ask.
    public static Histogram<double> ReloadDuration { get; } = Shared.CreateHistogram(
        FathomTelemetryNames.ConfigurationReloadDuration, unit: "s", description: "How long taking a changed configuration took, everything following it included.", advice: FathomTelemetry.Seconds);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "a meter from IMeterFactory is the factory's to dispose, with the container -- the documented contract of the factory")]
    public static Histogram<double> DiscoveryDuration(IMeterFactory? meters)
        => (meters?.Create(FathomTelemetry.MeterOf<FathomConfiguration>()) ?? Shared).CreateHistogram(
            FathomTelemetryNames.DiscoveryDuration, unit: "s", description: "How long resolving a discovered name took.", advice: FathomTelemetry.Seconds);
}
