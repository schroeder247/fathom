# Alert on a condition

Have something tell you when a port goes down or a value crosses a line. Fathom decides *when*: a watch's rule
matches a sample. Fathom does not deliver the alert: it has no email, chat or paging built in. A matched rule becomes
a log record, and this page is the three ways to get from that record to a person.

## Prerequisites

- A configuration with a variable that pulls the object you care about; a rule can only match what is polled.
- No C# is needed for the first two ways.

## 1. Say the condition as a rule

A watch subscribes to samples (`Where`) and its rules say what is worth a record (`When`), at what level, with what
words:

```yaml
Fathom:
  Environments:
    campus:
      Variables:
        - { Name: ports, Objects: [ ifOperStatus ], Interval: 1m }
  Watches:
    ports-down:
      Where: 'Object.Name.StartsWith("ifOperStatus")'
      Rules:
        - { When: 'Value == 2', Level: Warning, Message: "a port went down" }
```

In PowerShell the same watch is `Add-FathomWatch -Name ports-down -Where { ... } -Rules @{ When = { ... }; Level =
'Warning'; Message = '...' }`; [Build a configuration in the shell](../powershell/12-build-a-configuration.md) shows it.

A rule fires on every sample that matches, not once per change: a port that stays down fires each interval. Dedupe
in whatever receives the alert, or make the interval the reminder period you want.

## 2. Route the record

### From the command line: the log is the alert feed

`fathom watch --config fathom.yaml` writes each matched rule to stderr as one line:

```text
warn: Fathom.Rules.campus[1010] a port went down: campus/building-a/a-sw-01 ifOperStatus.2 = 2 at 2026-11-20T20:13:30.0000000+00:00
```

Run it under systemd ([Deploy Fathom](deploy.md#the-command-line-as-a-service)) and the journal holds those lines.
Whatever already alerts on your logs (a journald or syslog forwarder into your SIEM, a log-based alert rule) alerts
on event 1010 at `Warning`.

### From PowerShell: act on each match

`Watch-SnmpValue -Watch` emits the samples a watch lets through, so the pipeline is the delivery:

<!-- not run: posts to a webhook you supply -->
```powershell
Add-FathomWatch -Name ports-down -Where { $_.Object.Name.StartsWith('ifOperStatus') -and $_.Value -eq 'down' } | Out-Null

Watch-SnmpValue -Watch ports-down | ForEach-Object -Process {
    $body = @{ text = '{0} {1} is {2}' -f $_.Target, $_.Object.Name, $_.Value } | ConvertTo-Json
    Invoke-RestMethod -Uri $env:ALERT_WEBHOOK -Method Post -ContentType 'application/json' -Body $body
}
```

The watch runs for as long as the pipeline does. To keep it running unattended, put the script in a file and start
it with `pwsh -File` from a systemd unit or a Task Scheduler task that starts at boot and restarts on failure.

### From a monitoring system: export the rules as triggers

If Zabbix or Prometheus already pages your team, let it do the paging. An exported template carries the watches'
rules as triggers: [Export a template](../tutorial/08-export-a-template.md), and
[Verify a template in Zabbix](verify-in-zabbix.md).

### From C#: a sink, or LINQ over the plane

In your own service, a sink receives what a watch lets through, and the plane is an `IAsyncEnumerable` you can
`await foreach`: [Analysis and sinks](../reference/analysis.md) and [How watching works](../concepts/watching.md).

## 3. Verify

Make the condition true on one device you control (shut a test port, or point the configuration at the lab, where
`core-1`'s port 2 is down) and confirm one alert arrives within one interval.

## Next steps

- [Monitor Fathom](monitor-fathom.md): alerts about Fathom itself, not the devices.
- [The configuration file](../reference/config-file.md#watches): every key of a watch, a rule and a sink.
