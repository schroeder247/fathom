<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Configuration samples

One complete configuration file per everyday task, to copy and change. The
[configuration cookbook](../../docfx/articles/configuration-cookbook.md) shows each with what it needs beyond the file
and how to run and check it; [the configuration file](../../docfx/articles/reference/config-file.md) explains every key.

| File | Task |
| --- | --- |
| `monitor-the-core.yaml` | poll two data centres' switches, the core's interfaces more often |
| `snmpv3.yaml` | SNMPv3 with the passphrases in a credentials directory, not the file |
| `customers.yaml` | customers whose networks overlap, each reached from its own interface |
| `discover-a-subnet.yaml` | every address of a subnet a target, silent ones left alone |
| `map-the-network.yaml` | follow LLDP neighbours from a seed, inside one address space |
| `follow-the-routing.yaml` | follow OSPF neighbours and BGP peers from the core routers, inside one address space |
| `standards.yaml` | policies: no v1, the core on v3, an extra watch for Cisco, an audit |
| `alert-on-trouble.yaml` | warn when a port is down or a CPU is high, and poll faster while it is |
| `maintenance-window.yaml` | stop polling a site or a device without deleting it |
| `receive-traps.yaml` | traps and informs on port 162, with a buffer and a kept engine identity |
| `keep-history.yaml` | ninety days of history, and unusual values logged |
| `fragile-devices.yaml` | slow links and old agents: longer waits, fewer requests, a breaker |
| `large-estate.yaml` | thousands of devices: the socket set, spread polls, a breaker |
| `vendor-mibs.yaml` | vendor MIBs loaded, compiled and followed |
| `logging.yaml` | quiet logging, a buffer for failures, one site in detail |
| `serve-a-stand-in.yaml` | answer as a device being replaced, by source network |
| `agentx.yaml` | an AgentX master for snmpd's subagents, and a subagent of another snmpd |
| `http.yaml` | the estate over HTTP for dashboards |
| `overlay/` | one file for every stage, and a stage's differences beside it |

Beside each YAML but the overlay, a `.psd1` is the same recipe as a PowerShell hashtable, for a script:
`Set-FathomContext -Properties (Import-PowerShellDataFile ./samples/Configs/monitor-the-core.psd1)`.

The build reads every YAML here as a host does (`SampleConfigurationTests`) and every data file as a script does,
key for key against its YAML (`HashtableSampleTests`), so each works as written.
