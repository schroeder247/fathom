// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace Fathom;

/// <summary>
/// <b>What the SDK traces.</b> One <see cref="ActivitySource"/>, <c>Fathom.Snmp.Core</c>: a span per poll tick
/// (<c>snmp.poll</c>, tagged with the node and the tick) and a span per exchange beneath it
/// (<c>snmp.exchange</c>, a client span tagged with the target and the request id), so a trace of one tick
/// shows every datagram it cost, retransmits included. Nothing is recorded until a listener asks — an
/// exporter's <c>AddSource("Fathom.Snmp.Core")</c>, a test's <see cref="ActivityListener"/> — which is the
/// contract of the source: silence is free.
/// </summary>
public static class FathomTracing
{
    /// <summary>The source's name — what an exporter subscribes to.</summary>
    public const string SourceName = "Fathom.Snmp.Core";

    /// <summary>The source.</summary>
    public static ActivitySource Source { get; } = new(SourceName, typeof(FathomTracing).Assembly.GetName().Version?.ToString());
}
