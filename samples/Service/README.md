# Service

Fathom as a long-running service, in the shape .NET gives every one: the generic host, the configuration in
`appsettings.json`, secrets as files from `CREDENTIALS_DIRECTORY`, `AddSystemd()` for readiness, the
watchdog and journald levels on Linux, `AddWindowsService()` for the service control manager, and the
configuration's `Logging.Buffer` word holding the wire's trace in the host's log buffer until a poll fails.
`Fathom:AgentX` in the same configuration makes its agent the master snmpd's subagents register with (`Master`), or
serves a saved device into another master (`Subagents`) — [Extend an agent with AgentX](../../docfx/articles/how-to/agentx.md).

Run it by hand:

```text
dotnet run --project samples/Service
```

Run it for three seconds and stop (what the samples gate does):

```text
FATHOM_SERVICE_RUN_FOR=00:00:03 dotnet run --project samples/Service
```

Send its spans, metrics and log to an OpenTelemetry collector by naming one
([Monitor Fathom](../../docfx/articles/how-to/monitor-fathom.md)):

```text
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317 dotnet run --project samples/Service
```

Install it: `fathom.service` is the unit, with `Type=notify`, `WatchdogSec`, and a `LoadCredential=` that
drops the community where `AddKeyPerFile` reads it. The how-to is
[Run as a service](../../docfx/articles/how-to/run-as-a-service.md).

