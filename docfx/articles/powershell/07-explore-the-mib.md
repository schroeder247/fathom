<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 7. Explore the MIB

The MIB (`SnmpMib` in the SDK) is the loaded corpus: names, OIDs and types. It is what turns
`1.3.6.1.2.1.1.5.0` into `sysName.0`, and it is why every example so far used names. The standard RFC
modules are compiled in, so names work at once, and you can browse them with no device at all.

## Prerequisites

- The module is imported ([step 0](00-install-and-lab-agent.md)). Only the last read needs the lab running,
  with the session's context `./samples/Lab/lab.yaml`; everything else is the MIB alone.

## Translate, both directions

```powershell
Resolve-SnmpName -Name sysName
Resolve-SnmpName -Name 1.3.6.1.2.1.1.5.0
```

```Output
1.3.6.1.2.1.1.5
sysName.0
```

A name gives its OID; an OID gives its name with the instance. Names pipe in, and an unknown one is one
error record, not a stop:

```powershell
'sysName.0', 'ifDescr.1', 'noSuchObjectName' | Resolve-SnmpName
```

```Output
1.3.6.1.2.1.1.5.0
1.3.6.1.2.1.2.2.1.2.1

Resolve-SnmpName: no loaded MIB defines 'noSuchObjectName'; load the module that does, or write the OID
```

## Describe an object

`Get-SnmpMibNode` is one node by name or OID: what registered it, its syntax, its access. `Oid` is the
typed `Oid`; `ToString()` renders it dotted.

```powershell
Get-SnmpMibNode -Name ifInOctets | Format-List -Property Name, @{ Name = 'Oid'; Expression = { $_.Oid.Text } }, Module, Kind, Syntax, Access
```

```Output
Name   : ifInOctets
Oid    : 1.3.6.1.2.1.2.2.1.10
Module : IF-MIB,RFC1213-MIB
Kind   : Column
Syntax : Counter32
Access : ReadOnly
```

Each node is a `MibNode`: `Kind` is `Scalar` (one instance, `.0`; its name reads it), `Column` (an instance per
row; its name reads them all), `Table`, `Row`, `Notification`, one of the structural kinds (`ModuleIdentity`,
`ObjectIdentity`, `ObjectGroup`, `NotificationGroup`, `ModuleCompliance`, `AgentCapabilities`) or `Node` (a branch
with no value of its own); `Module` names the module or modules that define it; `SyntaxName` is the textual
convention the SYNTAX clause named (`DisplayString`, `InterfaceIndex`); `Description`, `Units` and `DisplayHint`
carry what the module said when it was imported from text.

## List a subtree

```powershell
Get-SnmpMibNode -Subtree ifEntry | Format-Table -Property Name, Kind, Syntax, Access
```

```Output
Name                Kind Syntax                  Access
----                ---- ------                  ------
ifEntry              Row                  NotAccessible
ifIndex           Column Integer               ReadOnly
ifDescr           Column OctetString           ReadOnly
ifType            Column Integer               ReadOnly
ifMtu             Column Integer               ReadOnly
ifSpeed           Column Gauge32               ReadOnly
ifPhysAddress     Column OctetString           ReadOnly
ifAdminStatus     Column Integer              ReadWrite
ifOperStatus      Column Integer               ReadOnly
ifLastChange      Column TimeTicks             ReadOnly
ifInOctets        Column Counter32             ReadOnly
ifInUcastPkts     Column Counter32             ReadOnly
ifInNUcastPkts    Column Counter32             ReadOnly
ifInDiscards      Column Counter32             ReadOnly
ifInErrors        Column Counter32             ReadOnly
ifInUnknownProtos Column Counter32             ReadOnly
ifOutOctets       Column Counter32             ReadOnly
ifOutUcastPkts    Column Counter32             ReadOnly
ifOutNUcastPkts   Column Counter32             ReadOnly
ifOutDiscards     Column Counter32             ReadOnly
ifOutErrors       Column Counter32             ReadOnly
ifOutQLen         Column Gauge32               ReadOnly
ifSpecific        Column ObjectIdentifier      ReadOnly
```

Every column the MIB defines for a row, in tree order — compare it with the columns core-2 answered
in [step 2](02-walks-and-tables.md), and you have what the device does not implement. `-Subtree system`
lists the system group the same way.

## Load a vendor MIB

Device-specific names resolve once the vendor's module is in the corpus. To try it without a vendor, write
a small module of your own:

```powershell
New-Item -ItemType Directory -Path ./vendor-mibs -Force | Out-Null
@'
ACME-MIB DEFINITIONS ::= BEGIN
IMPORTS
    MODULE-IDENTITY, OBJECT-TYPE, Counter32 FROM SNMPv2-SMI
    DisplayString FROM SNMPv2-TC;
acmeMIB MODULE-IDENTITY
    LAST-UPDATED "202601010000Z"
    ORGANIZATION "Acme Networks"
    CONTACT-INFO "noc@example.invalid"
    DESCRIPTION  "Acme private objects."
    ::= { enterprises 9999 }
acmeSystem OBJECT IDENTIFIER ::= { acmeMIB 1 }
acmeSerial OBJECT-TYPE
    SYNTAX      DisplayString (SIZE (0..64))
    MAX-ACCESS  read-only
    STATUS      current
    DESCRIPTION "The chassis serial number."
    ::= { acmeSystem 1 }
acmeFanSpeed OBJECT-TYPE
    SYNTAX      Counter32
    MAX-ACCESS  read-only
    STATUS      current
    DESCRIPTION "Fan revolutions."
    ::= { acmeSystem 2 }
END
'@ | Set-Content -Path ./vendor-mibs/ACME-MIB.mib

Get-ChildItem -Path ./vendor-mibs -Filter *.mib | Import-SnmpMib -PassThru | Format-Table -Property Name, @{ Name = 'Oid'; Expression = { $_.Oid.Text } }, Kind, Syntax
Resolve-SnmpName -Name acmeSerial
(Get-FathomContext).Options.Mibs.Modules
```

```Output
Name         Oid                            Kind Syntax
----         ---                            ---- ------
acmeMIB      1.3.6.1.4.1.9999     ModuleIdentity
acmeSystem   1.3.6.1.4.1.9999.1             Node
acmeSerial   1.3.6.1.4.1.9999.1.1         Scalar OctetString
acmeFanSpeed 1.3.6.1.4.1.9999.1.2         Scalar Counter32

1.3.6.1.4.1.9999.1.1
./vendor-mibs/ACME-MIB.mib
```

An import is a word in the configuration: `Mibs.Modules` gains the path (or `Mibs.Directories`, for a
directory), and the context is realised again from it, so what the runspace resolves is what its configuration
says — `(Get-FathomContext).Options.Mibs.Modules` lists it. `-PassThru` emits the nodes that are new;
`-WhatIf` says what would be imported. The same word set directly is
`Set-FathomContext -Mibs @{ Directories = @('./vendor-mibs') }`, and in a configuration file it is the `Mibs`
section — [step 9](09-config-files.md).

A device that implements the module answers by the new names. The lab's switches do not hold `acmeSerial.0`,
so core-1 answers the exception, by name — but the name resolved:

```powershell
Get-SnmpValue -Target core-1 -Object acmeSerial
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             acmeSerial.0                 noSuchObject
```

## Names complete as you type

Every object parameter has an argument completer backed by the context's corpus: `Get-SnmpValue
-Target core-1 -Object sys` then Tab cycles `sysDescr`, `sysObjectID`, `sysUpTime`, with the OID
and the kind in the tooltip, and a name imported a moment ago completes too.

## Next steps

- [8. Export a template](08-export-a-template.md) — what you found is what you can export
- Reference: [Get-SnmpMibNode](../../powershell/Get-SnmpMibNode.md) · [Resolve-SnmpName](../../powershell/Resolve-SnmpName.md) · [Import-SnmpMib](../../powershell/Import-SnmpMib.md)
- The concept: [The MIB and names](../concepts/mib-and-names.md); typed MIBs in C#: [Use and author typed MIBs](../how-to/typed-mibs.md)
