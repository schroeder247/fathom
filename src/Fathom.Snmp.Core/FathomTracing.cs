// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace Fathom;

/// <summary>
/// <b>What the core traces.</b> One <see cref="ActivitySource"/>, <c>Fathom.Snmp.Core</c>: a client span per operation
/// (<c>SNMP get</c>, <c>SNMP walk</c>…, tagged with the target), beneath the poll that asked for it when one did, and
/// a span per MIB import. Nothing is recorded until a listener asks — an exporter's <c>AddSource("Fathom.Snmp.*")</c>,
/// a test's <see cref="ActivityListener"/> — which is the contract of the source: silence is free.
/// </summary>
/// <remarks>Each package that does work of its own has a source of its own, named after it; <see cref="FathomTelemetryNames.All"/> is all of them.</remarks>
public static class FathomTracing
{
    /// <summary>The source's name — what an exporter subscribes to.</summary>
    public const string SourceName = "Fathom.Snmp.Core";

    /// <summary>
    /// The source of the session spans (<see cref="FathomTelemetryNames.SpanSessionSetup"/>), apart from the rest and asked
    /// for by name: what a session's span says may still change, as .NET's own <c>Experimental.System.Net.*</c> may.
    /// </summary>
    public const string SessionsSourceName = "Experimental.Fathom.Snmp.Core";

    /// <summary>The sessions' source.</summary>
    internal static ActivitySource Sessions { get; } = new(SessionsSourceName, typeof(FathomTracing).Assembly.GetName().Version?.ToString());

    /// <summary>The source.</summary>
    public static ActivitySource Source { get; } = FathomTelemetry.SourceOf<FathomMetrics>();
}
