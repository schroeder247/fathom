// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace Fathom;

/// <summary>
/// What the tree traces, on the source <c>Fathom.Snmp.Environment</c>: a trace per poll tick, with every exchange it cost
/// beneath it, and a span each for identifying, exploring and composing the tree again.
/// </summary>
internal static class FathomEnvironmentTracing
{
    public static ActivitySource Source { get; } = FathomTelemetry.SourceOf<FathomEnvironmentMetrics>();
}
