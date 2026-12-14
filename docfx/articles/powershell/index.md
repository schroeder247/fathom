<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. If a copy of the MPL was not distributed with this
file, You can obtain one at https://mozilla.org/MPL/2.0/.
SPDX-FileCopyrightText: 2026 Fathom contributors
SPDX-License-Identifier: MPL-2.0
-->
<!-- examples: run against samples/Lab by DocumentationExampleTests -->
# Fathom for PowerShell

SNMP from the prompt, as objects. Every cmdlet emits a typed object rather than text, so the shell's own
verbs — `Where-Object`, `Sort-Object`, `Export-Csv`, `Format-Table` — work on SNMP data with nothing in
between. Which port on the lab's `core-2` has received the most:

```powershell
Get-SnmpTable -Target core-2 -Table ifTable | Sort-Object -Property ifInOctets -Descending | Select-Object -First 1 -Property ifDescr, ifInOctets
```

```Output
IfDescr  IfInOctets
-------  ----------
Gi1/0/24 7340032
```

The module is built from the repository and imported from its build output; [step 0](00-install-and-lab-agent.md)
shows how, and starts the lab every example runs against.

## The path

Fourteen numbered steps, each building on the one before, none needing hardware: step 0 starts the lab —
two switches served on your own machine — and every later step reads, writes, probes or configures it.

| Step | You will | Cmdlets |
| --- | --- | --- |
| [0. Install and start the lab](00-install-and-lab-agent.md) | build, import, start the lab, point the session at it, read a value | `Set-FathomContext`, `Get-SnmpValue`, `Test-SnmpTarget` |
| [1. Read a device](01-read-a-device.md) | read one object, several in one request; compute with the value; handle a target that does not answer | `Get-SnmpValue` |
| [2. Walk and read tables](02-walks-and-tables.md) | stream a subtree; read a conceptual table as rows | `Invoke-SnmpWalk`, `Get-SnmpTable` |
| [3. Targets and the context](03-targets-and-sessions.md) | look inside the context, read across its tree, write the configuration and edit it live | `Get-FathomContext`, `Set-FathomContext` |
| [4. Write safely](04-write-safely.md) | rehearse a write, then do it | `Set-SnmpValue` |
| [5. SNMPv3](05-snmpv3.md) | read through a v3 user the configuration declares | `Set-FathomContext -Security` |
| [6. Traps and informs](06-traps.md) | bind a receiver from the configuration; send a trap and an inform; read what arrived | `Set-FathomContext -Receivers`, `Receive-SnmpTrap` |
| [7. Explore the MIB](07-explore-the-mib.md) | translate names, describe objects, list a subtree, load a vendor MIB | `Resolve-SnmpName`, `Get-SnmpMibNode`, `Import-SnmpMib` |
| [8. Export a template](08-export-a-template.md) | turn what a device implements into a Zabbix or Prometheus template | `Export-SnmpTemplate` |
| [9. Configuration files](09-config-files.md) | run the same file a service runs, and follow it as it changes | `Set-FathomContext -Path` |
| [10. Watch continuously](10-watch-continuously.md) | poll every target on an interval; read the status and the latest values | `Set-FathomContext -Watches`, `Watch-SnmpValue` |
| [11. Compare and test](11-compare-and-test.md) | find what changed between two reads; check which devices answer | `Test-SnmpTarget` |
| [12. Build a configuration in the shell](12-build-a-configuration.md) | write the configuration a verb at a time | `New-FathomConfiguration`, `Add-FathomEnvironment`, `Add-SnmpTarget`, `Add-FathomWatch` |
| [13. Explore the drive](13-explore-the-drive.md) | walk the context's tree, a device's neighbours and its ARP cache as the `Fathom:` drive | `Get-ChildItem -Path Fathom:\` |

For one task at a time, see the [PowerShell cookbook](cookbook.md); for one cmdlet's parameters, the
[cmdlet reference](../../powershell/Fathom.md); the rules every cmdlet shares are in
[about_Fathom](../../powershell/about_Fathom.md).

## Three ways to name a device

Every device cmdlet (`Get-SnmpValue`, `Invoke-SnmpWalk`, `Get-SnmpTable`, `Set-SnmpValue`,
`Test-SnmpTarget`, `Export-SnmpTemplate`) takes the **target** — where and how to reach one device — as an
address with the connection words on the call, as a name the context's configuration declares, or as the
context's tree piped in. They differ only in how much you have set up;
[about_Fathom](../../powershell/about_Fathom.md#which-target-a-call-addresses) shows all three side by side.
Step 1 uses names and an address, step 3 the tree, and step 9 is where the configuration comes from a file.

## The shell is a builder, and the environment is a drive

The configuration is written a verb at a time (`New-FathomConfiguration | Add-FathomEnvironment -Name lab | Add-FathomScope …`),
targets come from any object with a name and an address (`Import-Csv -Path hosts.csv | Add-SnmpTarget …`),
and once the context is set, `Fathom:\` is the tree: `Set-Location -Path Fathom:\lab\dc-a\core-1\neighbors\core-2`
walks a cable. [12. Build a configuration in the shell](12-build-a-configuration.md) · [13. Explore the drive](13-explore-the-drive.md).

## Two words that recur

The **context** (`FathomContext`) is a runspace's root: its **configuration** — the one configuration model,
written as a hashtable, a file or the keys of `Set-FathomContext` — realised as **environments** of scopes
and targets, with the plane its `Watches` section declares and the MIB names resolve against. A runspace
has exactly one; the runspace is the session. Nothing a cmdlet does happens outside it.

## License and warranty

Fathom is open-source software, licensed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).
It is provided **"as is", without warranty of any kind**, and you use it **at your own risk**: the authors
are not liable for any outage, data loss or misconfiguration that results from using it. Try it against a
lab agent before you point it at production devices — a write (`Set-SnmpValue`, a SET from the SDK) changes a device's live configuration.
