<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Run as a service

A Fathom process that polls an environment is a long-running service, and .NET already has the shape for one:
the generic host, with the configuration in `appsettings.json`, secrets laid over it from files, systemd's
readiness and watchdog on Linux, and the service control manager on Windows. Nothing on this page is
Fathom's own; it is the worker-service shape with `AddFathom()` in it.

## Prerequisites

- The [Configure from a file](../tutorial/08-configure-from-a-file.md) tutorial step: the configuration under a `Fathom` section, bound by `AddFathom()`.
- The `Microsoft.Extensions.Hosting.Systemd` and `Microsoft.Extensions.Hosting.WindowsServices` packages, and `Microsoft.Extensions.Configuration.KeyPerFile` for secrets as files.

## 1. The host

<!-- snippet: run-as-a-service-host -->
```csharp
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
if (Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is { Length: > 0 } credentials)
    builder.Configuration.AddKeyPerFile(credentials, optional: true);   // systemd's LoadCredential, a Kubernetes secret mount

builder.Services
    .AddSystemd()                     // sd_notify READY and STOPPING, the watchdog, journald levels -- only under systemd
    .AddWindowsService()              // the service control manager -- only as a Windows service
    .AddFathom();                       // the host's Fathom section, followed as the host reloads it

using IHost host = builder.Build();
await host.RunAsync();
```

A target in a log record carries its community and passphrases as structured state, classified `[Secret]`;
`AddFathom` registers the redactor that erases them, and enabling it is the host's call — add
`builder.Logging.EnableRedaction();` (Microsoft.Extensions.Telemetry) before `Build()` so journald never sees
them. (A `FathomContext`, the host the PowerShell module and the CLI run on, enables it itself.)

`AddSystemd` and `AddWindowsService` are context-aware: run by hand, they do nothing, and the same binary
is the service. The tree composes when the host starts and its polls stop when the host stops, within the
host's shutdown timeout.

Output, run by hand:

```text
info: Fathom.Polls.site.lab.sim-1[1007]
      sim-1: polling 2 object(s) every 2s, offset 0s
info: Microsoft.Hosting.Lifetime[0]
      Application started. Press Ctrl+C to shut down.
```

## 2. The configuration

The host's `Fathom` section: `appsettings.json` is the file the generic host reads with nothing added. The same
words in code take `.AddFathom()`'s place in §1, and layer over a file when both are said; as YAML, the host adds
the file first (`builder.Configuration.AddYamlFile("fathom.yaml")`, the provider
[Configure from a file](../tutorial/08-configure-from-a-file.md) uses).

# [C#](#tab/csharp)

<!-- snippet: run-as-a-service-configuration -->
```csharp
builder.Services.AddFathom(fathom => fathom
    .WithLogging(logging => logging.WithBuffer(LogLevel.Debug))
    .Environment("site", site => site
        .WithInterval(TimeSpan.FromSeconds(2))
        .Scope("lab", lab => lab.Target("sim-1", "127.0.0.1:18171", sim => sim.WithCommunity("public"))))
    .Watch("counters", counters => counters.WithObjects("sysName", "sysUpTime")));
```

# [fathom.yaml](#tab/yaml)

<!-- configuration: run-as-a-service-configuration -->
```yaml
Fathom:
  Logging: { Buffer: Debug }                # the wire's trace, held until a poll fails
  Environments:
    site:
      Interval: 00:00:02
      Scopes:
        lab:
          Targets:
            - { Name: sim-1, Address: 127.0.0.1:18171, Community: public }
  Watches:
    counters: { Objects: [ sysName, sysUpTime ] }
```

# [appsettings.json](#tab/json)

```json
{
  "Fathom": {
    "Logging": { "Buffer": "Debug" },
    "Environments": {
      "site": {
        "Interval": "00:00:02",
        "Scopes": { "lab": { "Targets": [ { "Name": "sim-1", "Address": "127.0.0.1:18171", "Community": "public" } ] } }
      }
    },
    "Watches": { "counters": { "Objects": [ "sysName", "sysUpTime" ] } }
  }
}
```

---

`Logging.Buffer` holds the wire's trace in the host's log buffer and lets it out when a poll fails, so the
journal carries the datagrams that led to a failure and not the ones that went fine. It needs the host's
buffer: `builder.Logging.AddGlobalBuffer(_ => { })`.

## 3. Secrets as files

A community or a passphrase should not sit in `appsettings.json`. `AddKeyPerFile` reads a directory where
each file is one key, named the way environment variables are named:

```text
/etc/fathom/community   -> Fathom__Environments__site__Scopes__lab__Targets__0__Community
```

systemd's `LoadCredential=` drops it there and sets `CREDENTIALS_DIRECTORY`; a Kubernetes secret mounted at a
path does the same with `AddKeyPerFile(path)`.

## 4. The unit

```ini
[Unit]
Description=Fathom SNMP service
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
WatchdogSec=30
ExecStart=/opt/fathom-service/Service
WorkingDirectory=/opt/fathom-service
Restart=on-failure
LoadCredential=Fathom__Environments__site__Scopes__lab__Targets__0__Community:/etc/fathom/community

[Install]
WantedBy=multi-user.target
```

`Type=notify` is what lets the host say READY once the tree is composed and STOPPING when it is asked to
stop; `WatchdogSec` keeps a hung process from looking alive. On Windows, `sc create` the same binary and
`AddWindowsService` takes the control manager's start and stop.

## 5. Health

`AddFathom()` registers one health check, `fathom`: unhealthy on a configuration that will not bind, healthy once
every watched target has answered, degraded until then. Publish it the host's way — `AddHealthChecks()` is
already called; a publisher (`Microsoft.Extensions.Diagnostics.HealthChecks` publishers, or an HTTP endpoint
in a web host) reads it on a period.

An endpoint that selects checks by tag (a readiness probe, say) names the check in its own words, as every
`IHealthChecksBuilder` extension takes them: `builder.Services.AddHealthChecks().AddFathom(name: "snmp", tags: ["ready"])`
registers it instead of the default, whichever of the two calls comes first, with an optional failure status and
timeout.

## Next steps

- [Manage credentials at scale](credentials-at-scale.md)
- [Scale, buffer and back-pressure](scale-and-buffering.md)
- The `samples/Service` project is this page, runnable: `FATHOM_SERVICE_RUN_FOR=00:00:03 dotnet run`.
