// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Fathom.Cli;

/// <summary>
/// <b>One command's spans, metrics and log, sent to a collector</b> over OTLP, when the environment names one
/// (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, the variable every OpenTelemetry program reads). The command line is the
/// application here, so it owns the exporter; the libraries only offer something to listen to.
/// </summary>
/// <remarks>
/// It belongs to the process and not to a command's context: <c>fathom mib import</c> has no context and a span worth
/// having. The SDK reads its own variables (<c>OTEL_EXPORTER_OTLP_PROTOCOL</c>, <c>OTEL_SERVICE_NAME</c>…) from the
/// process, which a context's container, holding a configuration of its own, would hide from it.
/// </remarks>
internal sealed class CliTelemetry : IDisposable
{
    /// <summary>The variable that turns the export on: the collector's address.</summary>
    public const string EndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";

    private readonly OpenTelemetrySdk _sdk;

    private CliTelemetry(OpenTelemetrySdk sdk) => _sdk = sdk;

    /// <summary>The export the environment asks for; <see langword="null"/>, and nothing loaded, when it names no collector.</summary>
    /// <param name="environment">The environment the command reads.</param>
    /// <param name="version">The command line's version, the service's on everything sent.</param>
    public static CliTelemetry? Open(Func<string, string?> environment, string version)
        => string.IsNullOrWhiteSpace(environment(EndpointVariable)) ? null : new CliTelemetry(OpenTelemetrySdk.Create(telemetry =>
        {
            telemetry
                .ConfigureResource(resource => resource.AddService("fathom", serviceVersion: version).AddEnvironmentVariableDetector())   // last, so OTEL_SERVICE_NAME wins
                .WithTracing(tracing => tracing.AddSource(FathomTelemetryNames.All))
                .WithMetrics(metrics => metrics.AddMeter(FathomTelemetryNames.All))
                .UseOtlpExporter();
            // What is logged is the command's own log's to decide, record by record, before it arrives here.
            telemetry.Services.Configure<LoggerFilterOptions>(filters => filters.MinLevel = LogLevel.Trace);
        }));

    /// <summary>Send the log of a command's container too: each record as the container's own filters and redaction leave it.</summary>
    /// <param name="logging">The container's logging.</param>
    public void Export(ILoggingBuilder logging) => logging.Services.AddSingleton<ILoggerProvider>(_ => new Exported(_sdk.GetLoggerFactory()));

    /// <summary>Send what is left, then stop: a collector that does not answer holds the command for the SDK's own shutdown limit per signal (five seconds each), and no longer.</summary>
    public void Dispose() => _sdk.Dispose();

    // The SDK hands out its logging as a factory, and a container takes a provider: the one as the other. The factory
    // is the SDK's, which outlives every container it is lent to.
    private sealed class Exported(ILoggerFactory factory) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => factory.CreateLogger(categoryName);

        public void Dispose()
        {
        }
    }
}
