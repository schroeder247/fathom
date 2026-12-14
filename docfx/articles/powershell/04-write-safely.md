<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# 4. Write safely

`Set-SnmpValue` performs an SNMP SET. A write changes a production device, so the cmdlet asks first, and
the value it sends is typed by the MIB.

> [!WARNING]
> Fathom is open-source software ([Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/)), provided as is,
> without warranty; use it at your own risk. Run these steps against the lab, not a production device.

## Prerequisites

- The lab from [step 0](00-install-and-lab-agent.md) is running, and the session's context is
  `./samples/Lab/lab.yaml`, so `core-1` and `core-2` are names ([step 3](03-targets-and-sessions.md)).

## Look before you write

```powershell
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 6' -WhatIf
Get-SnmpValue -Target core-1 -Object sysLocation
```

```Output
What if: Performing the operation "Set SNMP value" on target "core-1 sysLocation.0".

Target             Object                       Value
------             ------                       -----
core-1             sysLocation.0                dc-a, rack 4
```

`-WhatIf` describes the write — which object, on which target — and sends nothing, so the read that follows
still finds rack 4. A scalar's name means its one instance both ways: the write changes `sysLocation.0`, and
`-WhatIf` names it; the read of `sysLocation` reads it.

## Write, and read it back

```powershell
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 6' -Confirm:$false
Get-SnmpValue -Target core-1 -Object sysLocation
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysLocation.0                dc-a, rack 6
core-1             sysLocation.0                dc-a, rack 6
```

The cmdlet emits the sample the agent answered with — the value as it now stands — and the read agrees.
Without `-Confirm:$false` it asks, even when `$ConfirmPreference` has not been lowered, because its impact
is High.

## The value is typed by the MIB

`-Value` is text; the MIB's syntax for the object decides what travels:

```powershell
(Set-SnmpValue -Target core-1 -Object ifAdminStatus.2 -Value 2 -Confirm:$false).Raw.Type
(Set-SnmpValue -Target core-1 -Object sysContact -Value 'netops@example.net' -Confirm:$false).Raw.Type
Get-SnmpTable -Target core-1 -Table ifTable | Format-Table -Property IfIndex, ifDescr, ifAdminStatus, ifOperStatus
```

```Output
Integer
OctetString

IfIndex IfDescr IfAdminStatus IfOperStatus
------- ------- ------------- ------------
      1 Gi1/0/1            Up           Up
      2 Gi1/0/2          Down         Down
```

`2` went as an INTEGER because `ifAdminStatus` is one, and core-1's second port is now administratively
down; the contact went as an OCTET STRING. An enumerated INTEGER takes its label as well as its number — `-Value down`
writes the same `2` — and a word its enumeration does not name is refused before anything is sent, naming the
labels it does ([Set-SnmpValue](../../powershell/Set-SnmpValue.md), example 6).

## What an agent may refuse

An agent judges a write before it applies any of it (RFC 3416 §4.2.5): an object whose MAX-ACCESS is not
read-write answers `notWritable`, a value of another type than the object carries answers `wrongType`, and
a list of several bindings is written all or nothing. The lab judges the same way, from the MIB:

```powershell
try { Set-SnmpValue -Target core-1 -Object sysDescr -Value 'renamed' -Confirm:$false -ErrorAction Stop }
catch { $_.Exception.Message }
Get-SnmpValue -Target core-1 -Object sysDescr
```

```Output
agent returned error-status 17 (notWritable) at index 1

Target             Object                       Value
------             ------                       -----
core-1             sysDescr.0                   Fathom lab switch
```

The answer is the SDK's `SnmpErrorException`, naming the status and the binding it refused, and the object
is as it was. Without `-ErrorAction Stop` it is a non-terminating error, like a device that does not answer
([about_Fathom](../../powershell/about_Fathom.md)). The rules are on the
[RFC conformance](../reference/rfc-conformance.md) page.

## Write across the tree

The tree pipes into a write as it does into a read, and `-WhatIf` lists every target it would touch:

```powershell
(Get-FathomContext).Environments | Set-SnmpValue -Object sysLocation -Value 'dc-a, rack 9' -WhatIf
```

```Output
What if: Performing the operation "Set SNMP value" on target "core-1 sysLocation.0".
What if: Performing the operation "Set SNMP value" on target "core-2 sysLocation.0".
```

Each target is asked about in turn; `-Confirm:$false` writes them one after another.

## A community that permits it

Most devices write under a community other than the one they read under. Beside a name, `-Community`
overrides the configuration's word for that call. A community the agent does not know is met with silence, as
SNMP requires, so a wrong one reads exactly like a device that is down:

```powershell
Set-SnmpValue -Target core-1 -Object sysLocation -Value 'dc-a, rack 9' -Community private -Timeout 1s -Confirm:$false -ErrorVariable failed -ErrorAction SilentlyContinue
$failed.CategoryInfo.Category
$failed.Exception.Message
```

```Output
ConnectionError
'127.0.0.1:1161' did not answer within 2s (2 attempts of 1s)
```

The lab answers `public` only, so `private` gets silence: a `ConnectionError` naming the address it waited
on. In a configuration, give the target its write community and keep the read one on
the scope, or give the call `-Community`.

## Put the lab back

The next steps expect the lab as it started:

```powershell
$restore = @(
    @{ Object = 'sysLocation'; Value = 'dc-a, rack 4' }
    @{ Object = 'sysContact'; Value = 'noc@example.net' }
    @{ Object = 'ifAdminStatus.2'; Value = '1' }
)
foreach ($write in $restore) { Set-SnmpValue -Target core-1 @write -Confirm:$false }
```

```Output
Target             Object                       Value
------             ------                       -----
core-1             sysLocation.0                dc-a, rack 4
core-1             sysContact.0                 noc@example.net
core-1             ifAdminStatus.2              up
```

## Next steps

- [5. SNMPv3](05-snmpv3.md)
- Reference: [Set-SnmpValue](../../powershell/Set-SnmpValue.md)
- The same in C#: [Write safely](../how-to/write-safely.md)
