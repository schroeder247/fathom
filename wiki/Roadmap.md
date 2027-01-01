What is built is in the docs' [feature catalogue](https://schroeder247.github.io/fathom/articles/reference/feature-catalog.html), and what the SDK does
against each RFC is [RFC conformance](https://schroeder247.github.io/fathom/articles/reference/rfc-conformance.html). This page is the other half: what
is still open, and what was weighed and declined, with the reason. It changes as work lands; the
[changelog](https://github.com/schroeder247/fathom/blob/main/CHANGELOG.md) is the record of what did.

## Built since the first alpha

- **The environment tree.** One config graph, composed into environments, scopes, targets and variable branches;
  scopes named by path (`lab/east/rack-3`); policies that select by name, tag, network or what a device implements;
  named resilience pipelines that scopes and targets reference.
- **MIBs as interfaces.** RFC 2580 groups and compliances become C# interfaces; a target answers
  `Implements<T>` and `TryAs<T>` from its `sysORTable` and from the reads it already makes, and refinements tell a
  poll what a device does not implement.
- **The agent's write path.** RowStatus, StorageType and TestAndIncr; VACM by context, security model and level, with
  view masks and the notify view.
- **Transports.** TCP (RFC 3430), TLS (RFC 6353, commands and notifications, with the TLSTM counters and certificate
  tables), DTLS in the optional `Fathom.Snmp.Dtls` package, and context engine ID discovery (RFC 5343).
- **Notification config.** SNMP-TARGET-MIB and SNMP-NOTIFICATION-MIB tables, served read-only or writable.
- **USM.** Key change (RFC 3414 §5) and HMAC-SHA-224 (RFC 7860).

## Open

- **`usmUserTable`**: key change works; cloning, row creation and reading the table do not yet.
- **The VACM MIB**: access control is enforced, but the `vacm*` tables are not served.
- **Community-to-context mapping (RFC 3584)**: v1 and v2c requests are always in the default context.
- **DTLS 1.3 (RFC 9147)**: `Fathom.Snmp.Dtls` currently supports DTLS 1.2 (RFC 6347).
- **SSH Transport Model (RFC 5592)**: `SNMP-SSH-TM-MIB` and SNMP over SSH subsystem `snmp` (ports 5161/5162) are not implemented yet.
- **Distribution**: not on nuget.org or the PowerShell Gallery yet, and the installers are unsigned.
- **A loopback alias that is not an interface address** (an alias in 127/8) is not served by a listener bound to the
  unspecified address, because the listener's sockets are per address.
- **Rows at scale.** Tens of thousands of target rows bind in quadratic time in the framework's configuration
  providers; use a discovered service instead ([Scale an environment](https://schroeder247.github.io/fathom/articles/how-to/scale-an-environment.html)).

Something missing from this list? Open an [issue](https://github.com/schroeder247/fathom/issues).

## Declined, with the reason

| Considered | Verdict | Why |
| --- | --- | --- |
| `HybridCache` for the USM engine cache | declined; `MemoryCache` with a sliding expiry instead | the entries are key material and must not be serialized; the cache needed eviction, not a second tier |
| `[OptionsValidator]` on the whole graph | declined for the recursive scope type; generated for the leaves | the generator emits a static walk and refuses a circular type; the walk is hand-written, the leaves are generated |
| A Fathom-shaped `IAsyncEnumerable` of measurements | declined | no exporter reads one; the BCL's `MeterListener` and `ActivityListener` are the in-process stream when one is wanted |
| Named options per config name (profiles, agents, receivers) | declined | each name needs a change-token source at build time, and the config's names are not known then |
| A log scope per exchange | declined | the activity is what the framework's loggers attach; the category path already names the node |
| `ExceptionSummarization` for `error.type` | declined | the tag is SNMP's own word where there is one (`FathomErrorType`) and the exception type otherwise, per the OpenTelemetry convention; the summarizer's providers know HTTP and sockets, not SNMP |
| `ReceiveMessageFromAsync` to fix the multi-homed reply | declined | .NET can read the address a datagram arrived on but cannot choose the address a reply leaves from; the socket has to be the address |
| A wildcard catch-all socket beside the per-address set | declined | Windows refuses a specific-address bind beside a wildcard one |
| A network as a service-discovery provider | declined; discovery sweeps it itself | the framework's query grammar reads a service name as a URI and drops everything after a slash |
| `System.Formats.Asn1` for the codec | declined; it is the tests' oracle | the codec was carried across from the earlier implementation unchanged |
| `SocketAsyncEventArgs` pooling | declined | the `ValueTask` receive is the same machinery underneath; the copy into the reply buffer is the cost, not the allocation |
| DTLS in the core | declined; a separate package | .NET has no DTLS, and the core takes no third-party dependency, so `Fathom.Snmp.Dtls` carries BouncyCastle |

## See also

[[Architecture]] · [[Releases]] · [[Design Conventions]]
