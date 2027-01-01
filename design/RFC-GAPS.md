<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# RFC gaps, ranked

*2026-12-14. Internal. The ranked work list behind the next phase. `docs/RFC-CONFORMANCE.md` is the public account
of what is implemented; this page orders what is not, by what it blocks.*

Weight is what the gap blocks: **High** blocks a feature the plan depends on or a whole class of device, **Medium**
blocks a deployment some users need, **Low** is completeness.

| Rank | Gap | RFC | Weight | What it blocks | Native shape to reach for |
| ---: | --- | --- | --- | --- | --- |
| 1 | ~~Conformance clauses are not parsed~~ Done (PRs 9–11): OBJECTS, NOTIFICATIONS, MANDATORY-GROUPS, GROUP, INCLUDES. Refinements and VARIATION parsed (PR 20; `MibNode.Refinements`, `SnmpDeviceIdentity.NotImplemented`). polls skip not-implemented objects. The built-in index carries refinements too (PR 23) | 2580 §3–§6 | Low | MIBs as interfaces (`Implements<T>`), compliance checks | Generated interfaces; interface inheritance for MANDATORY-GROUPS |
| 2 | ~~RowStatus lifecycle~~ Done (PR 12): createAndGo, createAndWait, active, notInService, destroy; `noCreation`, `inconsistentValue` | 2579 §2, 3416 §4.2.5 | High | Every writable table: creating a row through SET | A row state machine over the variable set, committed as one SET |
| 3 | ~~VACM access selection~~ Done (PR 13): contextName (`noSuchContext`), securityModel and securityLevel dimensions, view masks | 3415 §3.2, §2.5 | High | A multi-tenant agent; least-privilege v3 | `FrozenDictionary` keyed by the access tuple; masks as a span compare |
| 4 | ~~Notify view not enforced~~ Done (PR 13): on outgoing notifications | 3413 §3.3, 3415 | Medium | Filtering what a receiver may see | A sender decorator over `ISnmpNotificationSender` |
| 5 | ~~Notification configuration MIBs~~ Done (PR 22): `SnmpNotifyConfiguration` (tags, trap or inform, filter profiles), served read-only; writable with `ServeOn` (PR 25), the configuration reading the agent's rows | 3413 §4–§7 | Medium | Configuring trap destinations over SNMP; filter profiles | The options graph, served as those tables |
| 6 | ~~Transport Security Model over TLS/TCP~~ Done (PR 14 commands, PR 15 notifications; PR 20 the snmpTlstmSession counters). The cert-to-TSN table served read-only (PR 24), writable with `ServeOn` (PR 25); the params and addr tables as `SnmpTlsTargetMap` (PR 26). *(Note: OS-negotiated TLS 1.3 works via `SslStream`, but full RFC 9456 hardening — rejecting SHA-1 fingerprints and explicit TLS 1.2+ floor — remains open.)* | 5590, 5591, 6353, 9456 (partial) | Medium | Certificate-based v3 without USM keys | `SslStream` over `NetworkStream`; `X509Certificate2` fingerprints map to securityName |
| 7 | ~~USM MIB key change~~ Done (PR 16): `KeyChange` both sides; left: `usmUserTable` cloning and row creation | 3414 §5 | Medium | Rotating v3 keys over SNMP | `IncrementalHash`, the existing `UsmCrypto` key path |
| 8 | ~~DTLS 1.2 transport~~ Done (PR 18): `Fathom.Snmp.Dtls`, a separate optional package on BouncyCastle (Thomas, 2026-12-15); the Core package does not depend on BouncyCastle. Notifications over DTLS: done (PR 19) | 6353 §5, 6347 | Medium | v3 over UDP with certificates | `Fathom.Snmp.Dtls` over BouncyCastle DTLS 1.2 |
| 9 | ~~Context engine ID discovery~~ Done (PR 21): `ContextEngineIdAsync`; the snmpEngine group served by `UsmEngine` and `WithEngine` | 5343 | Low | Reaching a context through a proxy without knowing its engine | One extra GET of `snmpEngineID.0` in the `localEngineID` context |
| 10 | ~~TCP transport mapping~~ Done (PR 17) | 3430 | Low | SNMP over TCP (rare outside TLS) | The same stream substrate TSM needs |
| 11 | ~~`TestAndIncr` and `StorageType` semantics~~ Done (PR 12) | 2579 | Low | Advisory locking and persistence of rows | Fall out of the RowStatus work |
| 12 | ~~HMAC-SHA-224 auth~~ Done (PR 27; Thomas chose to build it, 2026-12-18) | 7860 | Low | One rarely used auth protocol | Not in the BCL: an internal `Sha224` under `UsmDigest`, verified against FIPS 180-4 and RFC 4231 vectors |
| 13 | DTLS 1.3 and [RFC 9456](https://www.rfc-editor.org/rfc/rfc9456.html#section-2) | 9147, 9456 | Medium | Newer DTLS support and current TLS transport requirements | Track DTLS 1.3 separately from enforcing the minimum TLS version and disallowing SHA-1 fingerprints. |
| 14 | SSH Transport Model (`SNMP-SSH-TM-MIB`) | 5592 | Low | SNMPv3 over SSH on ports 5161/5162 | No SSH transport ships today. |

## Order of work

1. **Rank 1** goes with the MIB-interfaces workstream: the clause parser is its first commit.
2. **Ranks 2 and 11** are one piece of work, the agent's write path, and land together.
3. **Ranks 3 and 4** are one piece of work, VACM completed, and land together.
4. **Ranks 6, 10 and 8** are the transport-security track: TSM first, which needs a stream transport (rank 10 falls out),
   then DTLS behind the same transport interface when there is an acceptable implementation.
5. **Ranks 5, 7 and 9** follow as demand shows up.
