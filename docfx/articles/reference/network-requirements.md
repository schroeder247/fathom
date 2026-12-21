# Network requirements

What Fathom sends and listens for, so a firewall rule can be written before the first poll. Every port below is a
default that the configuration can change.

## What Fathom opens

| Direction | Protocol and port | When | Configured by |
| --- | --- | --- | --- |
| out, to each device | UDP 161 | always: every read, walk, table and write | the target's `Address` (`host:port`) |
| in, from devices | UDP 162 | only if a receiver is declared, for traps and informs | `Receivers:<name>:Bind` |
| out, to a notification target | UDP 162 | only if this process sends traps or informs | the notification target's address |
| in, from managers | UDP 161 | only if this process serves an agent | `Agents:<name>:Bind` |
| out, to each device | TCP 10161 (TLS) | only for targets reached over SNMP-over-TLS (RFC 6353) | the target's address; `SnmpTls.AgentPort` |
| in or out | TCP 10162 (TLS) | notifications over TLS | `SnmpTls.NotificationPort` |
| local | Unix socket `/var/agentx/master`, or TCP 705 on loopback | only for AgentX | the master's `Listen`, the subagent's `Master` |
| in | the host's HTTP port | only if the host maps `MapFathom()` | ASP.NET Core |

Replies to a poll come back to the UDP source port the request left from, which the operating system picks. A stateful
firewall allows them as the return of an outbound flow; a stateless one needs the ephemeral range open inbound from
the devices.

## Things that go wrong on the path

- **Ports below 1024 need privilege to bind.** Receiving on 162 or serving on 161 needs elevation on Linux and macOS
  (a capability, or a redirect from a high port). The examples in these docs use high ports for that reason.
- **NAT between Fathom and a device** works for polling. For traps, the device's source address is what a receiver
  sees, so a trap through NAT names the translator, not the device.
- **A device with several addresses** may answer from a different one than it was asked on. Fathom matches replies by
  request ID and source address, discards the mismatch and logs event 1302; point the target at the address the device
  answers from.
- **A wrong community looks like a dead host.** Most agents answer a bad community with silence, so the failure is a
  timeout, not an error. See [Troubleshoot](../how-to/troubleshoot.md).
- **IPv6** addresses are written `[::1]:161`. A `Bind` with an unspecified address listens on every address the host
  has, v4 and v6.
- **AgentX authenticates no one** (RFC 2741). Keep its listener on a Unix socket or loopback; a master that listens
  where other hosts can reach it logs event 1801.

## Next steps

- [Harden a deployment](../how-to/harden-a-deployment.md).
- [The configuration file](config-file.md), for `Bind`, `Address` and `Exchange`.
