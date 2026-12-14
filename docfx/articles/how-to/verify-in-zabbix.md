<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# Verify a template in Zabbix

A template that imports is not proof of anything; a template that polls the same values Fathom reads is.
This guide runs that proof: a poll plan is exported, imported into a real Zabbix through its API, linked to
a host, and Zabbix's values are compared item by item with Fathom's read of the same agent. Then everything
the test created is removed. It is a test in the repository, so it runs the same way every time.

## Prerequisites

- The repository, and Docker or Podman.
- A Zabbix lab: a Zabbix 7.x server reachable over HTTP, and SNMP agents it can poll. The reference lab is
  what the repository's `compose.yaml` starts (profile `lab`): one network with Zabbix 7.4 and six net-snmp agents. Any Zabbix
  and any agents work if you set the keys below.
- The SDK ships no Zabbix client. The test talks JSON-RPC through a small `HttpClient` wrapper of its own;
  the SDK's job ends at the document Zabbix imports.

## What the lab provides

| Piece | Reference value | Purpose |
| --- | --- | --- |
| Zabbix API | `http://10.99.7.10:8080/api_jsonrpc.php` | import, link, read back, clean up |
| API user | `Admin` / `zabbix` (the lab's throwaway login) | `user.login`, then `Authorization: Bearer` |
| SNMP agents | `10.99.7.101` to `10.99.7.106`, v2c community `public`, v3 user `zbxmon` | what both engines read |
| A Zabbix host | `lab-fw-edge-06`, SNMP interface `10.99.7.106` | where the template is linked |
| The network | `10.99.7.96/27` | what a sweep names |

## Run it

```text
docker compose --profile lab up -d --build
docker compose exec workspace tests/Fathom.Snmp.Integration.Tests/lab/test.sh
```

The first command starts the lab with Docker or Podman (`podman compose` takes the same arguments). The second runs
the facts **in the `workspace` container, which is on the lab network**, so the agents are reachable at their own
addresses whatever the engine: rootless, in a VM on macOS or Windows, or native on Linux. It waits for Zabbix,
creates the host the round-trip links to when it is missing, and sets `FATHOM_LAB=1`. The lab facts skip unless
that variable is set and the first agent answers, so the ordinary test run stays green on a machine without a lab.
The nightly `Lab` workflow runs exactly these two commands; `docker compose --profile lab down` stops the lab.

Output (abridged):

```text
passed Fathom.Integration.Tests.LabTests.The_six_lab_agents_read_as_one_environment
passed Fathom.Integration.Tests.LabTests.A_sweep_of_the_lab_network_finds_exactly_the_agents
passed Fathom.Integration.Tests.LabTests.A_v3_agent_answers_an_authPriv_read_and_refuses_the_wrong_passphrase
passed Fathom.Integration.Tests.LabTests.A_walk_of_ifTable_shapes_as_a_table
passed Fathom.Integration.Tests.LabTests.A_probe_says_the_agent_answers
passed Fathom.Integration.Tests.LabTests.The_lab_polled_as_a_service_reports_every_agent_answering
passed Fathom.Integration.Tests.LabTests.Net_snmp_traps_and_informs_arrive_at_the_receiver_and_the_inform_is_acknowledged
passed Fathom.Integration.Tests.ZabbixLabTests.A_plan_exported_to_zabbix_polls_the_same_values_fathom_reads
  ok        sysUpTime                    zabbix=727542                   fathom=02:01:18.52
  ok        sysName                      zabbix=lab-fw-edge-06           fathom=lab-fw-edge-06
  ok        ifDescr[2]                   zabbix=eth0                     fathom=eth0
  ok        ifPhysAddress[2]             zabbix=22:66:cc:b5:94:a7        fathom=2266CCB594A7
  ok        ifInOctets[2]                zabbix=152255                   fathom=153138
```

## What the test does

**The environment.** Six agents become one context, and one read returns six names — the
[Cookbook](../cookbook.md)'s recipe 4 against real containers. A sweep of the network
(`Discover: 10.99.7.96/27`) finds exactly those six, and `context.Status.Answering` says so.

**The plan and its export.** A plan of `sysUpTime.0`, `sysName.0` and `ifTable` every thirty seconds,
exported with its interval (`mib` is the context's, from the Setup block of [Compose a request](compose-a-request.md#prerequisites)):

<!-- snippet: verify-in-zabbix-export-the-plan -->
```csharp
var plan = new FathomPollPlan([mib.Reference("sysUpTime"), mib.Reference("sysName"), mib.Reference("ifTable")], TimeSpan.FromSeconds(30));
string yaml = new ZabbixTemplateExporter("Fathom lab round-trip", "Templates/Fathom lab").Export(plan, mib);
```

**Into Zabbix.** Through the API, exactly what an administrator clicks through: `configuration.import`
with the YAML (creating the template group, the template, its items and its discovery rule),
`host.massadd` to link the template to the host, then `task.create` ("execute now") on the items and the
rule to shorten the wait. The test waits until discovery has created the per-row `ifTable` items and every
item has a value.

**Fathom's reading.** The same agent, through a channel from the context: `ReadAsync` for the two scalars
and `WalkAsync` shaped by `SnmpTable.Shape` for the table.

**The comparison.** For every Zabbix item whose key Fathom exported (`sysName`, `ifDescr[2]`, ...) the key
names the object and the row, and the two values are compared by SMI type, because the two engines render
differently:

| SMI type | Rule | Why |
| --- | --- | --- |
| OCTET STRING | equal as text, or as `aa:bb:cc` / `aa bb cc` hex | Zabbix renders a `PhysAddress` through its display hint |
| INTEGER, Gauge32 | numerically equal | Zabbix stores an `INTEGER` item as a float |
| Counter32, Counter64, TimeTicks | Zabbix's value is at most Fathom's | Zabbix read first; a counter moves on |
| OBJECT IDENTIFIER | the same OID | Zabbix renders `SNMPv2-SMI::zeroDotZero`; the name resolves through the MIB |

The test asserts: every imported item supported by Zabbix; the two scalars and at least one discovered
row compared; no mismatches.

**Clean-up.** In a `finally`, whatever happened: `host.massremove`, `template.delete`,
`templategroup.delete`. A run that died half-way is cleaned at the start of the next.
`FATHOM_LAB_KEEP=1` keeps the objects to look at.

## Point it at your own Zabbix

Every value is an environment variable with the reference lab's default. Set what differs:

| Key | Default | Meaning |
| --- | --- | --- |
| `FATHOM_LAB` | unset | `1` enables the lab facts (the script sets it) |
| `FATHOM_LAB_ZABBIX_URL` | `http://10.99.7.10:8080/api_jsonrpc.php` | the JSON-RPC endpoint |
| `FATHOM_LAB_ZABBIX_USER` | `Admin` | an API user allowed to import templates and link hosts |
| `FATHOM_LAB_ZABBIX_PASSWORD` | `zabbix` | its password |
| `FATHOM_LAB_ZABBIX_HOST` | `lab-fw-edge-06` | the Zabbix host to link to; its SNMP interface must be one of the agents |
| `FATHOM_LAB_AGENTS` | `10.99.7.101,...,10.99.7.106` | the SNMP agents, comma-separated |
| `FATHOM_LAB_NETWORK` | `10.99.7.96/27` | the network the sweep fact names |
| `FATHOM_LAB_COMMUNITY` | `public` | the v2c community |
| `FATHOM_LAB_V3_USER`, `FATHOM_LAB_V3_AUTH`, `FATHOM_LAB_V3_PRIV` | `zbxmon` and its passphrases | the v3 user the agents know |
| `FATHOM_LAB_SELF` | `10.99.7.2` | this process's address on the lab network, where traps are sent |
| `FATHOM_LAB_SNMP_EXPORTER` | `http://10.99.7.20:9116` | the snmp_exporter serving the module the CLI exported |

Pass a variable into the workspace with `docker compose exec -e NAME=value workspace ...`. Do not put a real
password in a script committed to source control; export it in the shell that runs the script. The Zabbix host must be monitored by a server or proxy that can reach the agents; "execute now"
works only for server-monitored hosts, and the test falls back to waiting for the plan's own delay where it
is declined.

## Next steps

- [Test SNMP code](test-snmp-code.md)
- [Use the CLI](cli.md) — `fathom export` writes the same template from a terminal
