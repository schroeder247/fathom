# Coming from Net-SNMP

If your hands already know `snmpget` and `snmpwalk`, this is the translation. Each row is the same task in the
`fathom` CLI, in PowerShell and in C#. Options are long words, never Net-SNMP's letters, and a target can be an
address or, with a config, a name.

| Net-SNMP | `fathom` CLI | PowerShell | C# |
| --- | --- | --- | --- |
| `snmpget -v2c -c public host sysName.0` | `fathom get host sysName --community public` | `Get-SnmpValue -Target host -Object sysName -Community public` | `GetVariablesAsync(["sysName"])` |
| `snmpbulkget -Cn1 -Cr10` | | `Get-SnmpValue -Target host -Object sysUpTime, ifDescr -NonRepeaters 1 -MaxRepetitions 10` | a walk and a table read use GETBULK for you |
| `snmpgetnext` | `fathom get host ifIndex --next` | `Get-SnmpValue -Target host -Object ifIndex -Next` | `GetNextAsync` |
| `snmpwalk`, `snmpbulkwalk` | `fathom walk host system` | `Invoke-SnmpWalk -Target host -Subtree system` | `WalkAsync("system")` |
| `snmptable` | `fathom table host ifTable`, or `get` or `walk` of a table | `Get-SnmpTable -Target host -Table ifTable` | `GetTableAsync("ifTable")` |
| `snmpset` | `fathom set host sysLocation "rack 9"` | `Set-SnmpValue -Target host -Object sysLocation -Value 'rack 9'` | `SetAsync` |
| `snmpstatus`, a ping | `fathom probe host` | `Test-SnmpTarget -Target host` | `SnmpProbe` |
| `snmptranslate -On sysName` | `fathom resolve sysName` | `Resolve-SnmpName -Name sysName` | `mib.TryResolve("sysName", out Oid oid)`, `mib.Describe(oid)` |
| `snmptranslate -Td` | `fathom describe ifAdminStatus` | `Get-SnmpMibNode -Name ifAdminStatus` | `mib["ifAdminStatus"]` (a `MibNode`) |
| `snmptrapd` | `fathom trap listen --listen 0.0.0.0:162` | `Receive-SnmpTrap` | `UdpSnmpNotificationReceiver` |
| `snmptrap`, `snmpinform` | `fathom trap send host linkDown ifIndex.2 2`, `--inform` | `Send-SnmpTrap`, `Send-SnmpTrap -Inform` | `SnmpNotifications.Trap(...)`, `Inform(...)` |
| `snmpd` serving a recording | `fathom serve edge-1.snmprec` | | `SnmpVariableSet.Serve(...)` |
| a recording for snmpsim | `fathom record host --out edge-1.snmprec` | `Export-SnmpRecording -Target host -Path edge-1.snmprec` | `GetSubtreeAsync` |

An empty cell means that face does not do the task yet.

## Prerequisites

- [Install](../get-started/install.md) whichever face you want to use: the `fathom` CLI, the PowerShell module, or the
  C# SDK.

## The options

| Net-SNMP | `fathom` | PowerShell | Note |
| --- | --- | --- | --- |
| `-c public` | `--community public` | `-Community public` | or `FATHOM_COMMUNITY`, which stays out of shell history |
| `-v 1`, `-v 2c`, `-v 3` | `--snmp-version 1\|2c\|3` | `-Version V1`, `V2c`, `V3` | `--user` implies 3 |
| `-t 2 -r 1` | `--timeout 2s --retries 1` | `-Timeout 2s -Retries 1` | a retry resends the same bytes with the same request id |
| `-u ops -l authPriv -a SHA-256 -x AES` | `--user ops --auth-protocol SHA-256 --priv-protocol AES` | `-User ops`, a user the host holds (`Add-SnmpUser`) | the level follows from which protocols are given |
| `-A`, `-X` (passphrases) | `FATHOM_AUTH_PASSPHRASE`, `FATHOM_PRIV_PASSPHRASE` | `-AuthPassword`, `-PrivPassword` on `Add-SnmpUser` | never an argument; a terminal prompts without echo |
| `-e` (engine ID) | `--engine-id` | | skips discovery |
| `-m`, `-M` (MIBs) | `--mibs <path>` | `Import-SnmpMib` | a file or a directory, repeatable |
| `-O` output flags | `--output text\|table\|json\|jsonl\|csv` | objects: `Format-Table`, `ConvertTo-Json`, `Export-Csv` | |

## Where the settings live

| Net-SNMP | Fathom |
| --- | --- |
| `snmp.conf` defaults (version, community, user) | a `fathom.yaml` config: said once on an environment or scope, inherited by every target beneath; see [the config file](../reference/config-file.md) |
| `MIBDIRS`, `MIBS` | `Mibs:` in the config, `--mibs`, or `Import-SnmpMib` |
| `snmpd.conf` | an agent in the config (`Agents:`), or `fathom serve`; see [Serve an agent](serve-an-agent.md) |
| `snmptrapd.conf` | a receiver in the config (`Receivers:`); see [traps and informs](traps-and-informs.md) |

## What is different

- **Names first.** `sysName` means its one instance and `ifTable` means every row: you rarely type `.0` or an OID.
- **One config.** A `fathom.yaml` names your devices and the words they share, so `fathom get core-1 sysName
  --config fathom.yaml` reads by name, and `fathom get lab/dc-a sysName` reads a whole scope at once.
- **Writes ask first.** `fathom set` asks on a terminal, as `Set-SnmpValue` honours `-WhatIf` and `-Confirm`.
- **The recordings are snmpsim's.** A `.snmprec` made here plays in snmpsim, and the other way round.

The full CLI is [Use the CLI](cli.md); the cmdlets are the
[cmdlet reference](../../powershell/Fathom.md).

## Next steps

- [Quickstart: the CLI](../get-started/quickstart-cli.md) and [Quickstart: PowerShell](../get-started/quickstart-powershell.md).
- [Use SNMPv3](snmpv3.md).
- [Glossary](../reference/glossary.md).
