# 8. Export a template

A plan is data — what to poll, how often — before any engine runs it, so it exports: as a Zabbix template
whose items poll the plan's objects at the plan's delay and whose tables become discovery rules, or as a
Prometheus `snmp_exporter` module. A variable set exports the same way.

## Prerequisites

A new `Program.cs` with the [Setup](index.md#setup) lines, then [step 2](02-the-environment.md#the-config)'s
config and host blocks, which make `fathom` and `environment`. The exporters are a project of their own:

```bash
dotnet add reference ../fathom/src/Fathom.Snmp.Templates/Fathom.Snmp.Templates.csproj
```

An exporter reads a plan or a set, and names it from the MIB:

<!-- snippet: tutorial-export-a-template-start -->
```csharp
SnmpMib mib = fathom.Mib;
IFathomTargetNode core = environment.Targets["core-1"];
```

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
SnmpVariableSet walked = await core.GetSubtreeAsync("system");
string module = new PrometheusTemplateExporter("acme").Export(walked, mib);
```

The output is a `modules:` document for `snmp_exporter`'s generator, with `lookups` for the tables' indexes. Because
Prometheus decides its own scrape schedule, `PrometheusTemplateExporter` exports what to walk and how to label indexes
(without a polling interval), whereas Zabbix templates carry the plan's `30s` delay.

## Verified against a real Zabbix

The lab suite (`tests/Fathom.Snmp.Integration.Tests/ZabbixLabTests.cs`) exports the plan above, imports it through
the Zabbix API, links it to a lab host, waits for Zabbix to poll, then reads the same plan with Fathom on the
same agent and compares the two readings value by value. Counters are compared monotonically because the two
engines read seconds apart; everything else exactly. Run it with the lab in the repository's `compose.yaml` (see [Verify a template in Zabbix](../how-to/verify-in-zabbix.md)).

## Next steps

[9. Keep history](09-keep-history.md).
