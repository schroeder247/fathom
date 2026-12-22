// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The SDK's one health check</b>, registered by <c>AddFathom</c> under the name <c>fathom</c>: the configuration
/// binds and the tree is composed (unhealthy otherwise); the data plane, when the configuration watches, has polled
/// every target at least once (degraded until it has); every secret store answered when it was last read (degraded
/// while one did not, what it gave before being in use). The host's publisher runs it on its period, the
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

        // A change that did not validate is not in force: the last good configuration is, and everything runs on it.
        if (plane.GetService<IOptionsFactory<FathomConfiguration>>() is FathomOptionsFactory { Refused: { } refused })
            return Task.FromResult(HealthCheckResult.Degraded("the configuration's latest change is invalid and was not taken; the last good configuration is in force", refused));

        var data = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["environments"] = string.Join(", ", root.Scopes.OfType<FathomEnvironment>().Select(environment => environment.Name)),
            ["targets"] = root.Targets.Count,
        };

        // A secret that can no longer be read is in use as it was last read: everything works until the device's changes.
        (string Name, string Reason)[] stale = [.. plane.GetService<FathomSecretStores>()?.Stale ?? []];
        foreach ((string store, string reason) in stale) data[$"secrets:{store}"] = reason;
        string? secrets = stale.Length == 0 ? null : $"secrets could not be read again from {string.Join(", ", stale.Select(one => one.Name))}; those read before are in use";

        if (!FathomHostedConfiguration.Pulls(configuration) && secrets is not null) return Task.FromResult(HealthCheckResult.Degraded(secrets, data: data));
        if (!FathomHostedConfiguration.Pulls(configuration))
            return Task.FromResult(HealthCheckResult.Healthy("composed; nothing polled", data));

        FathomDataPlane watched = (FathomDataPlane)plane.GetService(typeof(FathomDataPlane))!;
        int answered = watched.Current.Select(static sample => (sample.Environment, sample.Scope, sample.Target)).Distinct().Count();
        data["leaves"] = watched.Leaves;
        data["answered"] = answered;
        FathomPollStatus status = watched.Status;
        data["polls"] = status.Polls;
        data["answering"] = status.Answering;
        data["ticks"] = status.Ticks;
        data["failures"] = status.Failures;
        if (status.LastFailure is { } failure) data["lastFailure"] = failure;
        string polled = answered >= root.Targets.Count ? "every target has answered" : $"{answered} of {root.Targets.Count} target(s) have answered";
        return Task.FromResult(answered >= root.Targets.Count && secrets is null
            ? HealthCheckResult.Healthy(polled, data)
            : HealthCheckResult.Degraded(secrets is null ? polled : $"{polled}; {secrets}", data: data));
    }
}

/// <summary>
/// <b>The check, where the host wants it:</b> <c>services.AddHealthChecks().AddFathom(tags: ["ready"])</c> registers
/// <see cref="FathomHealthCheck"/> under the name, failure status, tags and timeout the host's endpoints filter on, in
/// place of the one <c>AddFathom</c> registers by itself — the shape every <see cref="IHealthChecksBuilder"/> extension
/// has, as the framework's own <c>AddCheck</c> does.
/// </summary>
public static class FathomHealthChecksBuilderExtensions
{
    /// <summary>Register Fathom's check with the host's words; <c>AddFathom</c> then registers none of its own.</summary>
    /// <param name="builder">The host's health checks.</param>
    /// <param name="name">Its name; <see cref="FathomHealthCheck.Name"/> when not given.</param>
    /// <param name="failureStatus">What a failure reports; <see cref="HealthStatus.Unhealthy"/> when not given.</param>
    /// <param name="tags">What the host's endpoints select it by (<c>ready</c>, <c>live</c>).</param>
    /// <param name="timeout">How long it may take; the health service's own when not given.</param>
    public static IHealthChecksBuilder AddFathom(
        this IHealthChecksBuilder builder,
        string? name = null,
        HealthStatus? failureStatus = null,
        IEnumerable<string>? tags = null,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<FathomHealthCheck>();
        builder.Services.AddSingleton<FathomHealthCheckChosen>();
        return builder.Add(new HealthCheckRegistration(
            name ?? FathomHealthCheck.Name, static provider => provider.GetRequiredService<FathomHealthCheck>(), failureStatus, tags, timeout));
    }
}

/// <summary>That the host registered the check itself, so <c>AddFathom</c>'s own registration stands aside.</summary>
internal sealed class FathomHealthCheckChosen;
