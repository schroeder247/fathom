<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Coverage ledger — what exists, and what proves it

[`FEATURES.md`](FEATURES.md) answers *"what problem does this solve"*. This file answers a narrower question:
**for each layer Fathom ships, which test project and which test classes exercise it.** The suite runs on
Microsoft.Testing.Platform; every project pins its own case count (`--minimum-expected-tests` in its
`.csproj`), so a test that silently disappears fails the build.<!-- repo only --> The same ledger is published as the
[coverage reference page](../docfx/articles/reference/coverage.md), rendered from this file by `MirroredPageTests`.<!-- /repo only -->

```
dotnet build Fathom.slnx -warnaserror
dotnet test --solution Fathom.slnx
```

---

## The ledger by layer

| Layer | What is exercised | Where |
| --- | --- | --- |
| **ASN.1 floor** | BER encode and decode against `System.Formats.Asn1` as a differential oracle; OID root packing | `Fathom.Snmp.Asn.Tests`: `BerCodecTests`, `OidRootPackingTests` |
| **Values and PDUs** | every SMI type's round trip through `SnmpValue`, v1/v2c/v3 message shapes, USM key localisation and privacy, the user stores, the design rules (event catalogue, naming, cancellation tokens) | `Fathom.Snmp.Wire.Tests`: `RoundTripTests`, `V3CodecTests`, `UsmCryptoTests`, `UsmUserStoreTests`, `DesignConformanceTests` |
| **Exchange** | request-id demultiplexing on one shared socket, the socket set per address family, retransmit with the same bytes and id, the breaker, the deadline | `Fathom.Snmp.Core.Tests`: `UdpExchangeTests`, `SocketSetTests`, `AddressFamilyTests`, `ResilienceTests`, `NetworkTests` |
| **Channels and decorators** | GET, walk and SET on `SnmpChannel`; GETBULK walks on v2c and v3 with a GETNEXT floor for v1; `V3SnmpChannel` discovery and timeliness; `WithMib`, `AsReadOnly`, `WithinSubtree`, `WithNames`, `Logged` alone and stacked | `ChannelTests`, `BulkWalkTests`, `V3ChannelTests`, `ChannelDecoratorTests` |
| **The tree** | scopes, target nodes, variable scopes, `Where`, the indexer, the bounds of a walk under a branch; every way a target is addressed (number, name, IPv6, sweep, service) crossed with every way one is selected (scope, policy, view) | `ScopeTests`, `ConfiguredScopeTests`, `VariableScopeTests`, `BoundsTests`, `TargetingTests` |
| **Polls and streams** | `Observe` at every tier, one poll per shape, stagger and offset on a fake clock, `Current`, `Status`, `Windows`, `Paced`, back-pressure per reader, the plane's `Where`, `Select`, `Log` and `Serve`; tens of thousands of targets in one tree | `PollingTests`, `DataPlaneTests`, `StatusTests`, `BufferingTests`, `FaucetTests`, `ClockProbeTests`, `ScaleTests` |
| **The configuration** | the options graph, its generated validators and its rendered JSON schema, the fluent verbs top to bottom (wire words, cadence, profiles, logging, watch, rules, receivers), policies as the second axis (selection, precedence, credentials, refusals, v3 promotion on the wire, add/change/remove under reload, discovered targets, the cost at scale), branches unioning across levels and under reload, binding from YAML, JSON and in-memory, reload and reconcile, discovery through the `Services:` section, hosting with the generic host, a watch written into a running configuration | `OptionsGraphTests`, `ConfigurationSchemaTests`, `FluentTests`, `PolicyTests`, `CascadeCandidateTests`, `FathomConfigurationTests`, `ConfigurationTests`, `CompositionTests`, `ReloadTests`, `DiscoveryTests`, `HostingTests`, `DesignConformanceTests`, `CoverageCompletionTests` |
| **MIB** | the embedded index, name resolution and `Describe`, navigation by module and subtree, SMI import with diagnostics, a module compiled to types by the same parser, directories followed on change, composition order of sources, DI registration | `MibTests`, `MibNamingTests`, `MibNavigationTests`, `MibCorpusTests`, `SmiImportTests`, `MibFollowTests`, `MibCompositionOrderTests`, `MibRegistrationTests`, `ObjectReferenceCoverageTests`, `TypedMibTests` |
| **Sets and tables** | `SnmpVariableSet` reads, `Get<T>`, `Diff`, `SnmpTable.Shape` and typed rows from the generator | `VariableSetTests`, `TableTests`, `GeneratedRowTests` |
| **Agents and twins** | `Serve` over a set, GETBULK budgets, v1 answers, the SET judged whole (`notWritable`, `wrongType`, all or nothing), VACM views and grants, the USM server, agents composed from the configuration, twins that follow a stream | `ServeTests`, `AgentTests`, `AgentCompositionTests`, `VacmTests`, `V3ServerTests`, `TwinTests` |
| **Notifications** | traps and informs both ways, an inform retransmitted and then reported unacknowledged, receivers from the configuration, senders per target | `NotificationTests`, `NotificationCompositionTests`, `SocketSetTests` |
| **Telemetry** | every event id in the catalogue, the logging policy and buffers, the meter's instruments, the poll span | `LoggingTests`, `LoggingPolicyTests`, `MetricsTests`, `TracingTests` |
| **Store** | samples persisted through EF Core and read back | `Fathom.Snmp.Store.Tests`: `StoreTests` |
| **Templates** | Zabbix and Prometheus export from a set and from a plan; version-4 uuids and the `{#SNMPVALUE}` discovery macro the Zabbix 7 importer requires; the shared YAML writer | `Fathom.Snmp.Templates.Tests`: `TemplateTests`, `PrometheusLookupTests`, `YamlSharingTests` |
| **Generators and analyzers** | the options-graph generator's output and the composition-verb analyzer (FA1001) | `Fathom.Snmp.Configuration.Generator.Tests`: `FathomOptionsGraphGeneratorTests`, `CompositionVerbAnalyzerTests` |
| **Facades** | the CLI verbs; every cmdlet against a served agent — streaming so a downstream `-First` stops the walk, reads, walks, tables, `-WhatIf` writes, the context from a hashtable, a file and keys, the dynamic key parameters, completion, the MIB import as a word in the configuration, two runspaces | `Fathom.Snmp.Cli.Tests`: `CliTests`; `Fathom.Snmp.PowerShell.Tests`: `CmdletTests` |
| **Lab** | the SDK against the Zabbix lab: six agents as one environment, a network sweep, v3 authPriv and an impostor refused, MD5/DES and SHA-256/AES, a service polling, net-snmp traps and informs into the receiver; a plan exported, imported through the Zabbix API and compared item by item; the golden module built by snmp_exporter's own generator, scraped and compared series by series; the agent facts as one contract, against in-process twins every push and net-snmp nightly | `Fathom.Snmp.Integration.Tests`: `AgentContract` (`TwinAgentContractTests`, `LabAgentContractTests`), `LabTests`, `ZabbixLabTests`, `ZabbixProjectionLabTests`, `PrometheusLabTests` (gated by `LabFactAttribute`; skipped without the lab, run with `tests/Fathom.Snmp.Integration.Tests/lab/test.sh` against the lab in `compose.yaml`) |

## How to read a gap

A layer with one class in the right column is thin, not untested; the count a project pins is the number to
watch. When a member gains a verb, the test that proves it goes in the class that already owns the layer,
and the project's pinned count goes up by the cases added. A verb with no row here is a gap to report, not
a page to edit.

## What the ledger is not

It is not a per-member audit. Every project builds with `GenerateDocumentationFile`, so the compiler emits
one entry per documented public member, and a script that reads those and reports the members no test names
is a day's work and a useful one — but none is checked in today, and a number this file does not compute is
not a number it should print. Until one exists, the ledger above and the pinned counts are the evidence.

## Where an audit earns its keep

The point of cataloguing is not a percentage; it is the member you cannot test. Two findings of that shape
from the archive era still hold as rules:

1. **A rendering with two code paths is two renderings.** `Varbind.ToString` and its allocation-free
   `TryFormat` must come from one encoder, so the same value never prints two ways depending on which path
   rendered it, and what one writes the parser reads back.
2. **A clock read inline is an untestable edge.** The RFC 3414 §3.2 timeliness window — 150 seconds of
   skew timely, 151 not — is only reachable when the engine's time comes from `TimeProvider`, which is why
   `UsmEngine` takes one. An untestable member is usually a design finding wearing a coverage costume.
