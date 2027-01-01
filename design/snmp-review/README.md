<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Fathom SDK and SNMP review

These are the original findings for `43322da`. See the [fixes and verification](fix-results.md) for the current branch. The regression cases now run with the regular suite.

The [SDK consumer review](consumer/README.md) covers target identity, host lifetime and getting started.
The [security regression report](controls/README.md) records the selected defensive checks, their
coverage and the commands to repeat them. Those checks are included in the solution totals.

**Keep the current C# entry points. Fix how operations cross them before stabilizing the API.** A standalone consumer installed the packed SDK, loaded YAML, resolved a device and read a typed `sysName` on both target frameworks. That is the right complexity for the usual case. The significant problems appear when a caller changes one option, writes several values, or relies on a protocol phase having exactly the effect its name promises.

| Priority | Decision | Evidence |
|---|---|---|
| High | Preserve the configured path and policies when a shell opens a channel. | [Three operations changed the source IP](#1-one-device-can-use-different-network-settings). |
| High | Give all writers one atomic change to the twin. | [Two managers won the same serial and a partial read caused a partial write](#2-one-set-can-be-observed-or-applied-in-pieces). |
| High | Stage AgentX changes until commit. | [An abandoned test permanently advanced a serial](#3-agentx-testset-changes-live-state). |
| High | Enforce MIB constraints and table rules on writable agents. | [Six invalid state transitions or values](#4-the-agent-accepts-values-and-rows-the-mib-forbids). |
| High | Bound TLS replies and check inform size before delivery. | [526-octet GET response and 571-octet inform acknowledgement for a 484-octet peer](#5-tsm-replies-can-exceed-msgmaxsize). |
| Medium | Correct OID and length boundaries, CLR date conversion, GETBULK limits and cancellation. | [Implementation details and independent controls](#6-ber-rejects-legal-oids-and-definite-lengths). |
| Advisory | Separate retransmitted PDUs from v3 message identity and clarify what a SET returns. | [Retry policy](#9-v3-retries-reuse-the-message-id) and [SDK contract](#what-the-sdk-should-promise). |

See the [test record](results.md) for commands and counts, [standards map](standards.md) for the reviewed clauses and exclusions, and [RFC index](rfc-index.tsv) for the wider reference search. A failed assertion here is a reproducible disagreement with a specific expectation. Several assertions exercise the same defect. Some expectations come from the SDK contract or an RFC recommendation.

**Scope.** I inventoried all 22 product projects, 332 tracked product C# files (75,085 lines) and 311 tracked C# test files. I built the solution and ran all 20 test projects. The deepest manual checks followed the public consumer paths, request processing, SET, AgentX, notifications, SMI and BER. The [package review](#package-boundaries) covers the remaining dependencies and their integration boundaries. Manual review was selective. I did not verify every line of every file.

## 1. One device can use different network settings

With the same YAML, `review.Exchange.Bind = 127.0.0.2` and a read-only Net-SNMP agent on `127.0.0.1`, all six operations reached the fixture. The server logged these source addresses in [the consumer test](shell-bind.sh).

| Caller | Observed source | Result |
|---|---|---|
| Packaged C# SDK, `host.Environments.Targets["fixture"].GetAsync(SnmpV2Mib.SysName)`, .NET 10 and 11 | `127.0.0.2` on both | As configured |
| CLI `get fixture sysName` | `127.0.0.2` | As configured |
| Same CLI command with `--retries 1` | `127.0.0.1` | Lost bind |
| CLI `get fixture sysName --next` | `127.0.0.1` | Lost bind |
| PowerShell `Get-SnmpValue -Target fixture -Object sysName` | `127.0.0.1` | Lost bind |

This can make a working target unreachable on a multi-homed host. The [environment tree](../../src/Fathom.Snmp.Environment/FathomServiceCollectionExtensions.cs#L158) passes the target, path and resilience settings. [CLI overrides](../../src/Fathom.Snmp.Cli/CliReach.cs#L441), [single-step reads](../../src/Fathom.Snmp.Cli/CliVerbs.cs#L57) and [PowerShell](../../src/Fathom.Snmp.PowerShell/SnmpCmdlets.cs#L806) reduce that information to a `SnmpTarget` and call `Create(target)`. [Substrate](../../src/Fathom.Snmp.Hosting/SnmpChannelFactory.cs#L77) selects the shared exchange for a null path. [SnmpEngine](../../src/Fathom.Snmp.Core/SnmpEngine.cs#L114) defaults missing resilience to `None`. Retries and timeout live on the target itself. Losing named policies, deadlines or rate limits is a source-level consequence to test separately. The fixture measures bind only.

**Change.** Resolve a configured target once. Keep the qualified path, effective `SnmpTarget` and `FathomTargetResilience` together through overrides. Use the tree directly for normal reads and the same factory path for one-step PDUs, writes and overrides. Keep the raw address overload for ad hoc devices. Re-resolving by short name alone fails for duplicate names in different scopes.

[The factory assigns disposal to its caller](../../src/Fathom.Snmp.Core/ISnmpChannelFactory.cs#L18). Several [PowerShell read delegates](../../src/Fathom.Snmp.PowerShell/SnmpCmdlets.cs#L809) return an enumerable after creating a channel without retaining an owner. Wrap enumeration in `await using` for channels the adapter creates. Borrow tree-owned channels for their existing lifetime. A counting decorator should see one disposal on success, cancellation, failure and early stop. The built-in channel shares sockets, so this observation alone does not demonstrate a socket leak.

## 2. One SET can be observed or applied in pieces

**Two independent reproductions.** In [the contention check](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L62), two legitimate requests have different request IDs, the same `TestAndIncr` value of 5, and a second binding. A bounded barrier in the write view permits both to finish the first comparison before either writes. Both report `noError`. Exactly one should succeed and the other should receive `inconsistentValue` at binding 1. A sequential stale write is correctly rejected. In [the direct twin check](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L88), consuming only `FirstAsync` of a two-binding SET changes the name and leaves the location at `west`. The request was for `east`.

[SnmpAgent.Set](../../src/Fathom.Snmp.Core/SnmpAgent.cs#L391) validates first and [writes later](../../src/Fathom.Snmp.Core/SnmpAgent.cs#L454) without excluding an intervening writer. The [twin](../../src/Fathom.Snmp.Core/SnmpTwin.cs#L82) updates the values and the sorted key list separately. Its [direct SET](../../src/Fathom.Snmp.Core/SnmpTwin.cs#L216) yields after each individual write. The ordinary wrong-type rollback control passes. Serial comparison and publication need to be indivisible under concurrent use too. See [RFC 3416 §4.2.5](https://www.rfc-editor.org/rfc/rfc3416.html#section-4.2.5), [TestAndIncr in RFC 2579 §2](https://www.rfc-editor.org/rfc/rfc2579.html#section-2) and [ISnmpWritable](../../src/Fathom.Snmp.Core/ISnmpWritable.cs#L20).

**Change.** Put the consistency boundary in the twin, which all agents and direct writers share. Validate against one revision, prepare values and row membership, and publish the entire change once. A short lock with a consistent reader snapshot or a versioned immutable state can do this. On a revision conflict revalidate the serial and row rules. Keep external callbacks, asynchronous work and yielding outside the lock. Produce the results from the committed operation before yielding the first item. Test reads during commit, mixed direct and agent writers, cancellation before publication and serial wrap.

## 3. AgentX TestSet changes live state

The [adapter](../../src/Fathom.Snmp.AgentX/AgentXResponders.cs#L253) reads old values and issues an ordinary SET during TestSet. CommitSet marks a flag. Undo and uncommitted cleanup attempt to write the old values back. Cleanup ignores the restore result and old exception values are excluded. The [master](../../src/Fathom.Snmp.AgentX/AgentXMasterAgent.cs#L403) can legitimately abandon the transaction when another participant refuses it.

[An observer saw the new name before commit](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L160). Cleanup restored an ordinary string, while [a tested and abandoned serial](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L176) remained at 6. Writing 5 back is a stale SET. A newly created row also has no previous value to write back. These tests call the real local adapter directly. They do not depend on timing or another AgentX implementation.

**Change.** Reuse the preparation work from finding 2. Test reserves and validates. Commit publishes. Undo restores the saved state, including absent cells, without applying business rules a second time. Cleanup releases pending work on every exit, including a disconnected session. Offer writable AgentX support only where the backing agent can supply those operations. An arbitrary `ISnmpAgent.HandleAsync` alone cannot promise them. Add a two-participant test where the second test fails and another where the second commit fails. See [RFC 2741 §§7.2.4.1–4](https://www.rfc-editor.org/rfc/rfc2741.html#section-7.2.4) and [§7.2.5.4](https://www.rfc-editor.org/rfc/rfc2741.html#section-7.2.5.4).

## 4. The agent accepts values and rows the MIB forbids

[The six cases](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L107) use the bundled MIB and the implied index `108.97.98` for the target named `lab`.

| SET | Observed | Expected |
|---|---|---|
| Valid location followed by 256 ASCII octets for `sysName` | `noError`, index 0 | `wrongLength`, index 2, location unchanged |
| `snmpTargetAddrRetryCount = 256` | `noError` | `wrongValue` for the 0..255 range |
| Existing `StorageType` changes from volatile to permanent | `noError` | `wrongValue` |
| `createAndWait` with no transport domain, address or params | `notInService(2)` | `notReady(3)` |
| `createAndGo` with the same omissions | `noError` | `inconsistentValue`, no row created |
| Change `snmpTargetAddrTAddress` on an active row | `noError` | `inconsistentValue` |

[Admits](../../src/Fathom.Snmp.Core/Mib.cs#L121) checks enumerations. [The caller](../../src/Fathom.Snmp.Core/SnmpAgent.cs#L451) can turn a failed check into only `wrongValue`. [Row handling](../../src/Fathom.Snmp.Core/SnmpAgent.Rows.cs#L74) assigns fixed outcomes to creation verbs. Table-specific readiness is a documented simplification in [RFC-CONFORMANCE](../../docs/RFC-CONFORMANCE.md#L36). It matters for the standard target table the project itself uses. [Existing tests](../../tests/Fathom.Snmp.Core.Tests/AgentRowStatusTests.cs#L15) also use a length prefix for an IMPLIED index and accept incomplete rows.

**Change.** Carry numeric ranges, octet sizes and applicable textual conventions through import, generation and runtime lookup. Return a precise validation status. Evaluate row transitions against the proposed complete row, including actual defaults and table-specific rules. Validate index shapes using the same code that joins and splits them. If full semantics are unavailable, document the generic twin's limits and expose only the tables with implemented write rules as conformant writable instrumentation.

The constraints come from [RFC 3418 §2](https://www.rfc-editor.org/rfc/rfc3418.html#section-2), [RFC 3413 §4.1.2](https://www.rfc-editor.org/rfc/rfc3413.html#section-4.1.2), [RFC 2579 §2](https://www.rfc-editor.org/rfc/rfc2579.html#section-2) and [RFC 3416 §4.2.5](https://www.rfc-editor.org/rfc/rfc3416.html#section-4.2.5). `§2.6` in the current documentation is a misleading locator for the textual conventions.

## 5. TSM replies can exceed msgMaxSize

[A loopback TLS exchange](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L356) reads two 190-octet strings with a manager limit of 484. With a short context the GET succeeds within budget. With a 32-octet context engine ID and 32-octet context name, the same GET produces a **526-octet SNMP message**, excluding TLS framing. This reproduces on both runtimes. [SnmpTsmAnswerer](../../src/Fathom.Snmp.Core/SnmpTsmAnswerer.cs#L52) subtracts a fixed 64 and returns the encoded response without checking the final length. Both TLS and DTLS call that answerer. Only TLS was measured here.

**Change.** Measure the actual TSM envelope, including the context, IDs, error fields and enclosing length growth. Extend the pattern in [SnmpResponseBudget](../../src/Fathom.Snmp.Core/SnmpResponseBudget.cs#L94). Verify the final encoded size. A GET that cannot fit needs the empty `tooBig` response if that fits. GETBULK requires suffix removal. For SET, size the potential answer before changing state. Test all transports at BER length transitions and at the peer maximum. See [RFC 3412 §6.3](https://www.rfc-editor.org/rfc/rfc3412.html#section-6.3) and [RFC 3416 §4.2.1](https://www.rfc-editor.org/rfc/rfc3416.html#section-4.2.1).


### An oversized inform is also delivered

There is a second sizing issue even when the engine supplies the correct budget. In [the UDP v3 inform tests](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L531), the receiver returned a 571-octet acknowledgement to a sender advertising 484. The same bindings with a 1,472-octet maximum were acknowledged normally. Sending the smaller-limit coldStart followed by a normal warmStart showed that the first event still reached the consumer.

[The USM engine computes the allowance](../../src/Fathom.Snmp.Core/UsmEngine.cs#L388). [The receiving application](../../src/Fathom.Snmp.Core/SnmpNotificationReceiver.cs#L425) records the notification and echoes its bindings without consulting it. [The TLS application](../../src/Fathom.Snmp.Core/TlsNotifications.cs#L173) also queues before checking fit, by inspection. [RFC 3416 §4.2.7](https://www.rfc-editor.org/rfc/rfc3416.html#section-4.2.7) requires the size decision before application delivery. Return an empty `tooBig` with the same request ID and index 0 if possible, otherwise count a silent drop. In either overflow case, end processing before queueing. Apply that rule across the receivers and narrow [the general size claim](../../docs/RFC-CONFORMANCE.md#L257) until it is tested on these paths.

## 6. BER rejects legal OIDs and definite lengths

**OID packing.** [The differential tests](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L230) use `System.Formats.Asn1` in BER mode. A maximum ordinary arc and `2.4294967215.1` encode correctly. `2.4294967216.1` and `2.4294967295.1` fail to encode. An independently encoded maximum second arc also fails to decode. [PackRoot](../../src/Fathom.Snmp.Asn/BerLength.cs#L53), [the writer](../../src/Fathom.Snmp.Asn/BerWriter.cs#L135) and [the reader](../../src/Fathom.Snmp.Asn/BerReader.cs#L135) constrain the *combined* value to 32 bits. Under root 2 the combination adds 80, excluding the final 80 legal second arcs. [The current tests](../../tests/Fathom.Snmp.Asn.Tests/OidRootPackingTests.cs#L33) intentionally pin the narrower rule.

Use a wider intermediate for the first encoded subidentifier up to `uint.MaxValue + 80UL`. Keep the five-octet base-128 bound, minimal encoding, first-arc restrictions and 32-bit limit on each decoded arc. Change length calculation, writing and reading together. See [RFC 2578 §3.5](https://www.rfc-editor.org/rfc/rfc2578.html#section-3.5) and [ITU-T X.690 §8.19](https://www.itu.int/rec/T-REC-X.690/en).

**Length.** [A single-octet OCTET STRING](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L255) with a two-octet long-form length is accepted. The same value with a five-octet long-form length (`04 85 00 00 00 00 01 2A`) is accepted by the BCL and rejected by [BerReader](../../src/Fathom.Snmp.Asn/BerReader.cs#L59). [Stream framing](../../src/Fathom.Snmp.Core/SnmpStream.cs#L64) has the same four-octet cut-off by inspection. [RFC 3417 §8](https://www.rfc-editor.org/rfc/rfc3417.html#section-8) explicitly permits extra definite-length octets. Consume leading zeroes within the legal length-of-length, then check the numeric value against remaining input and local limits before allocating. Preserve rejection of indefinite and reserved forms. Add a stream test with the prefix split across reads.

## 7. DateAndTime.TryParse throws on representability boundaries

[Two inputs](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L270) throw `ArgumentOutOfRangeException`. Year 10000 reaches `DateTime.DaysInMonth`. Local midnight on 1 January 0001 with offset +01:00 underflows the CLR UTC range in the constructor. [TryParse](../../src/Fathom.Snmp.Wire/Smi.cs#L35) should return false for either. Check representability before calling those APIs and preserve raw octets when typed conversion fails. Include both UTC boundaries, an absent offset and leap seconds in round-trip documentation. An eight-octet value leaves the zone unknown. Choosing zero offset can mislead callers comparing instants. See [RFC 2579 §2, DateAndTime](https://www.rfc-editor.org/rfc/rfc2579.html#section-2).

## 8. The binding cap changes GETBULK error semantics

[One control](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L278) proves the normal byte budget returns a correct partial last row. The next test sets `MaxVarbindsPerRequest` to 1 and asks for two bindings with one repetition. [The dispatch guard](../../src/Fathom.Snmp.Core/SnmpAgent.cs#L110) returns `tooBig` before entering Bulk. This differs from the [published promise](../../docs/RFC-CONFORMANCE.md#L96). [RFC 3416 §4.2.3](https://www.rfc-editor.org/rfc/rfc3416.html#section-4.2.3) specifies reduction at the end of a bulk answer for size pressure and `genErr` for actual processing errors. An implementation's input admission cap is a separate policy.

Keep the resource limit. Give GETBULK an explicit policy for requests exceeding it and document the policy. Test non-repeaters, mixed exhausted columns, partial rows and errors at their original one-based index. Also reconcile the [community walk's fallback on peer `tooBig`](../../src/Fathom.Snmp.Core/SnmpChannel.cs#L313) with the [USM walk](../../src/Fathom.Snmp.Core/V3SnmpChannel.cs#L424), which sends the configured repetition count without that fallback. This client difference is from inspection.

## 9. V3 retries reuse the message ID

[A recording exchange](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L413) returns no answer twice to a v3 GET with one retry and a known engine. Decoding the two attempts shows the same `msgID`. [The v3 channel](../../src/Fathom.Snmp.Core/V3SnmpChannel.cs#L853) constructs the message above [the generic retry loop](../../src/Fathom.Snmp.Core/FathomResilience.cs#L57), which resends the same bytes. [RFC 3412 §6.2](https://www.rfc-editor.org/rfc/rfc3412.html#section-6.2) makes a new ID per retransmission a **SHOULD**. This is an interoperability recommendation. The test encodes the recommended policy.

Have the v3 layer generate each attempt while the resilience layer controls timing and limits. Preserve logical request identity as appropriate, including inform correlation. Test delayed replies and duplicate responses, and count wire attempts to prevent nested retries. Document what a timeout on a SET means when the agent may already have applied it.

## 10. A multi-root walk buffers every root and ignores late cancellation

[The overload taking several roots](../../src/Fathom.Snmp.Core/SnmpTable.cs#L377) starts a `ToListAsync` per root and awaits all of them before yielding anything. Peak storage grows with all returned samples. A slow final root delays even the first sample of the first root. [Cancellation after item one](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L314) still returned item two from the buffered lists.

Prefer ordered sequential `await foreach` if order is the requirement. For intentional overlap, prefetch with bounded concurrency and bounded queues while preserving root order. Check cancellation during draining and cancel outstanding work on early disposal. Add a test with a first root ready and a second root held open. Materialization is reasonable for `GetTableAsync`, where the caller explicitly requests a table.

## What the SDK should promise

### Keep the facade small

| Consumer | Use today | Stable responsibility |
|---|---|---|
| Application, service or automation | [FathomHost](../../src/Fathom.Snmp.Environment/FathomHost.cs#L77) or `AddFathom` with the host's DI container | Configuration, lifetime, environments and lookup. The application owns the host it creates. |
| Typed application code | A target node and generated [MIB handles](../../src/Fathom.Snmp.Core/MibHandles.cs) | Typed scalars and rows with cancellation. Ask for a table when materialization is intended. |
| PowerShell, CLI and reusable components | `ISnmpQueryable` and `ISnmpWritable` over the same resolved device or scope | Parse input, select targets, adapt output, propagate cancellation and surface per-target failures. |
| Protocol-aware caller | [ISnmpChannel](../../src/Fathom.Snmp.Core/ISnmpChannel.cs#L33) | Expose GETNEXT and GETBULK as single operations. A walk can take many requests and an ordinary GET can split. |
| Transport or wire implementer | [SnmpEngine](../../src/Fathom.Snmp.Core/SnmpEngine.cs#L114), `ISnmpExchange`, codecs, BER | Reuse peer state, request correlation and sockets. Make protocol-specific composition explicit. |

The SDK already has an effective facade. Adding a second client with a method for every feature would multiply the paths that have to agree. Keep specialist functions such as serving a MIB, AgentX and key administration in opt-in packages or extensions. The pack-and-consume test in [shell-bind.sh](shell-bind.sh) is a small release gate for that first experience.

### Make composition discoverable

* **Decorator order.** [Wrap](../../src/Fathom.Snmp.Hosting/SnmpChannelFactory.cs#L135) puts the first default decorator outermost, device decorators next and MIB enrichment innermost. Keep this order. Test request and response order, failure and disposal with two registrations at each level. Distinguish instrumentation per operation from instrumentation per wire attempt.
* **Version and transport.** The engine selects `SnmpChannel` with its configured codec for v1/v2c and `V3SnmpChannel` with the USM-specific codec for v3. The [TSM codec](../../src/Fathom.Snmp.Wire/TsmCodec.cs#L12) instead composes with `SnmpChannel` over a secure exchange. The [TLS tests](../../tests/Fathom.Snmp.Core.Tests/TlsTransportTests.cs#L190) show the explicit route. A user injecting an exchange and a codec needs to know which pair each factory will honor. Document supported pairings and reject unsupported combinations at composition. Add a way to select TSM through the same target resolution path before promising parity.
* **Exchange selection.** [Per-environment exchange creation](../../src/Fathom.Snmp.Hosting/SnmpChannelFactory.cs#L77) can choose its own UDP implementation. Define how that interacts with an injected custom transport. Count calls to a recording exchange before and after config reload. In [response sizing](../../src/Fathom.Snmp.Core/SnmpResponseBudget.cs#L47) a dedicated BER codec also assumes the same encoded size as the configured codec. Require that invariant explicitly or take the effective encoder into the sizing calculation.
* **Write boundaries.** [The CLI](../../src/Fathom.Snmp.Cli/CliVerbs.cs#L255) can submit a list in one SET. [PowerShell](../../src/Fathom.Snmp.PowerShell/SnmpCmdlets.cs#L1092) submits a single binding per record. Provide an explicit single-device batch for a serial plus a change, or for a row plus its required fields. Keep normal pipeline records independent and state that there is no transaction across devices.
* **Response semantics.** [ISnmpWritable](../../src/Fathom.Snmp.Core/ISnmpWritable.cs#L15) and [typed writes](../../src/Fathom.Snmp.Core/SnmpTypedWrites.cs#L27) describe the result as current state. [The passing control](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs#L51) sends 5, receives 5 and reads 6 in the twin. `RowStatus` is another example. Describe the result as the response binding. A caller needing verification can issue a separate GET with its own failure and concurrency semantics. Also show that the raw asynchronous stream sends on enumeration and each new enumeration can send again.

### Five design checks

| Check | Recommendation |
|---|---|
| Collection | Keep native collection interfaces on environments, tables and rows. Preserve qualified identity through selection and overrides. |
| Native | Use `IAsyncDisposable`, async iterators and BCL BER differential tests. Preserve wire values that have no faithful CLR representation. |
| Census | The shell code repeatedly calls `Create(target)`. Move configured selection and lifetime handling to one shared path. Test the same fixture through every adapter. |
| Vocabulary | Distinguish SET response, observed state, pending AgentX transaction and committed state. Clarify whether an inform was refused or timed out. |
| Flow | Make the write atomic before yielding and keep walks incremental. Check cancellation between buffered items. Measure time to first item and memory with several roots. |

### Package boundaries

The project-reference direction is sound. Asn → Wire → Core → Hosting → Environment describes the order in which a consumer can add functionality. The two generators are build-time components. The package split keeps EF Core, ML.NET, the cloud providers, PowerShell and the DTLS dependency out of a basic manager. The main discoverability cost is the breadth of the Core namespace and its extensions. Of 6,488 declaration lines in [Core's public API baseline](../../src/Fathom.Snmp.Core/PublicAPI.Unshipped.txt), 4,439 mention `Fathom.Mibs.`. Those counts include accessors and generated signatures. Group examples and compatibility review by use case, and separate generated MIB changes from hand-written contract changes when reviewing releases.

| Projects | Integration review and next gate |
|---|---|
| Asn, Wire, Core, Dtls, AgentX | Keep the transport, encoding and application layers independently testable. Run the same message-size, cancellation and response-correlation cases for each supported combination. |
| Hosting, Environment, Configuration, Configuration.Generator | Keep one configuration precedence and selection path. Verify reload while an old request is in flight. Keep [duplicate-name preflight](../../src/Fathom.Snmp.Environment/FathomScopeTypedWrites.cs#L112) before a scope write. Document that typed scope reads can omit failures while typed scope writes report partial success. |
| Mib.Generator, Mib.Runtime | Exercise a consumer-owned MIB compiled by the packaged analyzer as well as runtime import. Compare the results using the [inventory](mib-inventory.tsv) and [SMI checks](standards.md). |
| Cli, PowerShell, AspNetCore | The [HTTP read](../../src/Fathom.Snmp.AspNetCore/FathomEndpoints.cs#L110) already uses the target node and propagates cancellation. Include it alongside the two shells in parity tests. Document which outputs materialize or convert typed cells to display strings. |
| Store, Analysis, Compute | Keep streaming sinks optional. [Store](../../src/Fathom.Snmp.Store/FathomSampleStore.cs#L15) exposes batch size and flush interval. Test partial batches on shutdown. [Analysis](../../src/Fathom.Snmp.Analysis/FathomSpikes.cs#L53) retains one detector per observed series for the enumeration lifetime. Measure a long-running stream with changing interface identities and define retention if series churn matters. Compute's aggregations can stay independent of hosting. |
| Templates | Prometheus and Zabbix integration passed. Preserve semantic fixtures for instance indexes, types, units and counter rates as MIB metadata evolves. |
| Secrets.System, Secrets.Aws, Secrets.AzureKeyVault, Secrets.HashiCorpVault | Keep the providers separate. The Linux suite and a live Vault fixture ran. AWS and Azure coverage here is limited to the repository tests. Windows and macOS stores still require their native runners. |

**Order of work.** First land the consumer parity checks and shared target resolution. Next implement the common write boundary and use it for AgentX, then correct row semantics and constraint preservation. The size and BER fixes are independent and suitable for small protocol patches. Promote each passing regression into the owning project and adjust its minimum case count. Keep the [conformance table](../../docs/RFC-CONFORMANCE.md) scoped to the versions, transports and cases actually covered.
