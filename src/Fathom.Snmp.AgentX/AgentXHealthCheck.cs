// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fathom;

/// <summary>
/// <b>Whether AgentX is doing what <c>Fathom:AgentX</c> declares</b>, for a readiness probe: the master listening, and every
/// subagent holding a session with its master with every subtree it names registered. A subagent that cannot reach its
/// master keeps trying — the start does not wait for it — so this is where an orchestrator sees it.
/// </summary>
/// <remarks>
/// A master that is not listening is <c>Unhealthy</c>: subagents cannot reach the agent at all. A subagent without a session,
/// or with a subtree the master refused, is <c>Degraded</c>: the agent answers, and part of the tree it should is missing.
/// Registered by <c>AddSnmpAgentX</c> as <see cref="Name"/>, beside the core's <c>fathom</c> check.
/// </remarks>
internal sealed class AgentXHealthCheck(AgentXRuntime runtime) : IHealthCheck
{
    /// <summary>The check's name in the host's health report.</summary>
    public const string Name = "fathom-agentx";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        var problems = new List<string>();

        if (runtime.Master is { } master)
        {
            data["master.endpoints"] = string.Join(", ", master.Endpoints.Select(AgentXEndpoint.Describe));
            data["master.sessions"] = master.Sessions.Count;
            data["master.registrations"] = master.Registrations.Count;
            if (master.Endpoints.Count == 0)
                return Task.FromResult(HealthCheckResult.Unhealthy("the AgentX master is not listening", data: data));
        }

        foreach ((string name, SnmpAgentXSubagent subagent) in runtime.Subagents)
        {
            data[$"subagent.{name}.session"] = subagent.SessionId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";
            data[$"subagent.{name}.registered"] = subagent.Registered.Count;
            if (subagent.SessionId is null)
                problems.Add($"subagent '{name}' has no session with its master at {subagent.MasterAddress}");
            else if (subagent.Registered.Count < subagent.Subtrees.Count)
                problems.Add($"subagent '{name}': the master registered {subagent.Registered.Count} of {subagent.Subtrees.Count} subtree(s)");
        }

        if (problems.Count > 0) return Task.FromResult(HealthCheckResult.Degraded(string.Join("; ", problems), data: data));
        return Task.FromResult(runtime.Master is null && runtime.Subagents.Count == 0
            ? HealthCheckResult.Healthy("nothing declared", data)
            : HealthCheckResult.Healthy("the master is listening and every subagent is registered", data));
    }
}
