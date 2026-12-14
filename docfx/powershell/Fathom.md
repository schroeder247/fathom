---
Module Name: Fathom.Snmp
Module Guid: f47b0f2e-4d3a-4c5a-9c1e-6a2f7c8d1b30
Help Version: 0.1.0.0
Locale: en-US
---

# Fathom Module
## Description
The Fathom module is the PowerShell surface of the Fathom SNMP SDK: twenty-nine cmdlets that hold a **context**, build the **configuration** it is made from, read, walk, tabulate, write and probe devices, explore the network a device describes, watch values as they are polled, explore the MIB, and export what a device implements as a monitoring template. Every cmdlet emits the SDK's own objects rather than text, so `Where-Object`, `Sort-Object`, `Export-Csv` and `Format-Table` work on SNMP data with nothing in between. Once a context is set, the `Fathom:` drive is its tree.

The rules every cmdlet shares — the one context a runspace holds, which target a call addresses, how a failure is reported, how secrets are handled, how an interval binds, and the lab every example runs against — are written once in [about_Fathom](about_Fathom.md); each cmdlet page below documents only that cmdlet. Every example on these pages is run by the build against that lab. For task-sized recipes, see the [PowerShell cookbook](../articles/powershell/cookbook.md).

## The context
### [Set-FathomContext](Set-FathomContext.md)
Realise a configuration — a hashtable, a JSON or YAML file, or the configuration's keys as parameters — as the runspace's context, or write keys into the current one in place.

### [Get-FathomContext](Get-FathomContext.md)
The runspace's context: its environments, plane, status, channels, receivers, senders, agents and MIB, and the configuration itself.

### [Get-FathomConfiguration](Get-FathomConfiguration.md)
The configuration as written, every key in force with the source that supplied it, or one target's settled words with where each came from.

## The configuration
### [New-FathomConfiguration](New-FathomConfiguration.md)
Start a configuration, empty or from a hashtable, to build a verb at a time down the pipeline.

### [Add-FathomEnvironment](Add-FathomEnvironment.md)
Add an environment — an address space — and the reach words everything beneath it inherits.

### [Add-FathomScope](Add-FathomScope.md)
Add a scope under an environment: a group of targets, the same words narrowed, or a place to discover targets from.

### [Add-SnmpTarget](Add-SnmpTarget.md)
Add a device by name and address, from parameters or from any object with a name and an address.

### [Add-SnmpUser](Add-SnmpUser.md)
Add an SNMPv3 user, with every secret held as a secure string.

### [Add-FathomWatch](Add-FathomWatch.md)
Add a watch: what to collect, how often, from which devices, and the rules on what comes back.

### [Add-FathomPolicy](Add-FathomPolicy.md)
Add a policy: a condition that selects devices wherever the tree put them, and its effect.

### [Add-FathomSink](Add-FathomSink.md)
Add a sink: where the data goes, and which of it.

### [Set-SnmpIdentify](Set-SnmpIdentify.md)
Say when the tree asks its devices what they are: at start, on a period, and how many cables out.

### [Export-FathomConfiguration](Export-FathomConfiguration.md)
Write a configuration to a JSON or YAML file, without its secrets unless asked.

### [Import-FathomConfiguration](Import-FathomConfiguration.md)
Read a configuration from a JSON or YAML file — the same file the SDK and the CLI read.

## Read and write
### [Get-SnmpValue](Get-SnmpValue.md)
Read one or more objects from a device in one GET, by MIB name or by OID.

### [Invoke-SnmpWalk](Invoke-SnmpWalk.md)
Walk a subtree of a device, one sample per object.

### [Get-SnmpTable](Get-SnmpTable.md)
Read a conceptual table as rows: its compiled records when the context knows the table as a type, else the SDK's generic rows.

### [Get-SnmpModule](Get-SnmpModule.md)
Read a whole MIB module from a device into its compiled object, its tables keyed by their typed INDEX.

### [Set-SnmpValue](Set-SnmpValue.md)
Write one object, typed by its MIB syntax, with -WhatIf and -Confirm.

### [Test-SnmpTarget](Test-SnmpTarget.md)
Is it there, and is it an agent: a ping, then one read.

## Explore the network
### [Get-SnmpIdentity](Get-SnmpIdentity.md)
What a device says it is — its sysObjectID, vendor and the modules it implements — or what every device in the context says.

### [Get-SnmpNeighbor](Get-SnmpNeighbor.md)
Who is on each port of a device, over LLDP, and how they are reached.

### [Get-SnmpRoutingNeighbor](Get-SnmpRoutingNeighbor.md)
Who a router talks routing to: its OSPF neighbours, BGP peers and IS-IS adjacencies, every state.

### [Get-SnmpLink](Get-SnmpLink.md)
The cables between the devices of a scope.

### [Get-SnmpArpEntry](Get-SnmpArpEntry.md)
A device's ARP cache: which address is at which MAC, on which interface.

### [Find-SnmpDevice](Find-SnmpDevice.md)
Follow the cables: identify every device, and make its neighbours targets, that many hops out.

## Watch and listen
### [Watch-SnmpValue](Watch-SnmpValue.md)
The data plane, live: every sample the configuration's watches produce, filtered, until you stop it.

### [Receive-SnmpTrap](Receive-SnmpTrap.md)
The traps and informs a receiver hears, as they arrive, until you stop it.

### [Send-SnmpTrap](Send-SnmpTrap.md)
A trap, or an inform the manager acknowledges, sent to a manager: the notification by its MIB name, its varbinds typed by the MIB.

## The MIB
### [Get-SnmpMibNode](Get-SnmpMibNode.md)
What the MIB says about one object, or every node beneath a branch.

### [Resolve-SnmpName](Resolve-SnmpName.md)
A name to its OID, or an OID to the name it means.

### [Import-SnmpMib](Import-SnmpMib.md)
Add MIB modules to the context from a file or a directory, so their names resolve and complete.

## Credentials and templates
### [ConvertTo-SnmpUsmKey](ConvertTo-SnmpUsmKey.md)
Expand an SNMPv3 passphrase to the key a secret store should hold instead.

### [Export-SnmpTemplate](Export-SnmpTemplate.md)
Export what a device or a scope implements as a Zabbix or Prometheus template.
