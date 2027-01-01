<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# SNMP standards and implementation coverage

This reference maps protocol operations to the Fathom SDK. **C** marks a tested behavior.
**C\*** adds interoperability evidence from Net-SNMP 5.9.x in the lab. Each mark covers the
behavior described in that row. These checks do not certify an entire RFC.

For a worked example covering BER, table indexes, row creation and SNMPv3 discovery, see
[SNMP on the wire](https://schroeder247.github.io/fathom/articles/concepts/wire-and-protocol.html).

## Standards and implementation scope

| Standard | Subject | Implementation and limits |
|---|---|---|
| ITU-T X.690 | ASN.1 BER | `Fathom.Snmp.Asn`: definite-length-only BER reader/writer, low-tag identifiers, minimal OID encoding, minimal signed-integer emission, with `System.Formats.Asn1` as differential test oracle |
| 1155 / 1212 / 1215 / 2578 | SMI / SMIv1 / SMIv2 | the base types as C# structs (`Counter32`, `Gauge32`, `TimeTicks`, `IpAddress`, …); SMIv1 `OBJECT-TYPE` and `TRAP-TYPE` parsed alongside SMIv2 |
| 1157 | SNMPv1 | v1 message + PDU, community, the 6-value error-status set |
| 1901 | Community-based SNMPv2 (v2c) | v2c message wrapper (version 1) sharing `PduCodec` with v1 and v3 |
| 2579 | Textual Conventions | TC → BCL mapping (`DateAndTime`→`DateTimeOffset`, `MacAddress`→`PhysicalAddress`, …) |
| 2579 §2 | RowStatus, StorageType, TestAndIncr | SET validates the proposed row before committing. In SNMP-TARGET-MIB, both target tables enforce RFC 3413 required columns and active-row restrictions. An incomplete creation yields `notReady` for `createAndWait` and `inconsistentValue` for `createAndGo`. Completing a waiting row moves it to `notInService`. Other tables use generic RowStatus transitions without inferring required columns from prose. A manager cannot assign permanent or readOnly storage or change a protected StorageType. TestAndIncr checks the old value and advances it, wrapping to zero, in the same revision as the other bindings. |
| 2580 | Conformance Statements | OBJECT-GROUP, NOTIFICATION-GROUP, MODULE-COMPLIANCE (MANDATORY-GROUPS, GROUP) and AGENT-CAPABILITIES (INCLUDES) are read; groups and compliances are generated as interfaces the module client implements, and a device's `sysORTable` claims are `SnmpDeviceIdentity.Conformance`. A compliance's OBJECT refinements and a capabilities statement's VARIATIONs (SYNTAX, WRITE-SYNTAX, MIN-ACCESS/ACCESS) are `MibNode.Refinements` for the built-in index (its `refinements` column) and runtime-imported modules, and the objects a listed statement marks `not-implemented` are `SnmpDeviceIdentity.NotImplemented`. A target's polls leave those objects out by themselves (event 1037). |
| 2741 / 2742 | AgentX Protocol / AGENTX-MIB | master and subagent over loopback TCP (705) and Unix domain sockets (`Fathom.Snmp.AgentX`); serves `agentxGeneral`, `agentxConnectionTable`, `agentxSessionTable`, and `agentxRegistrationTable` (see AgentX section below) |
| 3411 | Architecture | `SnmpRequestContext` = the RFC 3411/3412 processing-model tuple |
| 3412 | Message Processing | v3 message envelopes (`V3Codec`, `TsmCodec`), msgID correlation, fresh msgID per built-in retry (§6.2) |
| 3413 | Applications | GET/GETNEXT/GETBULK/SET/notify semantics, walk termination; notification configuration MIBs (see Deliberate scope for Proxy Forwarder) |
| 3414 | USM | key localization, auth (HMAC), priv, **timeliness window**; key change (§5 `KeyChange`): `V3SnmpChannel.ChangeKeysAsync` writes `usmUserTable`'s own or other-user key-change columns, and `UsmEngine` takes a user's change of its own keys (`usmUserOwnAuthKeyChange`, `usmUserOwnPrivKeyChange`), held in memory. *Not implemented:* the rest of `usmUserTable` (cloning, row creation, reading it) |
| 3415 | VACM | view-based access control (`Vacm`, `VacmAgent`): groups, views with masks, grants selected by context, security model and level, `noSuchContext` (see Deliberate scope) |
| 3416 | SNMPv2 PDUs | the operation semantics + full error-status + exception values |
| 3417 | Transport Mappings | UDP substrate, message-size budget |
| 3418 | MIB for SNMP | the notification preamble objects (`sysUpTime.0`, `snmpTrapOID.0`) and AgentX-driven `sysORTable` (see Deliberate scope for `snmp` group counters, `snmpSetSerialNo`, and `authenticationFailure`) |
| 3419 | Transport Addresses | `TRANSPORT-ADDRESS-MIB` domains used by `agentxConnectionTable` and notification targets |
| 3430 | TCP Transport Mapping | `TcpSnmpListener` and `TcpSnmpExchange`: one kept connection per agent, each message framed by its own BER length, answered in order; every version and security model the UDP listener serves |
| 3584 | Coexistence | Fathom uses the v1/v2c community itself as the security name and the default context. It translates v2 error statuses for v1 (§4.4) and supports trap translation (§3). It does not implement the full community mapping table. |
| 3826 / 7860 | USM privacy and authentication | RFC 3826 defines AES-128-CFB. RFC 7860 adds SHA-224/256/384/512 authentication. Fathom also supports AES-192/256 with Blumenthal and Reeder key extensions for interoperability. |
| 4001 | INET-ADDRESS-MIB | `SnmpInetAddress` textual convention mapping (see SMI types below) |
| 5343 | Context engine discovery | a TSM message's context engine defaults to `localEngineID` (`0x8000000006`), which the agent reads as its own (`TsmCodec.LocalEngineId`); `ContextEngineIdAsync` reads `snmpEngineID.0` under it, and the snmpEngine group (RFC 3411 §5) is answered by `UsmEngine` and by `WithEngine(identity)` |
| 5590 / 5591 | Transport Subsystem / TSM | `TsmCodec`: security model 4, an empty `msgSecurityParameters`, the plaintext scoped PDU inside the protected transport; the agent hands the request's level to access control, and the response carries it back (`TlsTransportTests`). *Not implemented:* the `snmpTsmConfigurationUsePrefix` prefixes, and the TSM MIB's counters |
| 6347 / 6353 | TLS and DTLS | TLS uses `SslStream`. The optional `Fathom.Snmp.Dtls` package uses DTLS 1.2. Both support commands, notifications, certificate mapping and session statistics. See [TLS, DTLS and certificate tables](https://schroeder247.github.io/fathom/articles/how-to/snmpv3.html). |
| [9456](https://www.rfc-editor.org/rfc/rfc9456.html#section-2) | Updates to TLS transport | Partial support. TLS sessions require TLS 1.2 or 1.3. Fingerprints use SHA-256, SHA-384 or SHA-512. A wildcard identity requires a server pin. DTLS supports 1.2 only. |

---

## PDU operations (RFC 3416 §4.2 / RFC 3413 §3)

For GET, `ISnmpChannel` takes an `IReadOnlyList<SnmpObjectReference>` and returns an
`IAsyncEnumerable<SnmpVariableSample>`. SET takes an ordered list of `Varbind` values.
`SnmpAgent` handles incoming requests. Notification senders and receivers have separate interfaces.

| RFC clause | Operation | C# API | Conformance note | Status |
|---|---|---|---|---|
| §4.2.1 | GetRequest | `channel.GetAsync(objects)` | Pack bindings in order using a 1,472-byte target, reduced by the peer's `msgMaxSize` for USM when smaller. Retry a refused multi-binding GET with fewer bindings on `tooBig`. A successful response must match the requested bindings in order. Missing objects or instances in v2c/v3 use varbind exceptions. | **C\*** |
| §4.2.2 | GetNextRequest | `channel.GetNextAsync(objects)` or a v1 walk | returns the lexicographic successor. A walk ends on `endOfMibView` in v2c/v3 or `noSuchName` in v1 | **C\*** |
| §4.2.3 | GetBulkRequest | `channel.GetBulkAsync(objects, nonRepeaters, maxRepetitions)` or a walk on v2c and v3 (`SnmpTarget.MaxRepetitions` defaults to 25 per repeater); `SnmpAgent` answers it | non-repeaters processed once; repeaters iterated up to max-repetitions, each advancing by GETNEXT; the answer is positional, a repeater that has ended keeping `endOfMibView` in its slot of every later repetition, and the repetitions stop after the first in which every repeater has ended, so a large max-repetitions over an ended tree costs one repetition (`A_finished_repeater_keeps_its_place_in_every_later_repetition`, `A_getbulk_with_nothing_left_to_repeat_returns_at_once`); bindings are only ever dropped from the end, a non-repeater that does not fit ending the response there; v2c+ only | **C\*** |
| §4.2.4 | Response | (decoded automatically) | a refused operation can raise `SnmpErrorException` with `ErrorStatus` and `ErrorIndex`; a reply must be a Response PDU from the address asked, so a request reflected back is refused rather than read as NULL values; a reply that does not decode is `SnmpProtocolException` naming the target, never the decoder's own exception (`A_reply_that_cannot_be_decoded_is_a_protocol_failure_naming_the_target`) | **C** |
| §4.2.5 | SetRequest | `channel.SetAsync(bindings)` | `SnmpAgent` (over a `SnmpVariableSet` or `SnmpTwin`) validates all bindings against a single revision and publishes the changes together. An error tied to a binding carries its 1-based index. A request-wide error can carry index zero. SET echoes submitted bindings (RFC 3416 §4.2.5). Read the instance separately to observe a transition such as TestAndIncr or RowStatus. Enumerating the raw stream again can send a second SET. | **C\*** |
| §4.2.6 | SNMPv2-Trap | `SnmpNotifications.Trap(oid, sender)…SendAsync()` | fire-and-forget; RFC 3418 preamble auto-assembled | **C\*** |
| §4.2.7 | InformRequest | `SnmpNotifications.Inform(oid, sender)…SendAsync()` | Retries retain the PDU request-id. Built-in v3 retries refresh the outer message ID. An inform that cannot be acknowledged within budget gets an empty `tooBig` response if it fits, and is withheld from the application. | **C\*** |

**Walk** (`channel.WalkAsync(root)`) is GETBULK on v2c+ (RFC 3416 §4.2.3, the efficient table transport) with a
GETNEXT floor for v1 (RFC 1157), terminating on `endOfMibView`, on the `noSuchName` a v1 agent answers past the end
of its MIB (RFC 1157 §4.1.3), or the first OID leaving the subtree (RFC 3413 §3.1). An agent that answers an OID that does
not increase — the same one for ever, or one behind — ends the walk too, as a `SnmpProtocolException` after the rows
already read, so a looping agent is never read as a complete table (`A_walk_whose_oids_do_not_increase_ends_as_a_protocol_failure_after_the_rows_read`). Verified:
`BulkWalkTests.A_walk_costs_as_many_round_trips_as_the_version_allows` (one GETBULK round trip per twenty-five
successors on v2c and v3, one GETNEXT per object on v1), `ChannelTests.A_walk_follows_the_subtree_and_stops_at_its_edge`,
`AgentTests.A_walk_of_the_whole_set_terminates`; the debugger observes the walk PDU as `GetBulkRequest`. Verified by `HostilePeerTests.A_v1_walk_ends_on_the_noSuchName_that_marks_the_end_of_the_mib` for the v1 `noSuchName` ending.

### error-status (RFC 3416 §3) — the full set

`SnmpErrorException.ErrorStatus` carries the raw value; the message names it. The complete enumeration is
recognized: `noError(0) tooBig(1) noSuchName(2) badValue(3) readOnly(4) genErr(5) noAccess(6) wrongType(7)
wrongLength(8) wrongEncoding(9) wrongValue(10) noCreation(11) inconsistentValue(12) resourceUnavailable(13)
commitFailed(14) undoFailed(15) authorizationError(16) notWritable(17) inconsistentName(18)`. VACM write
denial uses `noAccess(6)` at the binding index; a request from an unknown group is DROPPED (no response —
`authorizationError(16)` is deliberately not emitted, matching agents that refuse to be oracles), documented
at `Vacm.cs`.

### Exception values (RFC 3416 §4.2.1–4.2.3)

The three response-varbind exceptions are context-specific NULL tags on the wire, mapped to `SmiType`
markers: `noSuchObject` = `0x80`, `noSuchInstance` = `0x81`, `endOfMibView` = `0x82` (`Asn.cs`
`AsnIdentifiers`). These are **v2c/v3 only** — a v1 agent signals the same conditions with `noSuchName`
error-status. Encode/decode round-trips them (`Codec.cs`, `Snmp.cs`).

### Version-correct agent signalling (RFC 1157 vs RFC 3416)

The built-in `SnmpAgent` honors the version's operation set exactly, because the wire forms differ:

| Condition | v1 (RFC 1157) | v2c/v3 (RFC 3416) |
|---|---|---|
| GET of an unimplemented object | `noSuchName(2)` error-status + index | `noSuchObject` in the varbind |
| GET of a missing instance | `noSuchName(2)` error-status + index | `noSuchInstance` in the varbind |
| GETNEXT past the end | `noSuchName(2)` error-status + index | `endOfMibView` in the varbind |
| GETBULK | rejected (`genErr`) — does not exist in v1 | processed, size-capped |
| Counter64 objects | invisible (RFC 3584 §4.2.2.1): GET → `noSuchName`, GETNEXT/walk skips them | served (tag 0x46) |
| GETBULK response too large | — | repetitions reduced to fit `MaxResponseSize` (§4.2.3) — GETBULK itself never answers `tooBig` |

**Not-accessible objects are never retrievable** (RFC 2578 §7.3). A GET of one answers `noSuchObject` —
§4.2.1's test is whether the name prefixes a variable "accessible by this request", and it does not — and a
GETNEXT/GETBULK traversal steps over it, so an index column is never offered mid-walk. This holds whatever
the served set contains; only objects the MIB describes are judged, since a `SnmpVariableSet` is also a simulator
and a proxy. The judgement lives in `SnmpAgent`; verified by
`HostileManagerTests.A_get_of_a_not_accessible_object_is_refused` and
`HostileManagerTests.A_walk_steps_over_a_not_accessible_object`.

The exception-value NULL tags (`0x80/0x81/0x82`) are never emitted on a v1 message, where they would be
malformed. Verified: `AgentTests` (noSuchObject vs noSuchInstance, v1 noSuchName, v1-GETBULK
genErr, two-phase SET writes-nothing-on-mismatch, GETBULK size cap).

### error-status translation for a v1 manager (RFC 3584 §4.4)

RFC 1157's enumeration stops at `genErr(5)`; everything above it arrived with RFC 3416. A bilingual agent
validates in the v2 vocabulary and must answer a v1 caller in v1's, so every error-status leaving on a v1
response passes through `SnmpErrorStatus.ToVersion1()`:

| RFC 3416 status | v1 |
|---|---|
| `noError(0)` … `genErr(5)` | unchanged — RFC 1157's own set |
| `noAccess(6)`, `noCreation(11)`, `authorizationError(16)`, `notWritable(17)`, `inconsistentName(18)` | `noSuchName(2)` |
| `wrongType(7)`, `wrongLength(8)`, `wrongEncoding(9)`, `wrongValue(10)`, `inconsistentValue(12)` | `badValue(3)` |
| `resourceUnavailable(13)`, `commitFailed(14)`, `undoFailed(15)` | `genErr(5)` |

The translation is applied by the **codec**, on the way to the wire, so it covers every response from every
agent — this SDK's, a decorator above one, or one a consumer writes. The two halves that need the *request*
— a v2 exception value or a Counter64 inside a noError v1 response becoming `noSuchName` + the first offending
index, and every v1 error response (tooBig included) echoing the request's varbinds "in identical form"
(RFC 1157 §4.1.2) — are applied by `VacmAgent` and `SnmpAgent` where each decides (`isV1` at the decision point), so a
third-party `ISnmpAgent` that composes them gets them too (`AgentTests`, `VacmTests`). An agent decides in RFC 3416's
vocabulary because that is the vocabulary it validates in; making each of them also remember the v1 dialect
is how one of them eventually does not. An out-of-view **GET** under v1 likewise answers `noSuchName(2)` with the binding index rather than
masking to `noSuchObject`, which is a context-specific NULL tag a v1 manager cannot decode. Verified:
`AgentTests.A_missing_object_is_noSuchObject_at_v2c_and_noSuchName_at_v1`,
`ErrorStatusTranslationTests.A_v2_error_status_folds_to_the_v1_status_RFC_3584_names`,
`HostileManagerTests.A_v1_set_answers_only_an_error_status_RFC_1157_names`, and
`VacmAgentTests.A_v1_read_by_a_group_with_no_read_view_is_noSuchName_naming_the_binding`; the translation itself is
`SnmpErrorStatus.ToVersion1()` (`SnmpException.cs`).

**Access control admits both community versions.** RFC 3584 §2.1 makes the community the security name for
v1 and v2c alike, so `Vacm.AddCommunity` maps it for both unless a security model is named explicitly.
Mapping v2c alone — the previous default — dropped every v1 request without a response, which reads to the
manager exactly like a wrong community.

---

## SNMPv3 / USM (RFC 3414)

| RFC clause | Concept | C# realization | Status |
|---|---|---|---|
| §2.6/A.2 | Key localization `Kul = H(Ku ‖ engineID ‖ Ku)` | `UsmCrypto.PasswordToKey` (RFC-vector-verified MD5/SHA1/SHA-2) | **C** |
| §3.1 | Authoritative engine boots/time in the response | `UsmEngine` stamps its own `_boots`/`EngineTime` | **C** |
| §3.2 (7) | **Timeliness window** (replay protection) | `UsmEngine.IsTimely`: boots must equal, `\|Δtime\| ≤ 150s`, boots ≠ 2³¹−1; else an **authNoPriv** authenticated `usmStatsNotInTimeWindows` Report (never encrypted — and never the data) | **C** |
| §3.2 steps 3→8, in order | The other USM Reports | step 5 `usmStatsUnsupportedSecLevels` (msgFlags claim auth or priv the user lacks; noAuthNoPriv), step 6 `usmStatsWrongDigests` (unauthenticated; for an authPriv message the class is unknown, so the reportable flag decides per RFC 3412 §7), step 8 `usmStatsDecryptionErrors` (authenticated payload that does not decrypt; request-id 0 per RFC 3412 §7.1). The codec never decrypts a message whose MAC did not verify (`V3Message.ScopedPdu` is absent). Counters are live per engine (`UsmEngine.Stats`); msgMaxSize is clamped to RFC 3412 §6.3's 484 floor; in `UsmEngine` / `V3Codec`, msgSecurityModel ≠ 3 is discarded (TSM listeners handle model 4 via `TsmCodec`) | **C** |
| §2.2 | snmpEngineID and snmpEngineBoots in non-volatile storage | `SnmpEngineIdentity.FromFile` — reads, increments and writes both at startup; the counter latches at 2³¹−1 rather than wrapping. An agent or receiver given a fixed `EngineId` counts its starts too, in `EngineIdFile` when that is given and in the engine's own file under the process's state directory otherwise, and one that cannot keep the count does not start (`An_agent_with_a_configured_engine_id_counts_its_starts`). `SnmpEngineIdentity.Create` mints an RFC 3411 §5 ID (enterprise number, format 5, 16 random octets). snmpEngineTime is the identity's, one clock however many senders speak for it (`Senders_under_one_engine_identity_tell_one_engine_time`) | **C** |
| §4 | Engine-ID discovery | empty or WRONG engineID → `usmStatsUnknownEngineIDs` Report → localize; known engine + unknown user → `usmStatsUnknownUserNames` Report (surfaced as `SnmpAuthenticationException`). The unauthenticated discovery Report teaches the **engine ID only**: an auth user starts at boots = time = 0 and adopts the clock from the authenticated `usmStatsNotInTimeWindows` Report; an `usmStatsUnknownEngineIDs` Report against a cached engine evicts the entry and rediscovers once (a re-provisioned agent) | **C\*** |
| §3.2 (7b) | Non-authoritative timeliness | the CLIENT also rejects authenticated replies/reports whose engine clock runs backwards (boots below known, or stale time beyond the 150 s window) — replay protection both directions — and adopts forward-moving clocks from authenticated replies (latestReceivedEngineTime). Credential-failure Reports (unknownUserNames, wrongDigests, unsupportedSecLevels, decryptionErrors) surface as `SnmpAuthenticationException` naming the counter. A reply that fails authentication is discarded and the request waits on for one that authenticates (RFC 3414 §3.2 step 6), so a forger who sees the message-id cannot fail the poll; the clock is adopted only after the reply's engine ID is checked; an error-status reply is held to RFC 3412 §7.2 step 12b like any other, so an encrypted SET refused in cleartext is a downgrade; a Report outside the usmStats counters is raised naming its counter (`A_forged_reply_that_does_not_authenticate_is_discarded_and_the_genuine_one_is_read`) | **C** |
| HMAC | Auth (truncated HMAC) | `UsmCrypto` MD5/SHA1/SHA-224/256/384/512 (RFC 7860; SHA-224 by an internal `Sha224`, the BCL shipping none) | **C\*** |
| RFC 3826 | Privacy | AES-128/192/256-CFB (IV = boots‖time‖salt per RFC 3826; 192/256 keys extended per draft-blumenthal-aes-usm-04 — Blumenthal Hash-append or Reeder re-localization, pinned to cross-implementation vectors) and CBC-DES (IV = pre-IV⊕salt per RFC 3414 §8.1.1.1; the salt itself is a random-start 64-bit counter rather than the RFC's boots‖integer construction — interop-safe, the salt travels in msgPrivacyParameters) | **C\*** |

Discovery → localize → authenticated+encrypted read is verified end to end against net-snmp
(`LabTests.A_v3_agent_answers_an_authPriv_read_and_refuses_the_wrong_passphrase`, against the lab's net-snmp
agents; `V3ChannelTests.A_wrong_passphrase_cannot_read` in process), and — the fix this document's scrutiny
produced — a stale authenticated request is refused as not-timely, the window decided on `TimeProvider` in
`UsmEngine` (verified by `TimelinessWindowTests.A_captured_request_replayed_outside_the_window_is_refused` and
`TimelinessWindowTests.A_replay_inside_the_window_is_still_answered`). A subtle correctness point: the engine
key cache is keyed by **(endpoint, user)** because localized keys are per-user — keying by endpoint alone
leaked one user's keys to another (found by the integration wrong-password test).

---

## The processing-model tuple (RFC 3411 / 3412)

RFC 3412's `processPdu` hands the application the security and dispatch facts. Fathom makes that tuple a
first-class type, `SnmpRequestContext`, instead of smuggling identity through the community string:

| RFC 3411/3412 field | `SnmpRequestContext` member | Note |
|---|---|---|
| securityModel | `SecurityModel` | 1=v1, 2=v2c, 3=USM, 4=TSM (RFC 5591) |
| securityName | `SecurityName` | the community (v1/v2c), USM user name or mapped TSM principal (v3) |
| securityLevel | `SecurityLevel` | noAuthNoPriv / authNoPriv / authPriv |
| contextName | `ContextName` | from the v3 scoped PDU; empty default for v1/v2c |
| maxSizeResponseScopedPDU | `MaxResponseSize` | the sender's msgMaxSize budget |
| (VACM read view) | `ReadView` | RFC 3415 access control applied **in the traversal**, so GETNEXT/GETBULK skip out-of-view objects rather than terminating |

---

## SMI types (RFC 2578 / 2579)

The base SMI types are C# structs with wire ⇄ CLR conversions; textual conventions map to the natural BCL
type. This is "the MIB is the type system" at the value level.

| RFC 2578 type | C# | RFC 2579 TC | C# |
|---|---|---|---|
| INTEGER / Integer32 | `Integer32` / `int` | DisplayString / SnmpAdminString | `string` (UTF-8; NVT ASCII in RFC 2579, UTF-8 in RFC 3411) |
| Counter32 | `Counter32` (wrap-safe `DeltaFrom`) | DateAndTime | `DateTimeOffset` |
| Gauge32 / Unsigned32 | `Gauge32` / `Unsigned32` | MacAddress / PhysAddress | `PhysicalAddress` |
| Counter64 | `Counter64` | TruthValue | `bool` |
| TimeTicks | `TimeTicks` → `TimeSpan` | BITS | a generated `[Flags]` enum (bit 0 = the first octet's high-order bit, RFC 3417 §8(3)); `BitArray` |
| IpAddress | `IpAddress` → `IPAddress` | RowStatus, InetAddressType… | enums |
| OBJECT IDENTIFIER | `Oid` | InetAddress (RFC 4001) | `SnmpInetAddress`: the octets, read as an `IPAddress` (an IPv6 zone its `ScopeId`), a `Zone` or a `Host`; `InetAddressIPv4`/`IPv6` are `IPAddress` |
| OCTET STRING | `byte[]` | — | — |

`SnmpValue.As<T>()` is the single conversion source of truth; each branch defers to the explicit operator
that owns that conversion, and `ConvertTo(Type)` — the door the reflective typed-class binder needs, having
no type parameter to pass — binds to `As<T>` once per target type, so the two cannot drift. Typed getters
and the generator go through `As<T>`, which allocates nothing: the type parameter is a compile-time
constant, so the runtime deletes the branches it does not take. APPLICATION-tagged SMI types (Counter/Gauge/TimeTicks/IpAddress) carry their RFC 2578 tags on the
wire, handled in `Codec.cs` / `Snmp.cs`.

---

## Transport (RFC 3417)

`UdpSnmpExchange` matches replies by endpoint and identifier, using the PDU request ID for v1/v2c
and the outer `msgID` for v3. [RFC 3417 §3.2](https://www.rfc-editor.org/rfc/rfc3417.html#section-3.2)
requires receivers to handle 484 octets and recommends 1,472. Fathom caps community and
unauthenticated USM responses at 1,472 bytes. The v3 peer's advertised limit can reduce the
available space. `SnmpRequestContext.MaxResponseSize` gives the responder the budget remaining
for bindings after envelope overhead.

---

## Notifications (RFC 3416 §4.2.6-7, RFC 3418)

`SnmpNotifications.Trap(oid)` / `Inform(oid)` auto-assemble the RFC 3418 preamble — `sysUpTime.0`
(`1.3.6.1.2.1.1.3.0`) then `snmpTrapOID.0` (`1.3.6.1.6.3.1.1.4.1.0`) — so callers name the event, never the
wire layout. A trap needs no response. Informs are available in v2c and v3. The normal sender can
retry an unanswered inform up to `SnmpTarget.Retries` times, retaining the PDU request ID.
Built-in v3 retries use a fresh outer `msgID` ([RFC 3412 §6.2](https://www.rfc-editor.org/rfc/rfc3412.html#section-6.2)).
A missing acknowledgement can mean the response was lost after delivery. Receivers should allow
for duplicates. A negative result can also mean that the receiver returned an error. See
`SocketSetTests.An_inform_nobody_acknowledges_is_retransmitted_and_then_reported_false`,
`SocketSetTests.An_inform_is_acknowledged_so_the_sender_knows_it_arrived`; and against net-snmp in the lab
(`LabTests.Net_snmp_traps_and_informs_arrive_at_the_receiver_and_the_inform_is_acknowledged`): our receiver
decodes a `snmptrap`-sent trap and acknowledges a `snmpinform`-sent inform.

A received notification carries the instant it arrived (`SnmpNotification.ReceivedAt`), stamped once where
the datagram is decoded. The RFCs place no reception timestamp on the wire — RFC 1157 §4.1.6's `time-stamp`
is the *sender's* uptime at the event, which Fathom keeps as `SnmpNotification.Uptime` (and, for a translated
v1 trap, `V1Fields.Timestamp`) — so `ReceivedAt` is the manager-side fact and is never presented as the
agent's clock. A notification's source address is matched against the registered targets to name the sender;
a trap leaves an ephemeral port, so the match is on address rather than on the agent port.

---

## Deliberate scope (what Fathom does not claim)

- **Each security model is its own engine's.** A listener with no USM engine answers v1 and v2c only: a datagram
  whose version field says 3 is discarded unread (RFC 3412 §6: an SNMPv3 message uses the v3 security-model envelope —
  USM or TSM — never a community message), and the community codec refuses one (`A_v3_labelled_community_message_is_dropped_by_a_listener_with_no_engine`).
  It once reached the agent as an already-authenticated USM principal named by its community string.

- **The built-in agent serves v1/v2c/v3 with version-correct signalling** (see the table above), and its
  write policy is exactly what the MIB states: a SET of an object whose MAX-ACCESS is not `read-write` or
  `read-create` answers `notWritable(17)` (judged before `wrongType`, in the RFC's precedence — the judgement
  is `SnmpAgent`'s; `AgentTests.A_set_of_a_read_only_object_is_refused_as_notWritable`,
  `A_set_of_an_unknown_object_is_refused` and `A_write_is_refused_when_no_write_view_was_granted` pin the
  refusals), and a value of another type than the object carries answers `wrongType(7)`
  (`A_set_of_the_wrong_type_is_refused_as_wrongType`). The access rule is judged **only where the MIB
  describes the object**: a `SnmpVariableSet`-backed agent is also a simulator and a proxy that legitimately
  holds objects no compiled MIB names, and those stay writable — but never with a value of another type than
  they hold. Numeric constraints and octet lengths (including alternatives) are checked where available.
  Violations yield `wrongValue` or `wrongLength`. An invalid instance index in the two SNMP-TARGET-MIB
  tables can yield `noCreation`. A missing object otherwise needs a creatable row in the same SET.
- **Response sizing.** The budget is the size of the encoded message,
  envelope and USM parameters included, not of its bindings alone, and never more than this host can send in one
  datagram (`No_msgMaxSize_is_exceeded_at_any_size_under_the_widest_envelope`). GETBULK truncates repetitions to fit
  (§4.2.3, never `tooBig`); GET/GETNEXT/SET answer the §4.2.1/§4.2.5 alternate response — error-status `tooBig`,
  index 0, an EMPTY varbind list at v2c and v3, the request's own bindings at v1 (RFC 1157 §4.1.2) — when the
  response would exceed it (a SET is size-checked BEFORE the commit, so a tooBig answer never leaves the store
  half-written: `A_set_whose_answer_would_not_fit_is_tooBig_and_writes_nothing`).
- **VACM (RFC 3415 §3.2 and §4)** maps a community, USM user or TSM principal to a group.
  Read and write views include or exclude subtrees. The longest matching prefix wins. **Several
  communities really do map to different groups** — the com2sec half of the model, which was implemented but
  unreachable until a principal VACM has mapped became *vetted* (`SnmpRequestContext.PrincipalVetted`), the
  same rule that has always let a USM-vetted v3 principal past a responder's community check. A responder
  configured with `community: null` under a VACM therefore serves exactly the communities VACM declares, and
  no others. A principal VACM maps to a group
  that was granted no view of the kind an operation needs (RFC 3415's `noSuchView`, or `noAccessEntry` for a group
  granted nothing) is answered `authorizationError`, index 0 (RFC 3413 §3.2 (5)); at v1, which has no such status,
  `noSuchName` naming the binding. An unknown principal is still dropped unanswered.
  **Access selection is RFC 3415 §4's** (`VacmAccessSelectionTests`): a group's grants differ by context
  (exact or prefix), security model (or any) and least security level, and a request is served by the grant
  that fits it best — its own model before any, an exact context before a prefix, a longer prefix before a
  shorter, a higher level before a lower. A v3 request in a context the agent does not serve (the default, every
  exact grant's, and those `AddContext` declares — the `vacmContextTable`) is `noSuchContext`: counted in
  `Vacm.UnknownContexts` and answered with a Report of `snmpUnknownContexts.0` (RFC 3413 §3.2(5)). **View families
  carry masks** (`vacmViewTreeFamilyMask`): a cleared bit leaves that arc a wildcard, and between families of one
  length the lexicographically greater subtree decides.
  **The notify view is enforced on the sending path** (`VacmNotifyViewTests`): `sender.WithVacm(vacm)` sends a
  notification to a target only when its `snmpTrapOID` and every varbind lie in the notify view of the target's
  principal (RFC 3413 §3.3 step 3), and answers `false` otherwise.
  **Notification configuration (RFC 3413 §4–§7)**: `SnmpNotifyConfiguration` is the `snmpNotifyTable` (tag, trap or
  inform) and the filter profiles; `Senders(factory, targets)` is the notification originator (§3.3), selecting each
  target whose `Tags` hold an entry's tag and sending through its filter (§6; `NotifyConfigurationTests`), and
  `ToVarbinds(targets)` serves SNMP-TARGET-MIB's address and parameter tables and SNMP-NOTIFICATION-MIB's tables
  read-only, or `ServeOn(agent, targets)` serves them writable: the configuration then reads the rows the agent holds,
  so a manager creates, changes and destroys targets, parameters, entries and filter profiles by SET, RowStatus and
  StorageType applied (`ServedConfigurationTests`).
  NOT implemented: the VACM MIB itself
  (the `vacm*` tables) is not served, and v1/v2c requests are always in the default context (RFC 3584's
  community-to-context mapping is not modelled).
- **Predicate views are a Fathom extension, above RFC 3415, not a reading of it.** A view may carry
  predicates (`AddView("ops", oid => …)`, or over MIB metadata, `AddView("writables", mib, node => …)`)
  alongside its vacmViewTreeFamily subtree rules. They express selections the table cannot — "every object
  declared read-write" is scattered across the tree — and are evaluated per request, so they also cover OIDs
  no MIB module enumerates. **The RFC rule keeps priority:** the longest matching subtree still decides wherever
  one matches, so an explicit exclusion is absolute and a predicate only speaks for OIDs no subtree rule
  covers. A view with no predicates behaves exactly as RFC 3415 specifies. The cost is that a predicate has
  **no vacmViewTreeFamilyTable row** — nothing is lost today, since Fathom does not serve the VACM MIB, but a
  view built from predicates could not be published through it if we ever did. Subtree rules therefore stay
  the default shape, and a predicate is the answer when a subtree genuinely cannot say it.
- **Notifications at every version.** v1 traps are sent and received through the RFC 3584 §3.1/§3.2
  translation (a received trap's `snmpTrapCommunity.0` carries `***`, never the community). A notification carrying
  a Counter64 cannot be translated (§3.2 (6)) and is refused before anything is sent; a v1 trap's agent-addr is the
  address the trap leaves from, or `snmpTrapAddress.0` when the notification names where it began (§3.2 (2)). v3 traps and
  informs are sent by `V3SnmpNotificationSender` and received by a `UdpSnmpNotificationReceiver` with a
  `UsmEngine`: a trap under its sender's engine (RFC 3414 §1.5.1, keys derived for the engine ID it names,
  timeliness per RFC 3414 §3.2 step 7b against the learned sender clock), an inform under the receiver's
  (discovery, a v3 Response as the acknowledgement). A response echoes the request's `contextEngineID`.
- **The agent's own managed objects.** Per-object write policy from MAX-ACCESS (above) and VACM per principal. Rows of a
  table with a RowStatus column are created and destroyed through it (RFC 2579 §2, above).
- **Limits of protocol and management MIB support.**
  - **RFC 5592** (SSH Transport Model for SNMP / `SNMP-SSH-TM-MIB`): not implemented.
  - **RFC 9147** (DTLS 1.3) is outside the current implementation. `Fathom.Snmp.Dtls` uses DTLS 1.2 (RFC 6347).
  - **RFC 3418** `snmp` group counters (`snmpInPkts`, `snmpInBadVersions`, `snmpInBadCommunityNames`, `snmpInASNParseErrs`, `snmpEnableAuthenTraps`, etc.), `snmpSetSerialNo.0`, and automatic `coldStart`/`warmStart`/`authenticationFailure` notifications: not implemented.
  - **RFC 3412** `snmpMPDStats` (`snmpUnknownSecurityModels`, `snmpInvalidMsgs`, `snmpUnknownPDUHandlers`): not counted or served.
  - **RFC 3413** Proxy Forwarder and `SNMP-PROXY-MIB` (`snmpProxyTable`): not implemented.
  - **RFC 3414** `usmUserTable` cloning, row creation, and reading; `usmStats` is exposed in-process via `UsmEngine.Stats` rather than served over SNMP.
  - **RFC 3415** VACM MIB (`vacm*` tables): not served.
  - **RFC 3584** `SNMP-COMMUNITY-MIB` and community-to-context mapping: not implemented.

**Local USM policy.** `UsmEngine` also enforces the security level provisioned for a user.
A command request below that level can receive `authorizationError(16)` with index 0.

---

## AgentX (RFC 2741 / 2742)

Master and subagent (`Fathom.Snmp.AgentX`), over loopback TCP and Unix-domain stream sockets (§8), in either byte order (§6.1):
the master answers in the order of the PDU it answers and starts PDUs in the order a session opened in.

- *Master* (§7.1, §7.2). Open, Close, Register and Unregister (range registrations expanded, up to 4096 subtrees;
  `duplicateRegistration` for the same subtrees at the same priority in one context), IndexAllocate and
  IndexDeallocate (specific, `NEW_INDEX` never reused since start, `ANY_INDEX`; all or nothing), AddAgentCaps and
  RemoveAgentCaps (sysORTable and sysORLastChange, RFC 3418, in each context a subagent advertised in), Notify
  (the sysUpTime.0/snmpTrapOID.0 preamble checked, the notification published and sent on to named managers), Ping.
- *Dispatch.* By §7.1.4.1's authority: the most specific registration containing an OID, then the lowest priority
  value, then the earlier registration (a tie only overlapping ranges make, which the RFC leaves open). GETNEXT and
  GETBULK cross regions as §7.2.5.3 continues them. GETBULK is sent as one GetBulk per region per column, with
  `max_repetitions` lowered to what the response could carry. SET is TestSet, CommitSet, UndoSet and CleanupSet
  across every part of the request, one SET at a time (§7.2.4–7.2.5). A subagent that does not answer in time is `genErr`
  at its first binding (§7.2.5.1), and three in a row close its session with `reasonTimeouts`. AgentX-specific
  errors reach a manager as `genErr`.
- *Access.* AgentX carries no principal (§9), so the master applies the request's VACM read view to what subagents
  return, a GETNEXT stepping over what the view excludes, and its write view to what it would send them. v1 is
  answered per RFC 3584 (a Counter64 stepped over, an exception value as `noSuchName`, superseding RFC 2741's reference to RFC 2089).
- *Subagent.* Answers Get, GetNext and GetBulk within each SearchRange's end (§7.2.3), and TestSet, CommitSet,
  UndoSet and CleanupSet (§7.2.4, state transitions in §7.3.1). TestSet stages the twin change through the agent's validation and access checks.
  CommitSet publishes it only if the instances it was judged by still hold the same values; other updates do not block it. UndoSet restores changed instances, preserving unrelated
  later writes, and reports `undoFailed` on a conflicting later update. CleanupSet discards pending work. An adapter
  without staging support refuses writes with `notWritable`. A distributed commit can be visible at one participant
  before the others complete. Answers `notOpen` for another session and `parseError` for a payload it cannot read;
  re-opens and re-registers after a Close or a lost connection.
- *AgentX MIB (RFC 2742).* The master serves `agentxGeneral`, `agentxConnectionTable` (TDomain per RFC 3419),
  `agentxSessionTable` and `agentxRegistrationTable` in the default context. `agentxSessionAdminStatus` is writable:
  `down(2)` closes the session with `reasonByManager` at cleanup after a successful commit.
- *Held to net-snmp 5.9.x* in the lab (`AgentXLabTests`): snmpd's master serving a Fathom subagent's subtree, and
  `snmpd -X` registering regions with Fathom's master, including instance registrations.
- *Not implemented:* the master does not order concurrent SETs per session beyond one at a time overall; a range
  wider than 4096 subtrees is `requestDenied`; an IpAddress index is allocated only by value.
