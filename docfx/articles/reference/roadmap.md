<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Roadmap

What is built is in the [feature catalogue](feature-catalog.md). This page is the other half: what was
weighed and declined, with the reason, and what remains open. Every `Microsoft.Extensions.*` package and
every BCL networking type was checked against the seam it would land on.

## Built in 2026-09, in the order it landed

1. **The host is the context.** `FathomContext` is an `IHost` over the configuration; `AddFathom()` binds the host's
   own `Fathom` section; the tree follows the configuration through one reconcile.
2. **Resilience at the exchange.** Retransmit as the framework's retry, breaker, deadline, in-flight and
   rate, cascading from the environment down; found on the way: `Retries` had been dead on both channels.
3. **Discovered targets.** A scope's `Discover` word over configuration, a hostname, a swept network.
4. **Telemetry at every layer.** The meter, the activity source, the health check, the readable
   `FathomPollStatus` folded up to `FathomContext.Status`; the breaker's state per target.
5. **The corpus follows its directories.** `SnmpMibSource`, `Mibs:Follow`, `Mibs:Settle`.
6. **The BCL networking pass.** One socket per address for a listener; informs acknowledged; AES-CFB through
   the framework; names resolved through discovery; communities per source network; the probe behind
   `Test-SnmpTarget`; log buffering; the Service sample.
7. **Scale, measured.** Twenty thousand targets: a discovered service composes in a second and reconciles
   in one; rows cost the framework's binder its quadratic child scan; dual-mode IPv6 sockets, receive
   buffers sized for the burst.

## Declined, with the reason

| Considered | Verdict | Why |
| --- | --- | --- |
| `HybridCache` for the USM engine cache | declined; `MemoryCache` with a sliding expiry instead | the entries are key material and must not be serialized; the cache needed eviction, not a second tier |
| `[OptionsValidator]` on the whole graph | declined for the recursive scope type; generated for the leaves | the generator emits a static walk and refuses a circular type; the walk is hand-written, the leaves are generated |
| A Fathom-shaped `IAsyncEnumerable` of measurements | declined | no exporter reads one; the BCL's `MeterListener` and `ActivityListener` are the in-process stream when one is wanted |
| Named options per configuration name (profiles, agents, receivers) | declined | each name needs a change-token source at build time, and the configuration's names are not known then |
| A log scope per exchange | declined | the activity is what the framework's loggers attach; the category path already names the node |
| `ExceptionSummarization` for `error.type` | declined | the tag stays the exception type per the OpenTelemetry convention; the summarizer's providers know HTTP and sockets, not SNMP |
| `ReceiveMessageFromAsync` to fix the multi-homed reply | declined | .NET can read the address a datagram arrived on but cannot choose the address a reply leaves from; the socket has to be the address |
| A wildcard catch-all socket beside the per-address set | declined | Windows refuses a specific-address bind beside a wildcard one |
| A network as a service-discovery provider | declined; discovery sweeps it itself | the framework's query grammar reads a service name as a URI and drops everything after a slash |
| `System.Formats.Asn1` for the codec | declined earlier; it is the tests' oracle | the codec is carried across from the earlier implementation unchanged |
| `SocketAsyncEventArgs` pooling | declined | the `ValueTask` receive is the same machinery underneath; the copy into the reply buffer is the cost, not the allocation |

## Open

- **A loopback alias that is not an interface address** (an alias in 127/8) is not served by a listener
  bound to the unspecified address, because the set is per address. Recorded, not hidden.
- **Rows at scale.** A configuration with tens of thousands of target rows binds in quadratic time in the
  framework's providers; the guidance is the discovered-service shape. No fix exists in the SDK's control.
- **The engine-id file lock in Wire** keeps its blocking, wall-clock backoff, argued in place.
- **The older how-to pages** are being brought to the rebuild's API page by page; a page that names a verb
  this reference does not list is one that has not been rewritten yet.

## Next

- [The feature catalogue](feature-catalog.md).
- [Architecture](architecture.md).
