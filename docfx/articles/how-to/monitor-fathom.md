# Monitor Fathom

Fathom watches your devices; this page is how you watch Fathom. It exports metrics and traces through .NET's own
`Meter` and `ActivitySource`, a health check through the framework's health checks, and a log whose events have
stable IDs, so whatever already collects those from a .NET service collects them here.

## Prerequisites

- A host that runs Fathom: [Run as a service](run-as-a-service.md).
- An exporter of your choice. Fathom's packages reference none: OpenTelemetry, Prometheus and the rest are the host's to add.
  The [`fathom` command](cli.md#send-telemetry-to-a-collector) is a host of its own, and has one built in.

## 1. Export the metrics and traces

Each package that does work of its own has one meter and one activity source, both named after it. One wildcard,
`Fathom.Snmp.*`, hears them all, and the code spells it `FathomTelemetryNames.All`. With the OpenTelemetry packages
(`OpenTelemetry.Extensions.Hosting` and `OpenTelemetry.Exporter.OpenTelemetryProtocol`) in the host, as `samples/Service` has it:

<!-- snippet: export-telemetry -->
```csharp
// OTEL_EXPORTER_OTLP_ENDPOINT names the collector; with none named, nothing is exported and nothing is recorded.
if (builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] is { Length: > 0 })
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName).AddEnvironmentVariableDetector())   // OTEL_SERVICE_NAME wins
        .WithMetrics(metrics => metrics.AddMeter(FathomTelemetryNames.All))
        .WithTracing(tracing => tracing.AddSource(FathomTelemetryNames.All))
        .UseOtlpExporter();                                                            // the spans, the metrics and the log
}
```

`UseOtlpExporter` sends the host's log too, so call `builder.Logging.EnableRedaction()`: it erases every secret a record
carries before any provider sees it.

An AgentX master or subagent in the process is heard by the same wildcard. To see each TCP, TLS or DTLS session being set
up, add its source by name: `AddSource(FathomTracing.SessionsSourceName)`.

## 2. Know the instruments

Every name below is a constant of `FathomTelemetryNames` (and `SnmpAgentXTelemetryNames` for the `fathom.agentx.*`
rows), so a view or an alert written in code names it rather than retyping it.

| Instrument | Kind | Unit | Tags | What it tells you |
| --- | --- | --- | --- | --- |
| `snmp.client.operation.duration` | histogram | `s` | `snmp.operation`, `snmp.version`, `network.transport`; `error.type` when it failed; `server.address`, `server.port` when asked | how long a GET, a SET or a whole walk took, retransmits included. Its count is the operations asked for, and its count with `error.type` the ones that failed |
| `snmp.client.retransmits` | counter | `{request}` | `server.address`, `server.port` when asked | requests sent again because a device did not answer in time |
| `snmp.client.active_requests` | up-down counter | `{request}` | | requests waiting now, for an answer or for their turn under `InFlight` and `Rate` |
| `fathom.poll.duration` | histogram | `s` | `error.type` when it failed; `fathom.node` when asked | how long a tick's read took; compare it with the interval. Its count is the ticks taken, and its count with `error.type` the ticks that failed |
| `fathom.host.udp.undelivered` | gauge | `{datagram}` | | the kernel's count of UDP datagrams it could not deliver, since boot |
| `fathom.plane.readers` | up-down counter | `{reader}` | | readers attached to the data plane now |
| `fathom.plane.dropped` | counter | `{sample}` | | samples a slow reader lost, oldest first |
| `fathom.targets` | up-down counter | `{target}` | | targets the environment holds now |
| `fathom.sink.samples` | counter | `{sample}` | `fathom.sink` | samples handed to each sink |
| `fathom.sink.failures` | counter | `{failure}` | `fathom.sink`, `error.type` | sinks that ended in failure: one stays stopped until the config changes or the host restarts |
| `fathom.reconcile.duration` | histogram | `s` | `error.type` when refused | how long composing the tree again took |
| `fathom.discovery.duration` | histogram | `s` | `error.type` when it failed | how long resolving a discovered name took |
| `fathom.config.reload.duration` | histogram | `s` | `error.type` when refused | how long taking a changed config took |
| `fathom.mib.import.duration` | histogram | `s` | `error.type` when it failed | how long reading a set of MIB modules took |
| `fathom.mib.compile.duration` | histogram | `s` | `error.type` when it failed | how long compiling a MIB file into its types took |
| `snmp.server.operation.duration` | histogram | `s` | `snmp.operation`, `snmp.version`, `network.transport`; `error.type` when it was refused or failed | how long an agent this process serves took to answer. Its count is the requests answered |
| `snmp.server.rejected` | counter | `{message}` | `network.transport`, `error.type` | messages a listener or a receiver did not take, and why: a wrong community is `declined` |
| `snmp.notification.sent` | counter | `{notification}` | `snmp.operation` (`trap`, `inform`), `snmp.version`, `network.transport`; `error.type` when it failed; `server.address`, `server.port` when asked | traps and informs sent; an inform nobody acknowledged is a `timeout` |
| `snmp.notification.received` | counter | `{notification}` | `snmp.operation`, `snmp.version`, `network.transport` | traps and informs that arrived |
| `snmp.notification.dropped` | counter | `{notification}` | | notifications that arrived and were lost to a full buffer |
| `snmp.session.active` | up-down counter | `{session}` | `snmp.session.transport` (`tcp`, `tls`, `dtls`), `snmp.session.role` (`client`, `server`) | sessions open now |
| `snmp.session.setup.duration` | histogram | `s` | `snmp.session.transport`, `snmp.session.role`; `error.type` when it failed | how long opening a session took, handshake included |
| `snmp.usm.stats` | counter | `{message}` | `fathom.agent`, `snmp.usm.counter` | the RFC 3414 usmStats counters of each agent this process serves |
| `snmp.engine.boots` | counter | `{boot}` | `fathom.agent` | `snmpEngineBoots` as each served agent last persisted it |
| `fathom.agentx.dispatch.duration` | histogram | `s` | `fathom.agentx.pdu`; `error.type` when it was refused or unanswered | how long subagents took to answer an AgentX master |
| `fathom.agentx.dispatched` | counter | `{pdu}` | `fathom.agentx.pdu` | PDUs the master sent subagents |
| `fathom.agentx.timeouts` | counter | `{pdu}` | `fathom.agentx.subagent` | PDUs a subagent did not answer in time |
| `fathom.agentx.sessions` | up-down counter | `{session}` | | subagent sessions open on the master now |
| `fathom.agentx.registrations` | up-down counter | `{registration}` | | subtrees registered with the master now |
| `fathom.agentx.notifications` | counter | `{notification}` | `fathom.agentx.subagent` | notifications subagents sent the master |
| `fathom.agentx.opened` | counter | `{session}` | `fathom.agentx.subagent` | sessions a subagent opened: one, and one more per reconnection |

Each poll tick is a trace of its own: a `fathom.poll` span tagged with the device (`fathom.node`), with a client
span beneath it for each operation it asked for: `SNMP get`, `SNMP walk`. That span names the device (`fathom.target`,
`server.address`, `server.port`), counts the requests it took in `snmp.requests`, and has an `snmp.retransmit` event for
each one sent again.
[Diagnostics](../reference/diagnostics.md#metrics-and-traces-beside-the-log) lists the other spans and the words
`error.type` takes.

> [!NOTE]
> Metrics leave the device out, because a series per device is more than a large estate's backend keeps.
> [`Telemetry: { PerDevice: true }`](../reference/config-file.md#telemetry) puts it in: `fathom.node` on
> `fathom.poll.duration`, `server.address` and `server.port` on the `snmp.client.*` ones and `snmp.notification.sent`. Without it, the spans and the log
> say which device it was.

## 3. Publish health

`AddFathom()` registers one health check, named `fathom`. Its three answers:

| Status | Means |
| --- | --- |
| Unhealthy | the config the host started on does not bind or validate |
| Healthy | the tree is composed, every secret store answered when last read, and nothing is polled or every target has answered at least once |
| Degraded | polls are declared and some target has not answered yet (the description says how many have), a secret store could not be read again and the secrets it gave before are in use, or a change to the config did not validate and the last good config is in force (the exception says why; event 1027) |

Its data carries `targets`, `answered`, `polls`, `answering`, `ticks`, `failures` and the last failure, and `secrets:{store}`, the reason, for a store that
could not be read again.

Degraded is a statement about your devices, not about the process, so do not restart on it. In a web host, split the
probes: liveness that runs no checks, and a status page that runs this one.

<!-- illustrative: ASP.NET Core's own health endpoints -->
```csharp
app.MapHealthChecks("/healthz/live", new HealthCheckOptions { Predicate = _ => false });   // the process answers
app.MapHealthChecks("/healthz/fathom");                                                    // what the polls know
```

> [!IMPORTANT]
> On a large estate some device is always unreachable, so `fathom` is always Degraded there. Alert on the ratio
> `answered / targets` from its data, or on the ticks of `fathom.poll.duration` that carry `error.type`, not on the status alone.

## 4. Alert on what degrades quietly

These events do not fail a call, so nothing surfaces them unless you look. Most are `Warning` events with a stable ID;
**1300** and **1305** are `Debug` wire events (paired with `snmp.client.retransmits` and `Warning` **1006** on a failed
tick). [Diagnostics](../reference/diagnostics.md) lists every one:

| Signal | Means | Do |
| --- | --- | --- |
| event **1032**, `fathom.plane.dropped` rising | a reader of the plane is slower than the polls and is losing samples | make the reader faster, or give a sink a larger `Buffer`: [Scale, buffer and back-pressure](scale-and-buffering.md) |
| `fathom.host.udp.undelivered` rising | replies arrive faster than the sockets drain them | widen `Stagger` or `Exchange:ReceiveBuffer`: [Scale an environment](scale-an-environment.md) |
| event **1305**, `snmp.client.retransmits` rising | a device answers, late | raise its `Timeout`, or pull less from it per tick |
| event **1300** then a failed tick | a device did not answer at all | [Troubleshoot](troubleshoot.md) |
| event **1505**, `snmp.notification.dropped` rising | a receiver's buffer was full and a notification was dropped | enlarge the receiver's buffer or drain it faster |
| event **1110** | a v3 device's clock went backwards: it restarted without keeping its boots counter, or a replay | check the device; a repeat from one source is worth a look |
| event **1302**, **1051** | replies from the wrong address, or replies that fail authentication | two agents on one host, a wrong key, or someone answering for the agent |
| event **1038** | a policy or sink is defined and nothing uses it | assign it or remove it |
| `fathom.poll.duration` near the interval | a tick takes as long as the gap between ticks | lengthen the interval or split the variable |

## 5. Read the same state in process

`FathomHost.Status` (and the monitor's or plane's `Status`) is the poll state merged up the tree: polls, how many
are answering, ticks, failures and the last failure. `Get-FathomConfig` shows it from a shell.

## Next steps

- [Diagnostics and log events](../reference/diagnostics.md): every event ID, level and message.
- [Scale an environment](scale-an-environment.md) and [Add resilience](resilience.md).
- [Troubleshoot](troubleshoot.md).
