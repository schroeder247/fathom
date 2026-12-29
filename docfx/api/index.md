# API reference

Every public type in Fathom, generated from the XML documentation in the source. The doc comments are
build-enforced (`GenerateDocumentationFile` with warnings-as-errors), so a stale `<see cref>` after a rename
is a build failure rather than a broken link here.

The packages, lowest layer first. Each layer references only the ones before it, so a type never needs one after
it. Every SDK package keeps the `Fathom` namespace (`Fathom.Snmp` for the wire), so one `using` serves all, and the
reference is browsed by namespace; the last column is where each package starts.

| Package | What lives there | Start at |
| --- | --- | --- |
| `Fathom.Snmp.Asn`, `Fathom.Snmp.Wire` | Values: the zero-copy BER reader and writer, OIDs, typed SMI values, varbinds, PDUs, the codecs, USM and the target. | <xref:Fathom.Snmp.SnmpTarget> |
| `Fathom.Snmp.Core` | The parts: the engine, channels and their decorators, the MIB and its generated module clients, agents, notifications. | <xref:Fathom.SnmpEngine>, <xref:Fathom.ISnmpChannel> |
| `Fathom.Snmp.Hosting` | Devices in an application: the config graph, `AddSnmp`, keyed channels and clients, discovery, hosted agents and receivers. | <xref:Fathom.SnmpServiceCollectionExtensions>, <xref:Fathom.FathomConfig> |
| `Fathom.Snmp.Environment` | The estate as one tree: the host, environments, monitors, the data plane, watches, policies, sinks. | <xref:Fathom.FathomHost> |
| Faces and add-ons | `Templates` (Zabbix, Prometheus), `Store` (EF Core history), `Analysis` (spikes, change points), `Dtls` (SNMPv3 over DTLS 1.2), `AspNetCore` (HTTP endpoints), `AgentX` (master and subagent), `Configuration` (YAML and the file stack), `Mib.Runtime` (compile MIBs at run time), `Compute` (aggregates over series), `Secrets.System`, `Secrets.AzureKeyVault`, `Secrets.HashiCorpVault`, `Secrets.Aws` (secret stores), `PowerShell` (the cmdlets). | |

Browse the namespaces in the table of contents.

What a registration call adds to a container is in [Dependency injection](../articles/reference/dependency-injection.md).

Looking for how to *use* something rather than what it is? Start with the
[cookbook](../articles/cookbook.md) — every recipe there is a passing test.
