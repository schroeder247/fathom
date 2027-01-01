# Limits and known issues

What Fathom does not do yet, the limits it has by design, and where each is tracked. Read this before committing a
design to it. What it does do against each RFC is [RFC conformance](rfc-conformance.md).

## Status

| | |
| --- | --- |
| Maturity | alpha: the public API and the config keys can change between releases, with no compatibility shims |
| Production use | not recommended yet; run it beside what you have, not instead of it |
| Distribution | not on nuget.org or the PowerShell Gallery; installers are not code-signed |
| Supported runtimes | .NET 10 and .NET 11; PowerShell 7.6 or later; no .NET Framework |
| Security fixes | for the latest alpha only (the repository's `SECURITY.md`) |

## Not built

| Area | What is missing |
| --- | --- |
| A daemon | no prebuilt service ships: you host `AddFathom()` yourself, or run `fathom watch` ([Deploy Fathom](../how-to/deploy.md)) |
| Alert delivery | an alert is a log record and an HTTP post ([Alert on a condition](../how-to/alert-on-a-condition.md)); no email, no escalation, no acknowledging, and what is raised is not remembered over a restart |
| Sinks | `log`, `file`, `webhook`, `store` and `spikes` are the kinds that ship; anything else is a sink you write |
| High availability | no clustering or leader election: two processes on one config both poll every device |
| `usmUserTable` | key change works; cloning a user, creating a row and reading the table do not |
| The VACM MIB | access control is enforced, but the `vacm*` tables are not served to managers |
| Community-to-context mapping (RFC 3584) | v1 and v2c requests are always in the default context |
| DTLS 1.3 (RFC 9147) | `Fathom.Snmp.Dtls` currently supports DTLS 1.2 (RFC 6347) |
| SSH Transport Model (RFC 5592) | `SNMP-SSH-TM-MIB` and SNMP over SSH subsystem `snmp` (ports 5161/5162) are not implemented |
| FIPS | no FIPS 140 claim; `HmacSha224` is computed in managed code |

## Limits by design

| Limit | Why, and what to do |
| --- | --- |
| Tens of thousands of target *rows* bind slowly | the framework's configuration providers are quadratic in rows; name the estate as a discovered service ([Scale an environment](../how-to/scale-an-environment.md)) |
| A reader slower than the polls loses its oldest samples | polls never wait for a reader; size the buffer or speed the reader up ([Scale, buffer and back-pressure](../how-to/scale-and-buffering.md)) |
| GET batching uses a 1,472-byte target | large reads can span multiple PDUs. A single binding can exceed that target. SET stays in one PDU per device. |
| Community and unauthenticated USM replies are capped at 1,472 bytes | this limits reply size. A response can still be larger than the request. |
| A device answering from another address than it was asked on is ignored | replies are matched by request ID and source address (event 1302); target the address it answers from |
| A listener on the unspecified address does not serve a loopback alias that is not an interface address | its sockets are one per interface address |
| AgentX has no authentication | that is the protocol (RFC 2741); keep it on a Unix socket or loopback |
| DTLS is a separate package | .NET has no DTLS, so `Fathom.Snmp.Dtls` carries a third-party implementation the core does not |

## Where to ask

Something missing from this page, or behaving differently from it, is worth an
[issue](https://github.com/schroeder247/fathom/issues). The wiki's
[Roadmap](https://github.com/schroeder247/fathom/wiki/Roadmap) lists what is open and what was considered and
declined, with the reasons.

## Next steps

- [RFC conformance](rfc-conformance.md).
- [Compatibility and support](compatibility-and-support.md).
- [Harden a deployment](../how-to/harden-a-deployment.md).
