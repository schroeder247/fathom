# Network requirements

What Fathom sends and listens for, so a firewall rule can be written before the first poll. The table lists conventional
ports. Select the transport and set the corresponding endpoint explicitly when composing a channel or listener.

## What Fathom opens

| Direction | Protocol and port | When | Configured by |
| --- | --- | --- | --- |
| out, to each device | UDP 161 | commands using the default UDP exchange | the target's `Address` (`host:port`) |
| in or out | TCP 161 | SNMP over TCP (RFC 3430): `TcpSnmpExchange` or `TcpSnmpListener` | the target's address; the listener's bind address |
| in, from devices | UDP 162 | only if a receiver is declared, for traps and informs | `Receivers:<name>:Bind` |
| out, to a notification target | UDP 162 | only if this process sends traps or informs | the notification target's address |
| in, from managers | UDP 161 | only if this process serves an agent | `Agents:<name>:Bind` |
| in or out | TCP 10161 (TLS) | SNMP-over-TLS (RFC 6353): `TlsSnmpExchange` or `TlsSnmpListener` | the target's or listener's address; `SnmpTls.AgentPort` |
| in or out | TCP 10162 (TLS) | notifications over TLS | `SnmpTls.NotificationPort` |
| in or out | UDP 10161 (DTLS) | SNMP-over-DTLS 1.2 (RFC 6353 §5, `Fathom.Snmp.Dtls`): `DtlsSnmpExchange` or `DtlsSnmpListener` | the target's or listener's address; `SnmpTls.AgentPort` |
| in or out | UDP 10162 (DTLS) | notifications over DTLS 1.2 (`Fathom.Snmp.Dtls`) | `SnmpTls.NotificationPort` |
| local | Unix socket `/var/agentx/master`, or TCP 705 on loopback | only for AgentX | the master's `Listen`, the subagent's `Master` |
| in | the host's HTTP port | only if the host maps `MapFathom()` | ASP.NET Core |

Replies to a UDP poll come back to the source port the request left from, which the operating system picks. A stateful
firewall allows them as the return of an outbound flow; a stateless one needs the ephemeral range open inbound from
the devices.

## What scans a network

Most commands ask only the devices you name. These send to addresses nobody has said hold a device:

| What you run | What it asks |
| --- | --- |
| `fathom config add 10.0.0.0/24`, with `--what-if` too | every host address of the network, now |
| `Find-SnmpDevice -Network 10.0.0.0/24` | the same |
| `SnmpSweep.SweepAsync` in C# | every target you hand it, now |
| A scope whose `Discover: Service:` is a network: in the file, `.Discover("10.0.0.0/24")` in C#, `-Discover` on `Add-FathomScope` and `Set-FathomScope` | nothing when the config is read. Every host address becomes a target, so **each** read, poll, probe or identify that covers the scope asks them all, and a poll does it again at every interval |
| A scope whose `Discover: Service:` is `lldp://…`, when it explores: an `Identify` section, `Set-SnmpIdentitySchedule`, `Find-SnmpDevice`, `ExploreAsync`, `POST /explore` | not a range: the addresses that neighbours advertise, as far out as `Hops` and only inside the scope's `Networks` |
| A scope whose `Discover: Service:` is `arp://…`, when it explores, by the same commands | nothing new on the first pass: it reads the seed's ARP table. Every machine in it that is inside the scope's `Networks` becomes a target, agent or not, so **each** later read, poll, probe or identify that covers the scope asks them all. `Hops` above 1 asks them at once |

Before you run one:

- **Scan only networks you are responsible for.** To an intrusion detection system it looks like any other scan, so tell
  whoever watches the network first.
- **The credential goes to every address.** With v1 or v2c the community is in each request in clear text, whoever holds
  the address. Scan with a read-only community, or with SNMPv3.
- **What it sends** is SNMP to one port, 161 unless you say another; it is not a port scan. `config add` and
  `Find-SnmpDevice` ask 128 addresses at a time, and ask a silent one once more. `fathom probe` and `Test-SnmpTarget`
  also ping each target they cover.
- **The widest network is a /16**, 65,534 addresses. A wider one is refused.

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
- **AgentX authenticates no one** (RFC 2741). Its master listener accepts only a Unix socket or loopback; use a mutually
  authenticated tunnel terminating locally for a subagent on another host.

## Next steps

- [Harden a deployment](../how-to/harden-a-deployment.md).
- [The config file](config-file.md), for `Bind`, `Address` and `Exchange`.
