// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Every name the SDK's telemetry uses</b>, so a view, an alert or a dashboard written in code names them rather
/// than retyping them: the instruments of the meter <see cref="FathomMetrics.MeterName"/>, the spans of the source
/// <see cref="FathomTracing.SourceName"/>, and the tags on both. A conformance test holds what the meter creates to
/// these.
/// </summary>
/// <remarks>
/// A tag is the same name on a metric and a span: <see cref="TagNode"/> is <c>fathom.node</c> on a poll's counters and
/// on its span alike. Fathom's own tags carry its namespace, as OpenTelemetry's naming guidance asks of a library's
/// attributes, so a backend that also holds another library's <c>target</c> keeps them apart; the semantic conventions'
/// own (<see cref="TagErrorType"/>, <see cref="TagServerAddress"/>, <see cref="TagServerPort"/>) are theirs.
/// </remarks>
public static class FathomTelemetryNames
{
    /// <summary>PDUs sent to a target, by target and operation (a counter).</summary>
    public const string Reads = "fathom.reads";

    /// <summary>Poll ticks taken, by node (a counter).</summary>
    public const string PollTicks = "fathom.poll.ticks";

    /// <summary>Poll ticks that failed, by node and error type (a counter).</summary>
    public const string PollFailed = "fathom.poll.failed";

    /// <summary>How long a poll tick's read took, by node, in seconds (a histogram).</summary>
    public const string PollDuration = "fathom.poll.duration";

    /// <summary>Datagrams sent again because a target did not answer, by target (a counter).</summary>
    public const string ExchangeRetransmits = "fathom.exchange.retransmits";

    /// <summary>Exchanges outstanding on the substrate (a gauge).</summary>
    public const string ExchangePending = "fathom.exchange.pending";

    /// <summary>UDP datagrams the host received and could not deliver (a gauge).</summary>
    public const string HostUdpUndelivered = "fathom.host.udp.undelivered";

    /// <summary>The usmStats counters (RFC 3414 §5), by agent and counter.</summary>
    public const string UsmStats = "fathom.usm.stats";

    /// <summary>snmpEngineBoots as an engine last persisted it, by agent.</summary>
    public const string UsmEngineBoots = "fathom.usm.engine_boots";

    /// <summary>Readers attached to the data plane (a gauge).</summary>
    public const string PlaneReaders = "fathom.plane.readers";

    /// <summary>Samples the data plane's readers dropped because they fell behind (a counter).</summary>
    public const string PlaneDropped = "fathom.plane.dropped";

    /// <summary>Targets the environment holds (a gauge).</summary>
    public const string Targets = "fathom.targets";

    /// <summary>A poll tick's span.</summary>
    public const string SpanPoll = "snmp.poll";

    /// <summary>One datagram's exchange, beneath its tick (a client span).</summary>
    public const string SpanExchange = "snmp.exchange";

    /// <summary>The node that polled.</summary>
    public const string TagNode = "fathom.node";

    /// <summary>The tick's number, on its span.</summary>
    public const string TagTick = "fathom.tick";

    /// <summary>The target a PDU went to.</summary>
    public const string TagTarget = "fathom.target";

    /// <summary>The PDU's operation (<c>GetRequest</c>, <c>GetBulkRequest</c>…).</summary>
    public const string TagOperation = "fathom.operation";

    /// <summary>The agent a usmStats counter or an engine's boots belong to.</summary>
    public const string TagAgent = "fathom.agent";

    /// <summary>Which usmStats counter (RFC 3414 §5): <c>usmStatsWrongDigests</c>….</summary>
    public const string TagUsmCounter = "fathom.usm.counter";

    /// <summary>The request id an exchange carried, on its span.</summary>
    public const string TagRequestId = "snmp.request_id";

    /// <summary>The failure's type (the semantic conventions' <c>error.type</c>).</summary>
    public const string TagErrorType = "error.type";

    /// <summary>The agent's address (the semantic conventions' <c>server.address</c>).</summary>
    public const string TagServerAddress = "server.address";

    /// <summary>The agent's port (the semantic conventions' <c>server.port</c>).</summary>
    public const string TagServerPort = "server.port";
}
