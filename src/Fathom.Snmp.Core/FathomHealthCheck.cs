// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The SDK's one health check</b>, registered by <c>AddFathom</c> under the name <c>fathom</c>: the configuration
/// binds and the tree is composed (unhealthy otherwise); the data plane, when the configuration watches, has polled
/// every target at least once (degraded until it has). The host's publisher runs it on its period, the
/// host's endpoint answers it — nothing here schedules or serves anything.
/// </summary>
public sealed class FathomHealthCheck(IOptionsMonitor<FathomConfiguration> options, FathomEnvironments root, IServiceProvider plane) : IHealthCheck
{
    /// <summary>The name the check is registered under.</summary>
    public const string Name = "fathom";

    /// <inheritdoc/>
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        FathomConfiguration configuration;
        try
        {
            configuration = options.CurrentValue;                                                // binds and validates; a bad configuration throws here
        }
        catch (OptionsValidationException invalid)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("the configuration is invalid", invalid));
        }

        var data = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["environments"] = string.Join(", ", root.Scopes.OfType<FathomEnvironment>().Select(environment => environment.Name)),
            ["targets"] = root.Targets.Count,
        };

        if (!FathomHostedConfiguration.Watches(configuration))
            return Task.FromResult(HealthCheckResult.Healthy("composed; nothing watched", data));

        FathomDataPlane watched = (FathomDataPlane)plane.GetService(typeof(FathomDataPlane))!;
        int answered = watched.Current.Select(sample => sample.Target).Distinct(StringComparer.Ordinal).Count();
        data["leaves"] = watched.Leaves;
        data["answered"] = answered;
        FathomPollStatus status = watched.Status;
        data["polls"] = status.Polls;
        data["answering"] = status.Answering;
        data["ticks"] = status.Ticks;
        data["failures"] = status.Failures;
        if (status.LastFailure is { } failure) data["lastFailure"] = failure;
        return Task.FromResult(answered >= root.Targets.Count
            ? HealthCheckResult.Healthy("every target has answered", data)
            : HealthCheckResult.Degraded($"{answered} of {root.Targets.Count} target(s) have answered", data: data));
    }
}
