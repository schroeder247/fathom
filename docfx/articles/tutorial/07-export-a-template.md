<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
# 7. Export a template

A plan is data — what to poll, how often — before any engine runs it, so it exports: as a Zabbix template
whose items poll the plan's objects at the plan's delay and whose tables become discovery rules, or as a
Prometheus `snmp_exporter` module. A variable set exports the same way.

## Prerequisites

[Step 5](05-watch.md): `mib`, a plan; `core` from [step 4](04-the-environment.md). The exporters are
`src/Fathom.Snmp.Templates` (`using Fathom;` — the exporters share the root namespace).

## Zabbix

<!-- snippet: tutorial-export-a-template-zabbix -->
```csharp
var plan = new FathomPollPlan([mib.Reference("sysUpTime"), mib.Reference("sysName"), mib.Reference("ifTable")], TimeSpan.FromSeconds(30));
string yaml = new ZabbixTemplateExporter("Fathom lab round-trip", "Templates/Fathom lab").Export(plan, mib);
Console.WriteLine(yaml);
```

The output is a `zabbix_export` document an administrator imports unchanged (Data collection → Templates →
Import): a scalar becomes an item polling its instance (`sysName`, `1.3.6.1.2.1.1.5.0`, `SNMP_AGENT`, delay
`30s`); a table becomes a discovery rule (`ifTable.discovery`, `discovery[{#SNMPVALUE},...]`) with one item
prototype per column (`ifDescr[{#SNMPINDEX}]`) — never one item per row, which is what hand-written
templates get wrong the moment an interface is added.

## Prometheus

<!-- snippet: tutorial-export-a-template-prometheus -->
```csharp
SnmpVariableSet walked = await core.SnapshotAsync("system");
string module = new PrometheusTemplateExporter("acme").Export(walked, mib);
```

The output is a `modules:` document for `snmp_exporter`'s generator, with `lookups` for the tables' indexes.

## Verified against a real Zabbix

The lab suite (`tests/Fathom.Snmp.Integration.Tests/ZabbixLabTests.cs`) exports the plan above, imports it through
the Zabbix API, links it to a lab host, waits for Zabbix to poll, then reads the same plan with Fathom on the
same agent and compares the two readings value by value. Counters are compared monotonically because the two
engines read seconds apart; everything else exactly. Run it with the lab in the repository's `compose.yaml` (see [Verify a template in Zabbix](../how-to/verify-in-zabbix.md)).

## Next steps

[8. Configure from a file](08-configure-from-a-file.md).
