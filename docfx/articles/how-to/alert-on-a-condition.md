# Alert on a condition

Have something tell you when a port goes down, a device stops answering or a link fills up. A watch's rule says *when*;
each alert is a line in the log, and a `webhook` sink posts it to your chat, your pager or a script.

## Prerequisites

- A config with a variable that pulls the object you care about; a rule can only match what is polled.
- No C# is needed.

## 1. Say the condition as a rule

A watch subscribes to samples (`Where`) and its rules say what is worth an alert (`When`), at what level, with what
words:

```yaml
Fathom:
  Environments:
    campus:
      Variables:
        - { Name: ports, Objects: [ ifOperStatus, ifAdminStatus, ifName, ifAlias, ifHCInOctets ], Interval: 1m }
  Watches:
    network:
      Sinks: [ chat ]
      Rules:
        - { When: 'Object.Name.StartsWith("ifOperStatus") && Value == "down" && Column("ifAdminStatus") != "down"', For: 2m, Level: Warning, Message: "port is down" }
        - { When: 'IsUnreachable', For: 3m, Level: Error, Message: "device is not answering" }
        - { When: 'Object.Name.StartsWith("ifHCInOctets") && Rate * 8 > 800000000', For: 5m, Level: Warning, Message: "over 800 Mbps in" }
  Sinks:
    chat: { Kind: webhook, Settings: { Url: "https://chat.example.com/hooks/network" } }
```

An alert is a change, said once:

- It is **raised** when the rule becomes true of a port, or of a device for a rule that names no object and no value, and
  has stayed true for `For`. A port that bounces within `For` is never said.
- It is **cleared**, once, when the rule stops being true, with how long it lasted.
- `Repeat: 4h` says it again every four hours while it lasts. `Repeat: 0s` says it at every poll that matches.

A port that somebody shut is down on purpose, so the first rule asks what `ifAdminStatus` says of the same port. An alert
names the port by its `ifName` and `ifAlias` when the variable polls them beside the object the rule is about.

Four things a rule can ask that are not the value itself:

| | |
| --- | --- |
| `IsUnreachable` | the device did not answer the poll. A device that goes dark is one alert, however much is polled from it, and the alerts on its ports stay as they were until it answers |
| `Rate` | how fast a counter went up since the poll before, a second: octets for `ifHCInOctets`, so bits are `Rate * 8`. Empty for the first poll and after a restart |
| `Column("ifAdminStatus")` | what another column of the same row said in the same poll, as text. Empty when the same variable does not poll it, so write `!= "down"` and not `== "up"`: a column left out of `Objects` then never hides an alert |
| `Tag("role") == "core"` | the tags of the device |

A rule compares with a word or a number you write, so it cannot compare a port's traffic with that port's speed; write the number, or give the
devices with faster links a watch of their own. [`fathom ports --busy 80`](cli.md) answers by percentage when you ask.

In PowerShell the same watch is `Add-FathomWatch -Name network -Rules @{ When = { ... }; For = '2m'; Level = 'Warning';
Message = '...' }`; [Build a config in the shell](../powershell/12-build-a-config.md) shows it.

## 2. Deliver it

### To chat, a pager or a script: the webhook sink

The `webhook` sink posts each alert of the watches that name it, as JSON:

```json
{"text":"port is down: campus/a-sw-01 Gi1/0/2 (uplink to core) ifOperStatus.2 = down","state":"raised","level":"warning","message":"port is down",
 "environment":"campus","target":"a-sw-01","interface":"Gi1/0/2 (uplink to core)","object":"ifOperStatus.2","value":"down","since":"…","at":"…"}
```

`text` is what Slack and Mattermost show. A counter adds `rate`, and its `text` says that and not the count. For a receiver that wants another shape, say the body, with the fields in
braces:

```yaml
Settings:
  Url: secret://vault/chat-webhook
  Body: '{ "content": "{text}" }'
  Authorization: Bearer secret-token
```

A webhook's address is usually a password in itself: keep it in a [secret store](../reference/config-file.md#secrets) and
write the reference. An alert the receiver does not take is tried again for about half a minute, then given up and
logged as event 1056, which names the receiver's host and nothing else of its address.

### From the command line: the log is the alert feed

`fathom watch --config fathom.yaml` runs the webhook, and writes each alert to stderr as one line too:

```text
warn: Fathom.Rules.campus[1010] port is down: campus/building-a/a-sw-01 Gi1/0/2 (uplink to core) ifOperStatus.2 = 2 at 2026-11-20T20:13:30.0000000+00:00
warn: Fathom.Rules.campus[1055] cleared after 12m 5s: port is down: campus/building-a/a-sw-01 Gi1/0/2 (uplink to core) ifOperStatus.2 = 1 at 2026-11-20T20:25:35.0000000+00:00
```

Run it under systemd ([Deploy Fathom](deploy.md#the-command-line-as-a-service)) and the journal holds those lines.
Whatever already alerts on your logs (a journald or syslog forwarder into your SIEM, a log-based alert rule) alerts
on event 1010 and closes on 1055.

What has been raised is remembered while the process runs, and through a change of the config. After a restart, what is
still down is raised again.

### From a monitoring system: export the rules as triggers

If Zabbix or Prometheus already pages your team, let it do the paging. An exported template carries the watches'
rules as triggers: [Export a template](../tutorial/08-export-a-template.md), and
[Verify a template in Zabbix](verify-in-zabbix.md). The condition goes over; `For` and `Repeat` do not, so set the wait
there. In Zabbix a rule on `IsUnreachable` is a trigger on Zabbix's own SNMP availability check, in a template of its own, and a rule
that asks for a `Column` can ask only for one of the same table (`ifAdminStatus` beside `ifOperStatus`, not `ifAlias`).

### From C#: the alerts as a stream

`plane.Alerts(rules)` is the same alerts as an `IAsyncEnumerable<FathomAlert>` you can `await foreach`, over the plane, a
watch or a store's history. A sink of your own that takes alerts implements `IFathomAlertSink`:
[Analysis and sinks](../reference/analysis.md) and [How watching works](../concepts/watching.md).

## 3. Verify

Make the condition true on one device you control (shut a test port, or point the config at the lab, where
`core-1`'s port 2 is down) and confirm one alert arrives once `For` has passed, and one more when you undo it.

## Next steps

- [Monitor Fathom](monitor-fathom.md): alerts about Fathom itself, not the devices.
- [The config file](../reference/config-file.md#watches): every key of a watch, a rule and a sink.
