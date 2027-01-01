<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Corrections after the standards review

The [original review](README.md) and [baseline runs](results.md) describe `43322da`. The changes on
`codex/snmp-standards-review` retain the SDK, typed handles, channel interfaces and protocol layers.

## Which entry point to use

| Caller | Contract |
|---|---|
| Configured application | Use `host.Environments.Targets` for typed reads and writes. For one-step operations, use `await using var channel = host.Channels.Create(node)`. An override such as `node.Target with { Retries = 1 }` goes in the second argument. A borrowed handle leaves the host's channel alive. |
| Custom exchange | A host exchange is the default. Explicit environment UDP options select a separate socket set. A secure exchange cannot be replaced by UDP settings. Notification factories can use the qualified node path. |
| v3 application | The usual v3 route is USM. For TSM, use `new SnmpEngine(secureExchange, new TsmCodec())` with a v3 target without a USM user. A transport decorator may implement `ISnmpSecureExchange` only if it preserves peer authentication, integrity and privacy. A separately injected exchange remains caller-owned. |
| PowerShell | `Set-SnmpValue core-1 -Bindings ([ordered]@{sysName='core-1'; sysLocation='rack 4'}) -WhatIf` previews one batch. Remove `-WhatIf` to request confirmation. Each target and each pipeline record is independent. |
| Custom AgentX participant | Implement `ISnmpStagingAgent`. A decorator forwards the context and advertises staging only if its inner handler supports it. On a successful test, invoke `context.PrepareSet` once with an `ISnmpSetTransaction`. The coordinator commits or undoes it and releases it on completion or disconnect. An ordinary SET arrives with a null callback. |

## Changes and limits

1. **Device selection.** CLI, PowerShell and typed selections preserve the node with the effective target through
   overrides. The channel factory supplies the effective transport, resilience and decorations. A raw address
   has no configured path. Probes use the selected channel for SNMP.
2. **SET.** Validation, membership changes and new samples are prepared against a single twin revision.
   A direct SET retries validation after a competing publication. GET, GETNEXT and GETBULK use a stable revision
   per PDU. A successful SET response echoes the submitted bindings. A later GET may differ. Enumerating the
   raw SET stream a second time may cause another write.
3. **AgentX.** TestSet keeps the proposed changes private. CommitSet fails conservatively if the twin changed
   after validation, including an unrelated poll. Undo preserves unrelated later observations and refuses
   to overwrite an intervening update to a changed cell. Session closure by the master waits for successful
   cleanup. There is no simultaneous visibility guarantee across independent agents. Engine-owned key changes
   cannot participate in a twin transaction.
4. **SMI.** Bundled, imported and generated objects retain explicit numeric and octet constraints. The agent
   checks decimal ranges, fixed sizes, unions and named integers. Unresolved symbolic bounds and arbitrary
   prose in vendor MIBs do not become executable rules. Readiness and active-row restrictions are explicit
   for the two SNMP-TARGET-MIB tables. Other tables use the generic RowStatus state machine.
5. **Response sizing.** Community sizing uses the selected encoder. TSM accounts for both context fields and
   checks the encoded result. Oversized informs are withheld from delivery and receive an empty `tooBig` if
   possible. Acknowledgement does not guarantee durable processing by a downstream reader.
6. **BER.** A wider accumulator is used only where two OID arcs are packed. Definite lengths can include
   leading zero octets within BER's length-of-length limit. Numeric overflow, indefinite lengths and the
   reserved initial octet remain invalid for SNMP.
7. **DateAndTime.** Unrepresentable dates and UTC instants fail the CLR conversion without an exception.
8. **GETBULK.** A request over the count limit receives a positional prefix. A truncated first repetition
   cannot shift later columns. A v3 walk can reduce repetitions after a peer returns `tooBig`.
9. **Retries.** The built-in v3 pipeline retains the PDU request ID and encodes a new envelope for each
   retransmission. A custom exchange performing its own internal byte retries controls those attempts.
10. **Walks.** The multi-root overload streams roots in input order and stops on cancellation. It no longer
    buffers all roots concurrently. This trades parallelism for bounded buffering and predictable ordering.

## Verification

The [original regression class](https://github.com/schroeder247/fathom/blob/bd69815f1a0fb763e88ceaf8cdd3fbb951a19105/tests/Fathom.Snmp.AgentX.Tests/StandardsReviewTests.cs) now lives in the ASN.1, wire, Core and AgentX projects.
[check.sh](check.sh) selects the cases by trait on both frameworks. See the [testing review](testing.md). [shell-bind.sh](shell-bind.sh)
uses a loopback-only Net-SNMP process and its source-address log. The configured write community is restricted
to `127.0.0.2` in that disposable fixture. Run the commands in the [test record](results.md) from the repo root.

The verification workspace was an isolated Podman project on `linux-workstation`, built as a non-root
user with the .NET 11.0.101 SDK, .NET 10 and PowerShell 7.7.1. A read-only checksum comparison covered
`src`, `tests`, `docs`, `docfx`, the change log and both check scripts. The private lab used
`10.99.77.0/24` with endpoint overrides. The [pinned LibreNMS corpus](https://github.com/librenms/librenms/tree/f9a3c3eeddcdcaee922bd83964a8ea1ae0aaf75a/mibs)
was mounted read-only with the corpus runner's networking disabled.

### Linux test results

**6,279 distinct framework-specific cases passed, zero failed, and 28 require another operating system.**

| Run | Passed | Failed | Skipped | Contribution |
|---|---:|---:|---:|---|
| Release solution with benchmarks | 6,235 | 0 | 72 | 38 assemblies across 20 projects |
| Isolated integration lab | 54 | 0 | 0 | 42 additional cases and 12 repeats |
| LibreNMS corpus | 2 | 0 | 0 | 2 additional cases |
| Combined without repeats | 6,279 | 0 | 28 | 6,307 discovered |

The skipped cases cover Windows DPAPI (22) and macOS Keychain (6). Both lab runs passed 27 of 27 cases,
including Net-SNMP, the AgentX master and subagent, Prometheus, Zabbix and Vault. Both scale runs recorded
2,000 answering targets. The full formatting check reported zero changes across 1,790 files. The two files
subsequently changed for the imported index were checked again with no changes. `git diff --check` was clean.

### Consumers and protocol checks

The Release build used warnings as errors and finished with zero warnings and errors. Packing produced
18 libraries plus symbols. The consumer test built a separate project against the packed dependencies.
A same-version package from a previous build was present in NuGet's cache. The fixture now isolates
Fathom packages and compares the six consumer libraries on each runtime with the Release DLLs byte for byte.
All 12 operations below showed the expected source address in the Net-SNMP log.

| Client | Operations | Observed |
|---|---|---|
| External C# consumer | Typed scalar GET on .NET 10 and .NET 11 | 2 of 2 from `127.0.0.2` |
| CLI | GET and GETNEXT with and without retry overrides, two-binding SET, trap | 6 of 6 from `127.0.0.2` |
| PowerShell | GET with and without a retry override, ordered dictionary SET, trap | 4 of 4 from `127.0.0.2` |

The fixture restricted writes to that source address. A separate Net-SNMP read verified both final values.
The trap checks cover the source address. Delivery and notification handling are tested in the lab.

All 35 cross-layer regression cases passed on each runtime. These include the original 32 checks,
two additional AgentX conflict and undo cases, and the custom participant lifecycle. They are included
in the solution count. The standalone imported-index test also passed on each runtime after correcting
fixed-width MacAddress decoding.
