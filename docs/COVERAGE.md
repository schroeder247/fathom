<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Coverage ledger — what exists, and what proves it

[`FEATURES.md`](FEATURES.md) answers *"what problem does this solve"*. This file answers a narrower question:
**for each layer Fathom ships, which test project and which test classes exercise it.** The suite runs on
Microsoft.Testing.Platform. Each project sets a minimum executed case count in its `.csproj`.
This catches an unexpectedly small run. New cases can mask a removed case, so also review skips and
the [testing guide](../design/snmp-review/testing.md).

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
| **Target identity** | IP endpoint snapshots and IPv6 scope IDs, ordinal tag equality, invalidating stale resolutions, and a copied target reaching the correct one of two loopback agents | [SnmpTargetTests](../tests/Fathom.Snmp.Wire.Tests/SnmpTargetTests.cs), [SnmpEngineTargetTests](../tests/Fathom.Snmp.Core.Tests/SnmpEngineTargetTests.cs) |
| **Exchange** | request-id demultiplexing on one shared socket, the socket set per address family, retransmit with the same bytes and id, the breaker, the deadline | `Fathom.Snmp.Core.Tests`: `UdpExchangeTests`, `SocketSetTests`, `AddressFamilyTests`, `ResilienceTests`, `NetworkTests` |
| **Channels and decorators** | GET, walk and SET on `SnmpChannel`; GETBULK walks on v2c and v3 with a GETNEXT floor for v1; `V3SnmpChannel` discovery and timeliness; `WithMib`, `AsReadOnly`, `WithinSubtree`, `WithNames`, `Logged` alone and stacked | `ChannelTests`, `BulkWalkTests`, `V3ChannelTests`, `ChannelDecoratorTests` |
| **The tree** | scopes, target nodes, variable scopes, `Where`, the indexer, the bounds of a walk under a branch; every way a target is addressed (number, name, IPv6, sweep, service) crossed with every way one is selected (scope, policy, view) | `ScopeTests`, `ConfiguredScopeTests`, `VariableScopeTests`, `BoundsTests`, `TargetingTests` |
| **Polls and streams** | `Watch` at every tier, one poll per shape however many watch, stagger and offset on a fake clock, `Current`, `Status`, `Windows`, `Paced`, back-pressure per reader, the plane's `Where`, `Select`, `Log` and `Serve`; tens of thousands of targets in one tree | `PollingTests`, `DataPlaneTests`, `StatusTests`, `BufferingTests`, `FaucetTests`, `ClockProbeTests`, `ScaleTests` |
| **Host lifetime** | concurrent starts and stops, cancellation of a waiting caller, failed startup cleanup, disposal during shutdown, and reporting both stop and disposal failures | [FathomHostLifecycleTests](../tests/Fathom.Snmp.Core.Tests/FathomHostLifecycleTests.cs) |
| **Examples** | compiled snippets, complete tutorial programs, and the quickstart reading a loopback agent through the host configured by the page's `appsettings.json` | [SnippetTests](../tests/Fathom.Snmp.Core.Tests/SnippetTests.cs), [PageProgramTests](../tests/Fathom.Snmp.Core.Tests/PageProgramTests.cs) |
| **The config** | the options graph, its generated validators and its rendered JSON schema, the fluent verbs top to bottom (wire words, cadence, profiles, logging, watch, rules, receivers), policies as the second axis (selection, precedence, credentials, refusals, v3 promotion on the wire, add/change/remove under reload, discovered targets, the cost at scale), branches unioning across levels and under reload, binding from YAML, JSON and in-memory, reload and reconcile, discovery through the `Services:` section, hosting with the generic host, a watch written into a running config | `OptionsGraphTests`, `ConfigurationSchemaTests`, `FluentTests`, `PolicyTests`, `CascadeCandidateTests`, `FathomConfigTests`, `ConfigurationTests`, `CompositionTests`, `ReloadTests`, `DiscoveryTests`, `HostingTests`, `DesignConformanceTests`, `CoverageCompletionTests` |
| **MIB** | the embedded index, name resolution and `Describe`, navigation by module and subtree, SMI import with diagnostics, a module compiled to types by the same parser, directories followed on change, composition order of sources, DI registration | `MibTests`, `MibNamingTests`, `MibNavigationTests`, `MibCorpusTests`, `SmiImportTests`, `MibFollowTests`, `MibCompositionOrderTests`, `MibRegistrationTests`, `ObjectReferenceCoverageTests`, `TypedMibTests` |
| **Sets and tables** | `SnmpVariableSet` reads, `Get<T>`, `Diff`, `SnmpTable.Shape` and typed rows from the generator | `VariableSetTests`, `TableTests`, `GeneratedRowTests` |
| **Agents and twins** | `Serve` over a set, GETBULK budgets, v1 answers, the SET judged whole (`notWritable`, `wrongType`, all or nothing), VACM views and grants, the USM server, agents composed from the config, twins that follow a stream | `ServeTests`, `AgentTests`, `AgentCompositionTests`, `VacmTests`, `V3ServerTests`, `TwinTests` |
| **Notifications** | traps and informs both ways, an inform retransmitted and then reported unacknowledged, receivers from the config, senders per target | `NotificationTests`, `NotificationCompositionTests`, `SocketSetTests` |
| **Telemetry** | every event id in the catalogue, the logging policy and buffers, every meter's instruments, the spans | `LoggingTests`, `LoggingPolicyTests`, `MetricsTests`, `TracingTests`, `ClientTelemetryTests`, `ServerTelemetryTests`, `TelemetryCatalogueTests` |
| **AgentX** | RFC 2741 codec, master/subagent dispatch, SET staging, `AGENTX-MIB`, telemetry and Net-SNMP interop | `Fathom.Snmp.AgentX.Tests` and `Fathom.Snmp.Integration.Tests` |
| **Analysis** | spike and change-point detection sink over ML.NET | `Fathom.Snmp.Analysis.Tests` |
| **HTTP surface** | `MapFathom()` endpoints, redaction, and error mapping | `Fathom.Snmp.AspNetCore.Tests` |
| **Compute** | stream aggregates over sample sequences | `Fathom.Snmp.Compute.Tests` |
| **YAML & config stack** | YAML reader, layering, and strict binding | `Fathom.Snmp.Configuration.Tests` |
| **DTLS 1.2** | cookie exchange, certificate mapping, commands and notifications over DTLS | `Fathom.Snmp.Dtls.Tests` |
| **Runtime MIB compiler** | compile, sign, cache, and load MIB assemblies at run time | `Fathom.Snmp.Mib.Runtime.Tests` |
| **Secret stores** | Azure Key Vault, HashiCorp Vault, AWS Secrets Manager, and OS stores (DPAPI, Keychain, libsecret) | `Fathom.Snmp.Secrets.AzureKeyVault.Tests`, `Fathom.Snmp.Secrets.HashiCorpVault.Tests`, `Fathom.Snmp.Secrets.Aws.Tests`, `Fathom.Snmp.Secrets.System.Tests` |
| **Store** | samples persisted through EF Core and read back | `Fathom.Snmp.Store.Tests`: `StoreTests` |
| **Templates** | Zabbix and Prometheus export from a set and from a plan; version-4 uuids and the `{#SNMPVALUE}` discovery macro the Zabbix 7 importer requires; the shared YAML writer | `Fathom.Snmp.Templates.Tests`: `TemplateTests`, `PrometheusLookupTests`, `YamlSharingTests` |
| **Generators and analyzers** | the options-graph generator's output and the composition-verb analyzer (FA1001) | `Fathom.Snmp.Configuration.Generator.Tests`: `FathomOptionsGraphGeneratorTests`, `CompositionVerbAnalyzerTests` |
| **Facades** | the CLI verbs; every cmdlet against a served agent — streaming so a downstream `-First` stops the walk, reads, walks, tables, `-WhatIf` writes, the host from a hashtable, a file and keys, the dynamic key parameters, completion, the MIB import as a word in the config, two runspaces | `Fathom.Snmp.Cli.Tests`: `CliTests`; `Fathom.Snmp.PowerShell.Tests`: `CmdletTests` |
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
