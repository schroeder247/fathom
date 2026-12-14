<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Functional review: Fathom 0.1.0-alpha.2

*2026-11-20. Replaces the earlier dated internal reports (the September 2026 review and defect register)
as the current account of what works.*

> **Status, 0.1.0-alpha.5:** every finding is addressed — H1–H6 in alpha.3, M1–M13 and the v3 write gap in
> alpha.4, the low findings in alpha.5 (see CHANGELOG.md for the three that remain partly open).

## Verdict

The protocol core is ready for real use: reads, walks, bulk walks and tables return exactly what Net-SNMP
returns, SNMPv1, v2c and v3 interoperate in both directions, writes are safe and their failures are classified
correctly, and the MIB and key derivation agree with Net-SNMP and RFC 3414. What is not ready is the
operational layer around it: six high-severity defects (two of them security gaps in Fathom's **own agent**,
one a silent loss of traps, one silently dropped targets) and a set of medium ones in the CLI, the document
model and the notification receiver. Fix the High list below before calling anything beta; nothing in it
needs a redesign.

**Use it now for:** reading and walking devices from PowerShell or C#, v3 polling, table exports to CSV,
LLDP topology, ARP lookups, writes with `-WhatIf`, sending traps and informs, Zabbix/Prometheus template
generation, and anything the SDK's watch plane does in a hosted service.
**Wait for fixes before:** serving an agent on a network others can reach, relying on received traps,
multi-scope documents whose targets share an address, CLI scripts that use host names or exit codes.

## How it was tested

- **What:** the shipped release artifacts of 0.1.0-alpha.2 (the module zip, the macOS arm64 CLI, the NuGet
  packages from a local feed), not the source tree.
- **Against:** Net-SNMP 5.9.5.2 (`snmpd`, `snmptrapd` and its client tools, its 65-file MIB corpus), an RFC
  3414 reference implementation in Python, and Fathom's own agents serving the documentation lab.
- **Where:** macOS (Apple Silicon), PowerShell 7.7, .NET 10, loopback only. **Windows and Linux were not run**,
  and neither a real Zabbix import nor snmp_exporter's generator was run.
- **Plus:** online research into 66 everyday admin workflows (net-snmp, Cisco/Juniper, Zabbix, Prometheus,
  Telegraf, LibreNMS/PRTG/Nagios, Windows tooling), mapped to Fathom below.
- The repository's own suite: 1,250 tests, 0 failed (15 lab tests skipped, opt-in).

## Results by area

| Area | Result | Evidence |
| --- | --- | --- |
| GET, walk, GETBULK walk, tables vs Net-SNMP | **Pass** | mib-2: 10,293 varbinds, identical OIDs, types and order; ifTable, ifXTable (Counter64), hrStorage, hrSWRunTable (882 rows) identical |
| Exceptions (noSuchObject/Instance, endOfMibView, v1 noSuchName) | **Pass** | values with `IsException`; v1 error at the right index |
| Writes | **Pass** | v2c and v3; `-WhatIf`, confirm prompt; notWritable, wrongType, wrongLength, noAccess, genErr classified; multi-varbind writes atomic |
| SNMPv3 client | **Pass** | noAuthNoPriv; MD5; MD5/DES; SHA-1, SHA-256, SHA-384, SHA-512 with AES-128; key-only users; each failure reported as the right error class; engine-ID change rediscovered |
| Timeouts, retries, throttling, early stop | **Pass** | timings exact; 20 targets in 3 s in parallel; `Select-Object -First 1` sends one packet |
| Fathom's agent read by Net-SNMP tools | **Pass** (security gaps below) | snmpget, getnext, bulkget, walk, bulkwalk, table, status, set |
| MIB names, OIDs, syntax, access vs `snmptranslate` | **Pass** | 2,637 nodes; no mismatches beyond 18 names defined in two modules |
| USM key derivation | **Pass** | RFC 3414 vectors for MD5, SHA-1, SHA-256/384/512; derived keys authenticate against snmpd |
| Traps and informs, sending | **Pass** | v1, v2c, v3 traps and informs logged by `snmptrapd` |
| Traps and informs, receiving | **Partial** | v1 (RFC 3584 translation) and v2c pass; **v3 not implemented**; drop counter wrong |
| Watches, status, rules, rates | **Pass** in a host, **Partial** in PowerShell/CLI | intervals exact; outage and recovery tracked; Counter32/64 wrap and reboot handled; rule output invisible in PowerShell |
| Sinks | **Pass** | log, SQLite store (with retention), spikes |
| Templates | **Pass** (structural) | Zabbix 6.4 YAML: unique UUIDs and keys, LLD rules, value maps; Prometheus generator config valid; deterministic |
| HTTP endpoints | **Partial** | routes and streaming work, secrets redacted; 500 on unknown names; no authentication |
| Documents (YAML/JSON) | **Partial** | all sections round-trip (151 keys); live reload works; targets dropped, section merge wrong, errors masked |
| Discovery and identity | **Pass/Partial** | CIDR sweep /24 in 4 s, lldp seeds, Net-SNMP identified; Cisco/Juniper vendor empty without their MIB |
| Topology and ARP | **Pass** | LLDP neighbours and links de-duplicated; ARP incl. IPv6 matches `snmpwalk` |
| `Fathom:` drive | **Pass** | navigation, wildcards, completion; separators inconsistent |
| PowerShell pipelines | **Pass** | 52-row CSV probe in 3.2 s; correct attribution under every throttle |
| CLI | **Partial** | get/walk/table/translate/export and plan verbs work; no host names, wrong exit codes, `neighbors <target>` empty, no `set`, no v3 options |

## Defects

IDs are stable for tracking. **S** marks a security issue.

### High

| ID | Defect |
| --- | --- |
| H1 **S** | **The agent lets a read community write.** `SnmpAgent(set, "public")` accepts SET with that community; read-only needs a VACM the docs never mention. |
| H2 **S** | **The agent answers an authPriv user over authNoPriv**, so data an operator configured as encrypted goes in clear; the SNMPv3 guide calls that agent "authPriv only". It also answers a wrong digest or stale time window with silence instead of RFC 3414 reports, so Net-SNMP managers report a timeout and cannot resync. |
| H3 | **A document silently drops a target** in a later scope that shares an address with a target in an earlier scope (and two targets on one address in one environment become one). Module and CLI; no warning. |
| H4 | **`Set-FathomContext -<Section>` merges list items by position** instead of replacing the section: writing user `c` over users `a,b` yields `c` carrying `a`'s MD5/DES keys, plus `b`. Credentials can end up attached to the wrong user. |
| H5 | **Lossy notification receivers drop silently:** with `DropOldest`/`DropNewest`/`DropWrite`, 9 of 11 traps lost and `DroppedCount` stays 0 (`TryWrite` always succeeds in those modes; the channel's item-dropped callback is needed). |
| H6 | **The CLI cannot resolve host names** (`fathom get localhost:161 …` fails "endpoint unresolved"); the module can. |

### Medium

| ID | Defect |
| --- | --- |
| M1 | Receiving SNMPv3 traps and informs is not implemented; only one how-to says so. |
| M2 | A receiver in `Wait` mode withholds inform acknowledgements while its buffer is full. |
| M3 | Rules, Audit policies and the log/spikes sinks produce no visible output in PowerShell or the CLI (the module's logger has no providers), although the docs say the module registers `log`. |
| M4 | GETs are never split: 300 objects time out and are blamed on the device; 800 throw an unhandled `SocketException`. |
| M5 | A v3 client stays locked out after an agent restarts without bumping `snmpEngineBoots`; only a new context recovers. |
| M6 | Target-level `Timeout`/`Retries` are refused although the docs say a target's words come from the document. |
| M7 | The real reason a context cannot start is replaced by "Value cannot be null. (Parameter 'source')" — missing MIB paths, any `Mibs.Directories` glob (documented as supported), an undeclared v3 user. |
| M8 | An invalid edit to a followed document file breaks the live context until fixed; deleting the file silently drops its targets. |
| M9 | Importing Net-SNMP's own standard MIB directory degrades the MIB: 101 module-qualified names stop resolving, `0.0` is named `END`, some textual conventions become `IpAddress`, `CounterBasedGauge64` objects become Counter32. |
| M10 | `Export-FathomDocument` without `-IncludeSecret` fails on any document with an `Agents` section. |
| M11 | CLI: `neighbors <target>` prints nothing (exit 0); unknown names exit 1 where the docs say 2; `identify` exits 0 when a device did not answer. |
| M12 **S** | Secrets show in clear in more places than the changelog says: v3 keys and passphrases and communities in `Options` views, `ConvertTo-Json`, `$ctx['…']` and `ToDictionary()`; a received v1 trap's community as a varbind. |
| M13 **S** | The HTTP endpoints have no authentication (POST `/identify` and `/explore` cause network traffic) and answer 500 on an unknown name. |

### Low

Display inconsistency (hex `PhysAddress`/`DateAndTime` from `Get-SnmpValue` and the CLI, hinted in tables;
enumerations as numbers in the CLI; OID values never named) · `ConvertTo-Json` of a sample drops the value ·
`MibNode.Description` always empty · no GETNEXT/GETBULK primitive, and a walk of an instance returns nothing
(snmpwalk falls back to a GET) · `Get-SnmpTable` with an OID or a scalar fails or returns nothing ·
`Set-SnmpValue -Value ''` refused (a field cannot be cleared) · enumeration labels refused on writes · no CLI
`set`, no CLI v3 options, no `--version` · v3 inform ignores `Retries` · notification uptime defaults to 0 ·
a payload `sysUpTime.0` is taken as the preamble · `-Hops` not range-checked · unknown target names fail as a
DNS error · `-Timeout 500ms` refused · timeout message counts one attempt · short v3 passphrases not refused
locally · in-place `-Receivers` rebind ignored · receiver cursor dispose after a timeout throws · store sink
ignores `BatchSize` and never flushes on time · Zabbix scope export makes one template, not one per watch,
and references an undefined `{$SNMP_COMMUNITY}` macro · Prometheus module name defaults to the address ·
`Oid` interpolates as `1 3 6 1 …` in PowerShell strings · drive path separators mixed · a file with no
`Fathom:` root is an empty document · neighbours already in the tree are added again by discovery.

### Documentation found wrong by this review

- A wrong v3 passphrase against a real device is a `SecurityError` (usmStatsWrongDigests), not the silence
  and `ConnectionError` the docs describe — silence is only Fathom's own agent (H2).
- The SNMPv3 guide's "authPriv only" agent is not (H2); the agent guide does not warn that a read community
  can write (H1).
- `Add-SnmpSink` says the module registers `log`; nothing is visible (M3).
- The config reference documents `Mibs.Directories` globs that fail (M7) and target `Timeout`/`Retries` that
  are refused (M6).
- The Zabbix scope export is described as a template per watch (it is one template).

## Admin workflows

Each of the 66 researched workflows, against what Fathom does today. **Yes** = works and was exercised;
**Partly** = possible with gaps; **No** = not available; **N/A** = device or tool configuration outside an
SNMP client's job. **Yes** covers workflows exercised directly and those that run through a path that was
(a standard table read is one code path, whether it is ifTable or ENTITY-MIB's).

| Area | Yes | Partly | No | N/A |
| --- | --- | --- | --- | --- |
| Getting data (25) | 14 | 8 | 3 | 0 |
| Testing and troubleshooting (14) | 4 | 4 | 1 | 5 |
| Changing things (3) | 2 | 1 | 0 | 0 |
| Traps and informs (7) | 3 | 3 | 0 | 1 |
| Inventory and discovery (6) | 3 | 2 | 1 | 0 |
| Monitoring integration (4) | 0 | 2 | 2 | 0 |
| PowerShell and Windows (3) | 1 | 0 | 0 | 2 |
| Security and operations (4) | 2 | 2 | 0 | 0 |
| **Total (66)** | **29** | **22** | **7** | **8** |

**Yes:** identity scalars; walk; bulk walk; tables; system group; interface inventory and status; 64-bit
counters; CPU (`hrProcessorLoad`); storage tables; UCD-SNMP; LLDP neighbours; ARP; name↔OID translation;
ENTITY-MIB and other standard tables (generic table read); timeout-vs-auth diagnosis (distinct error classes —
better than net-snmp's single "Timeout"); testing each v3 level; timeouts and retries; v3 user and key
handling for Fathom's own agent; set sysLocation/sysContact; set safety (`-WhatIf`, confirm, atomic, clear
errors); send test traps; informs; trap OID names; subnet sweep; LLDP topology; device lists from CSV/NetBox
records; a PowerShell module with v3, walks and tables (the existing Gallery modules are mostly v1/v2c);
v3 key derivation; polling load control (intervals, stagger, throttle, one PDU per target per tick).

**Partly:** `snmpdf`-style storage and `snmpstatus`-style health (tables, no summary); counter rates and
utilisation (SDK `Rates()` handles wrap and reboot, no cmdlet); MAC tables (generic read, no bridge-port →
ifIndex join, no `community@vlan`); vendor MIBs (import works but degrades the standard set, M9); MIB browsing
(drive and `Get-SnmpMibNode`, no descriptions); output formats (objects, inconsistent rendering);
community/ACL/view problems (looks like a timeout, as everywhere); engine-ID issues (M5); tooBig tuning (walks
adapt, GETs do not, M4); bounce a port (numbers only, not labels); trap receiver (no v3, H5); v3 traps (send
only); trap handling (a stream to code, no forwarding); vendor/model from sysObjectID (empty for Cisco/Juniper
without their MIB); bulk add to an NMS (Zabbix hosts in the export); Zabbix (valid YAML, not import-tested;
uses `discovery[]` rather than 6.4's `walk[]`); Prometheus (generator config, not run); migrating off v1/v2c
(policies can switch credentials, no inventory of versions); community hygiene (H1, M12).

**No:** GETNEXT; one-off GETBULK; CDP neighbours; snmpusm-style remote user management; trying several
credentials per device; Telegraf and LibreNMS/PRTG/Nagios output.

**N/A for a client:** snmpd.conf, firewall rules, Cisco/Juniper configuration, Wireshark, configuring a
device's trap destinations, `olePrn`, the Windows SNMP service.

## What to do next, in order

1. **The agent's security (H1, H2):** read-only by default for a community given to `SnmpAgent`; enforce
   each user's minimum security level; send RFC 3414 reports for wrong digests and the time window.
2. **No silent loss (H3, H5, M3):** refuse or support targets that share an address; count dropped
   notifications; give the module a visible logger (warnings for rules, audits and the log sink).
3. **Documents (H4, M6, M7, M8, M10):** section writes replace sections; target-level timeout and retries;
   surface the real start error; keep the last good context on a bad file edit.
4. **The CLI (H6, M11):** resolve host names; exit codes as documented; `neighbors <target>`; `--version`;
   then a `set` verb and v3 options.
5. **Protocol edges (M4, M5):** split large GETs by the agent's size; rediscover after repeated time-window
   failures.
6. **Receivers (M1, M2):** v3 notifications; acknowledge informs before buffering.
7. **Then the gaps admins will look for:** GETNEXT/GETBULK cmdlets, a rate cmdlet over `Rates()`,
   descriptions in `Get-SnmpMibNode`, consistent value rendering, CDP, and a Zabbix `walk[]` export.
8. **Run this review on Windows and Linux,** and import an export into a real Zabbix and snmp_exporter.

Raw logs and scripts from this review are outside the repository; the findings above are the record.
