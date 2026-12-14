// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>AgentX's words on the configuration object, as a file says them.</summary>
public static class SnmpAgentXConfigurationExtensions
{
    /// <summary>
    /// <b>The AgentX master and subagents: <c>Fathom:AgentX</c>, written on the configuration</b> over what it already
    /// says, so a file read into the object and a chain that adds to it are one configuration, and every exit carries it: a
    /// context made from the object hands it to <c>AddSnmpAgentX</c>, and an export writes it. Each key is written as it
    /// differs from AgentX's defaults, so the configuration says only what was set.
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="configure">AgentX's words, over what the configuration said.</param>
    /// <returns>The configuration, so a sibling follows.</returns>
    /// <example><code>new FathomConfiguration().WithAgentX(agentx => agentx.Master = new() { Agent = "main" })</code></example>
    public static FathomConfiguration WithAgentX(this FathomConfiguration configuration, Action<SnmpAgentXOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(configure);
        var agentx = new SnmpAgentXOptions();
        configuration.GetSection("AgentX", typeof(SnmpAgentXOptions)).Bind(agentx, binder => binder.ErrorOnUnknownConfiguration = true);
        configure(agentx);
        return configuration.WithSection(agentx, SnmpAgentXJson.Default.SnmpAgentXOptions);
    }
}

/// <summary>AgentX's options as the configuration writes them: nothing null.</summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SnmpAgentXOptions))]
internal sealed partial class SnmpAgentXJson : JsonSerializerContext;
