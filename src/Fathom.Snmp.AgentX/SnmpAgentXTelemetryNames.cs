// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Every name AgentX's telemetry uses</b>: its meter, <see cref="MeterName"/> — the library's own, as OpenTelemetry
/// names a meter, so an exporter takes it with <c>AddMeter(SnmpAgentXTelemetryNames.MeterName)</c> beside Fathom's — and
/// the instruments and tags on it, for a view, an alert or a dashboard to name rather than retype. The core's are
/// <see cref="FathomTelemetryNames"/>.
/// </summary>
public static class SnmpAgentXTelemetryNames
{
    /// <summary>The meter the master and the subagents measure on, from the host's <c>IMeterFactory</c>.</summary>
    public const string MeterName = "Fathom.Snmp.AgentX";

    /// <summary>Subagent sessions open on the master (a gauge).</summary>
    public const string Sessions = "fathom.agentx.sessions";

    /// <summary>Registrations in force on the master, every context (a gauge).</summary>
    public const string Registrations = "fathom.agentx.registrations";

    /// <summary>PDUs the master sent subagents for SNMP requests, by <see cref="TagPdu"/> (a counter).</summary>
    public const string Dispatched = "fathom.agentx.dispatched";

    /// <summary>PDUs a subagent did not answer in time, by <see cref="TagSubagent"/> (a counter).</summary>
    public const string Timeouts = "fathom.agentx.timeouts";

    /// <summary>Notifications subagents sent the master, by <see cref="TagSubagent"/> (a counter).</summary>
    public const string Notifications = "fathom.agentx.notifications";

    /// <summary>Sessions a subagent opened with its master — one, and one more for every reconnection — by <see cref="TagSubagent"/> (a counter).</summary>
    public const string Opened = "fathom.agentx.opened";

    /// <summary>The AgentX PDU type: <c>Get</c>, <c>GetNext</c>, <c>GetBulk</c>, <c>TestSet</c>….</summary>
    public const string TagPdu = "fathom.agentx.pdu";

    /// <summary>The subagent: its description on the master (<c>o.descr</c>), its name on the subagent side.</summary>
    public const string TagSubagent = "fathom.agentx.subagent";
}
