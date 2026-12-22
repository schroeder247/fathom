// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Resources;

// The worker-service shape: appsettings.json, environment variables and the command line are the configuration;
// a credentials directory (systemd's LoadCredential, a Kubernetes secret mount) lays secrets over it.
// The content root is where the binary is, so appsettings.json beside it is the configuration wherever the
// process is launched from -- what a unit file's WorkingDirectory would say, said once here.
HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
if (Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is { Length: > 0 } credentials)
    builder.Configuration.AddKeyPerFile(credentials, optional: true);

builder.Services
    .AddSystemd()                                                                     // sd_notify READY/STOPPING, the watchdog, journald levels -- only under systemd
    .AddWindowsService()                                                              // the service control manager -- only as a Windows service
    .AddFathom()                                                                        // the host's Fathom section, followed as the host reloads it
    .AddSnmpAgentX()                                                                    // Fathom:AgentX: a master for snmpd's subagents, subagents of another master
    .AddSnmpAgent("sim", _ => new SnmpAgent(SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim-1")),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4200)),
    ], SnmpMib.Default), community: "public"));
// What is logged leaves the process -- journald, a collector -- with every secret erased first.
builder.Logging.EnableRedaction();
// The configuration's Logging.Buffer word holds the wire at Debug in the host's buffer; a failed poll flushes it.
builder.Logging.AddGlobalBuffer(_ => { });

#region export-telemetry
// OTEL_EXPORTER_OTLP_ENDPOINT names the collector; with none named, nothing is exported and nothing is recorded.
if (builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] is { Length: > 0 })
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName).AddEnvironmentVariableDetector())   // OTEL_SERVICE_NAME wins
        .WithMetrics(metrics => metrics.AddMeter(FathomTelemetryNames.All))
        .WithTracing(tracing => tracing.AddSource(FathomTelemetryNames.All))
        .UseOtlpExporter();                                                            // the spans, the metrics and the log
}
#endregion

// FATHOM_SERVICE_RUN_FOR=00:00:03 ends the run after that long -- the samples gate, and a smoke test.
if (TimeSpan.TryParse(Environment.GetEnvironmentVariable("FATHOM_SERVICE_RUN_FOR"), out TimeSpan runFor))
    builder.Services.AddHostedService(provider => new StopAfter(runFor, provider.GetRequiredService<IHostApplicationLifetime>()));

using IHost host = builder.Build();
await host.StartAsync();

ILogger log = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Fathom.Samples.Service");
FathomDataPlane plane = host.Services.GetRequiredService<FathomDataPlane>();
int targets = host.Services.GetRequiredService<FathomEnvironments>().Targets.Count;
ServiceLog.Started(log, targets, plane.Status);

await host.WaitForShutdownAsync();
ServiceLog.Stopping(log, plane.Status);
Console.WriteLine("SERVICE-DONE");

/// <summary>What the sample says, the framework's way: generated delegates, never a format string at the call.</summary>
internal static partial class ServiceLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "started: {Targets} target(s), health under 'fathom', status {Status}")]
    public static partial void Started(ILogger logger, int targets, FathomPollStatus status);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "stopping: status {Status}")]
    public static partial void Stopping(ILogger logger, FathomPollStatus status);
}

/// <summary>Ends the run after a while — a hosted service, so it stops the way the host stops.</summary>
internal sealed class StopAfter(TimeSpan after, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(after, stoppingToken); } catch (OperationCanceledException) { return; }
        lifetime.StopApplication();
    }
}
