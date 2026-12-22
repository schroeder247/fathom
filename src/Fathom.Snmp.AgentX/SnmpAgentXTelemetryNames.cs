// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Every name AgentX's telemetry uses</b>: its source and its meter, both <see cref="MeterName"/> — the package's
/// own, as every Fathom package's are, so an exporter's <c>Fathom.Snmp.*</c> hears them with the rest — and the spans,
/// instruments and tags on them, for a view, an alert or a dashboard to name rather than retype. The core's are
/// <see cref="FathomTelemetryNames"/>.
/// </summary>
public static class SnmpAgentXTelemetryNames
{
    /// <summary>The meter the master and the subagents measure on, and the source they trace on.</summary>
    public const string MeterName = "Fathom.Snmp.AgentX";

    /// <summary>Subagent sessions open on the master (an up-down counter).</summary>
    public const string Sessions = "fathom.agentx.sessions";

    /// <summary>Registrations in force on the master, every context (an up-down counter).</summary>
    public const string Registrations = "fathom.agentx.registrations";

    /// <summary>PDUs the master sent subagents for SNMP requests, by <see cref="TagPdu"/> (a counter).</summary>
    public const string Dispatched = "fathom.agentx.dispatched";

    /// <summary>How long a subagent took to answer a PDU, by <see cref="TagPdu"/>, failures included (a histogram, in seconds).</summary>
    public const string DispatchDuration = "fathom.agentx.dispatch.duration";

    /// <summary>PDUs a subagent did not answer in time, by <see cref="TagSubagent"/> (a counter).</summary>
    public const string Timeouts = "fathom.agentx.timeouts";

    /// <summary>Notifications subagents sent the master, by <see cref="TagSubagent"/> (a counter).</summary>
    public const string Notifications = "fathom.agentx.notifications";

    /// <summary>Sessions a subagent opened with its master — one, and one more for every reconnection — by <see cref="TagSubagent"/> (a counter).</summary>
    public const string Opened = "fathom.agentx.opened";

    /// <summary>A Get: a client span on the master, beneath the request that needed it, and a server span on the subagent, as the next six are.</summary>
    public const string SpanGet = "AgentX get";

    /// <summary>A GetNext.</summary>
    public const string SpanGetNext = "AgentX get_next";

    /// <summary>A GetBulk.</summary>
    public const string SpanGetBulk = "AgentX get_bulk";

    /// <summary>A TestSet: the first phase of a SET.</summary>
    public const string SpanTestSet = "AgentX test_set";

    /// <summary>A CommitSet: the values take effect.</summary>
    public const string SpanCommitSet = "AgentX commit_set";

    /// <summary>An UndoSet: a commit elsewhere failed, and this one is taken back.</summary>
    public const string SpanUndoSet = "AgentX undo_set";

    /// <summary>A CleanupSet, which gets no answer: the SET is over.</summary>
    public const string SpanCleanupSet = "AgentX cleanup_set";

    /// <summary>A Notify: a producer span on the subagent that sent it, and a consumer span on the master.</summary>
    public const string SpanNotify = "AgentX notify";

    /// <summary>The AgentX PDU, as its span is named: <c>get</c>, <c>get_next</c>, <c>get_bulk</c>, <c>test_set</c>….</summary>
    public const string TagPdu = "fathom.agentx.pdu";

    /// <summary>The subagent: its description on the master (<c>o.descr</c>), its name on the subagent side.</summary>
    public const string TagSubagent = "fathom.agentx.subagent";
}
