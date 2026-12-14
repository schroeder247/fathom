<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 8. Export a template

A **template** is a monitoring definition for another system. `Export-SnmpTemplate` walks a device, keeps
what it actually answered, and writes that as a Zabbix template or a Prometheus `snmp_exporter` generator
module — so the template describes the device you have, not the MIB's idea of it.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`.

## From a device

```powershell
(Export-SnmpTemplate -Target core-1 -Format zabbix -Subtree system -TemplateName 'Lab switch') -split "`n" | Select-Object -First 18
```

```Output
zabbix_export:
  version: "6.4"
  template_groups:
  - uuid: 4e6527b7d8214d7e92ebc09f6bbc44e9
    name: Templates/Fathom
  templates:
  - uuid: b23ff533e4dc4ae3a35592b29403dba9
    template: Lab switch
    name: Lab switch
    groups:
    - name: Templates/Fathom
    items:
    - uuid: 234afabb86d148968d6c7c1a35ef08dd
      name: sysDescr
      type: SNMP_AGENT
      snmp_oid: 1.3.6.1.2.1.1.1.0
      key: sysDescr
      delay: 1m
```

One item per scalar the device answered under `system`, each with its OID, a key, and a value type from
the MIB's syntax. The output is one string; `| Set-Content -Path ./lab-switch.yaml` writes the file the
Zabbix importer reads.

## The whole device

Without `-Subtree` the walk is the whole of mib-2. A table the device implements becomes a discovery rule
with one item prototype per column, keyed by the row index:

```powershell
Export-SnmpTemplate -Target core-1 -Format zabbix -TemplateName 'Lab switch' | Set-Content -Path ./lab-switch.yaml
Select-String -Path ./lab-switch.yaml -Pattern 'discovery_rules|name: \w+Table$|snmp_oid: discovery' | Select-Object -ExpandProperty Line
```

```Output
    discovery_rules:
      name: sysORTable
      snmp_oid: discovery[{#SNMPVALUE},1.3.6.1.2.1.1.9.1.2]
      name: ifTable
      snmp_oid: discovery[{#SNMPVALUE},1.3.6.1.2.1.2.2.1.1]
      name: ipNetToPhysicalTable
      snmp_oid: discovery[{#SNMPVALUE},1.3.6.1.2.1.4.35.1.4]
      name: ospfNbrTable
      snmp_oid: discovery[{#SNMPVALUE},1.3.6.1.2.1.14.10.1.1]
      name: bgpPeerTable
      snmp_oid: discovery[{#SNMPVALUE},1.3.6.1.2.1.15.3.1.1]
      name: isisISAdjTable
      snmp_oid: discovery[{#SNMPVALUE},1.3.6.1.2.1.138.1.6.1.1.2]
      name: isisISAdjIPAddrTable
      snmp_oid: discovery[{#SNMPVALUE},1.3.6.1.2.1.138.1.6.3.1.2]
```

Seven tables on a lab switch: `sysORTable`, `ifTable`, IP-MIB's `ipNetToPhysicalTable` (its ARP cache), and
the routing tables it answers as a router -- its OSPF neighbours, BGP peers, and IS-IS adjacencies with their
addresses. LLDP-MIB is registered outside mib-2, under `1.0.8802`, so its tables are not in this walk.

## Choose the format

`prometheus` writes a generator module for `snmp_exporter`: the subtrees to walk, which its generator turns
into a full module with the MIB's help.

```powershell
Export-SnmpTemplate -Target core-1 -Format prometheus -Subtree system -TemplateName lab_switch
```

```Output
modules:
  lab_switch:
    walk:
    - 1.3.6.1.2.1.1.1
    - 1.3.6.1.2.1.1.2
    - 1.3.6.1.2.1.1.3
    - 1.3.6.1.2.1.1.4
    - 1.3.6.1.2.1.1.5
    - 1.3.6.1.2.1.1.6
    - 1.3.6.1.2.1.1.7
    - 1.3.6.1.2.1.1.8
    - 1.3.6.1.2.1.1.9
```

## Name it

`-TemplateName` is what the other system will call it; without it the target's own name is used, so a
target named in the context exports as itself:

```powershell
(Export-SnmpTemplate -Target core-2 -Format zabbix -Subtree system) -split "`n" | Select-String -Pattern 'template:'
```

```Output
    template: core-2
```

## What ends up in the template

Only what the device answered: an object the MIB defines and the device does not implement is not in the
template, which is the point. A vendor module imported in [step 7](07-explore-the-mib.md) names its objects
in the template too.

Whether the template polls the same values Fathom reads is a question for Zabbix itself:
[Verify a template in Zabbix](../how-to/verify-in-zabbix.md) imports one, links it to a host, and compares.

## Next steps

- [9. Configuration files](09-config-files.md)
- Reference: [Export-SnmpTemplate](../../powershell/Export-SnmpTemplate.md)
- The same in C#: [Export a template](../tutorial/07-export-a-template.md)
