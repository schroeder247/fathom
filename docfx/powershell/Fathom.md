---
Module Name: Fathom.Snmp
Module Guid: f47b0f2e-4d3a-4c5a-9c1e-6a2f7c8d1b30
Help Version: 0.1.0.0
Locale: en-US
---

# Fathom Module
## Description
The Fathom module is the PowerShell surface of the Fathom SNMP SDK: cmdlets that hold a **context**, build the **configuration** it is made from, read, walk, tabulate, write and probe devices, explore the network a device describes, watch values as they are polled, explore the MIB, and export what a device implements as a monitoring template. Every cmdlet emits the SDK's own objects rather than text, so `Where-Object`, `Sort-Object`, `Export-Csv` and `Format-Table` work on SNMP data with nothing in between.

The rules every cmdlet shares — the one context a runspace holds, which target a call addresses, how a failure is reported, how secrets are handled, how an interval binds, and the lab every example runs against — are written once in [about_Fathom](about_Fathom.md); each cmdlet page below documents only that cmdlet. Every example on these pages is run by the build against that lab. For task-sized recipes, see the [PowerShell cookbook](../articles/powershell/cookbook.md).

## The context
### [Set-FathomContext](Set-FathomContext.md)
Make a context the runspace's: one read from a file, or one piped in.

### [Get-FathomContext](Get-FathomContext.md)
The runspace's context: its environments, plane, status, channels, receivers, senders, agents and MIB, and the configuration itself.

### [New-FathomContext](New-FathomContext.md)
A context beside the session's, read from a file or empty, for any cmdlet's -Context.

### [Save-FathomContext](Save-FathomContext.md)
Write the context's configuration, and everything written in place, to its file.

### [Get-FathomConfiguration](Get-FathomConfiguration.md)
The configuration as written, every key in force with the source that supplied it, or one target's settled words with where each came from.

### [Get-FathomInForce](Get-FathomInForce.md)
List what is in force at a device, and the level that put it there.

## The configuration, a noun at a time
Each section of the configuration has its noun and four verbs; each writes the context in place.

### [Get-FathomEnvironment](Get-FathomEnvironment.md)
List an environment: an address space, and the words everything in it inherits.

### [Add-FathomEnvironment](Add-FathomEnvironment.md)
Put in an environment: an address space, and the words everything in it inherits.

### [Set-FathomEnvironment](Set-FathomEnvironment.md)
Change an environment: an address space, and the words everything in it inherits.

### [Remove-FathomEnvironment](Remove-FathomEnvironment.md)
Take out an environment: an address space, and the words everything in it inherits.

### [Get-FathomScope](Get-FathomScope.md)
List a scope beneath an environment: a site, a rack, a group that shares words.

### [Add-FathomScope](Add-FathomScope.md)
Put in a scope beneath an environment: a site, a rack, a group that shares words.

### [Set-FathomScope](Set-FathomScope.md)
Change a scope beneath an environment: a site, a rack, a group that shares words.

### [Remove-FathomScope](Remove-FathomScope.md)
Take out a scope beneath an environment: a site, a rack, a group that shares words.

### [Get-SnmpTarget](Get-SnmpTarget.md)
List a device, by name and address, from parameters or any object with a name and an address.

### [Add-SnmpTarget](Add-SnmpTarget.md)
Put in a device, by name and address, from parameters or any object with a name and an address.

### [Set-SnmpTarget](Set-SnmpTarget.md)
Change a device, by name and address, from parameters or any object with a name and an address.

### [Remove-SnmpTarget](Remove-SnmpTarget.md)
Take out a device, by name and address, from parameters or any object with a name and an address.

### [Get-SnmpUser](Get-SnmpUser.md)
List an SNMPv3 user, every secret held as a secure string.

### [Add-SnmpUser](Add-SnmpUser.md)
Put in an SNMPv3 user, every secret held as a secure string.

### [Set-SnmpUser](Set-SnmpUser.md)
Change an SNMPv3 user, every secret held as a secure string.

### [Remove-SnmpUser](Remove-SnmpUser.md)
Take out an SNMPv3 user, every secret held as a secure string.

### [Get-FathomWatch](Get-FathomWatch.md)
List a watch: a named subscription to what the context pulls.

### [Add-FathomWatch](Add-FathomWatch.md)
Put in a watch: a named subscription to what the context pulls.

### [Set-FathomWatch](Set-FathomWatch.md)
Change a watch: a named subscription to what the context pulls.

### [Remove-FathomWatch](Remove-FathomWatch.md)
Take out a watch: a named subscription to what the context pulls.

### [Get-FathomPolicy](Get-FathomPolicy.md)
List a policy: a condition over the device and its effect, in force where a level assigns it.

### [Add-FathomPolicy](Add-FathomPolicy.md)
Put in a policy: a condition over the device and its effect, in force where a level assigns it.

### [Set-FathomPolicy](Set-FathomPolicy.md)
Change a policy: a condition over the device and its effect, in force where a level assigns it.

### [Remove-FathomPolicy](Remove-FathomPolicy.md)
Take out a policy: a condition over the device and its effect, in force where a level assigns it.

### [Get-FathomSink](Get-FathomSink.md)
List a sink: where the samples the watches feed it go.

### [Add-FathomSink](Add-FathomSink.md)
Put in a sink: where the samples the watches feed it go.

### [Set-FathomSink](Set-FathomSink.md)
Change a sink: where the samples the watches feed it go.

### [Remove-FathomSink](Remove-FathomSink.md)
Take out a sink: where the samples the watches feed it go.

### [Get-FathomSecretStore](Get-FathomSecretStore.md)
List a secret store: where the secrets the configuration refers to are kept.

### [Add-FathomSecretStore](Add-FathomSecretStore.md)
Put in a secret store: where the secrets the configuration refers to are kept.

### [Set-FathomSecretStore](Set-FathomSecretStore.md)
Change a secret store: where the secrets the configuration refers to are kept.

### [Remove-FathomSecretStore](Remove-FathomSecretStore.md)
Take out a secret store: where the secrets the configuration refers to are kept.

### [Get-SnmpAgent](Get-SnmpAgent.md)
The agents the context serves, and where each answers.

### [Add-SnmpAgent](Add-SnmpAgent.md)
Put an agent in the context: it serves from then on.

### [Set-SnmpAgent](Set-SnmpAgent.md)
Change an agent: the words given, over what it said.

### [Remove-SnmpAgent](Remove-SnmpAgent.md)
Take an agent out of the context: its socket closes.

### [Set-SnmpIdentify](Set-SnmpIdentify.md)
Say when the tree asks its devices what they are: at start, on a period, and how many cables out.

### [Export-FathomConfiguration](Export-FathomConfiguration.md)
Write a configuration to a JSON or YAML file, without its secrets unless asked.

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

### [Compare-SnmpValue](Compare-SnmpValue.md)
What differs between two reads: one device across time, or two devices built alike.

## Explore the network
### [Get-SnmpIdentity](Get-SnmpIdentity.md)
What a device says it is — its sysObjectID, vendor and the modules it implements — or what every device in the context says.

### [Get-SnmpNeighbor](Get-SnmpNeighbor.md)
Who is on each port of a device, over LLDP, and how they are reached.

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
Send a trap, or an inform, to a manager.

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

## Recordings
### [Export-SnmpSnapshot](Export-SnmpSnapshot.md)
Record what a device answers as a `.snmprec` file, which `fathom serve`, snmpsim and LibreNMS play back.

### [Import-SnmpSnapshot](Import-SnmpSnapshot.md)
Read a `.snmprec` recording as the variables it holds.
