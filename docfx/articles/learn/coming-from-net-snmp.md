# Coming from Net-SNMP

If `snmpget`, `snmpwalk` and `snmptable` are in your fingers, most of Fathom is already familiar: the same operations,
under names for the task. This page sets each Net-SNMP tool and option beside its `fathom` command and its cmdlet, then
says what differs, and what Fathom doesn't do. It's for both administrator paths, [PowerShell](powershell.md) and
[the CLI](cli.md).

## The tools

| Net-SNMP | `fathom` | PowerShell | What differs |
| --- | --- | --- | --- |
| `snmpget` | `fathom get` | `Get-SnmpValue` | A name without an instance reads every instance it names: `sysName` reads `sysName.0`, `ifDescr` every row. |
| `snmpgetnext` | `fathom get --next` | `Get-SnmpValue -Next` | |
| `snmpbulkget` | `fathom walk --page-size` | `Get-SnmpValue -MaxRepetitions` | `-MaxRepetitions` and `-NonRepeaters` make one GETBULK. |
| `snmpwalk`, `snmpbulkwalk` | `fathom walk` | `Invoke-SnmpWalk` | One command: it uses GETBULK on v2c and v3, and GETNEXT on v1. `--page-size` is `-Cr`. |
| `snmptable` | `fathom table` | `Get-SnmpTable` | The columns are the ones the device implements. `--output csv` or `json`, or objects in PowerShell. |
| `snmpset` | `fathom set` | `Set-SnmpValue` | The MIB types each value, so `down` writes an enumeration: no type letters. It asks first on a terminal; `--what-if` and `-WhatIf` say what would be written. |
| `snmptranslate` | `fathom resolve`, `fathom describe` | `Resolve-SnmpName`, `Get-SnmpMibNode` | `resolve` turns a name into an OID and back; `describe` is `snmptranslate -Td`. |
| `snmpstatus` | `fathom probe` | `Test-SnmpTarget` | Pings, then reads the name and the uptime. A device that doesn't answer is a result, not an error. |
| `snmptrapd` | | `Receive-SnmpTrap` | Receives traps, and acknowledges informs. The CLI has no receiver. |
| `snmptrap`, `snmpinform` | `fathom trap`, `fathom trap --inform` | `Send-SnmpTrap`, `Send-SnmpTrap -Inform` | The notification by its MIB name and its varbinds typed by the MIB, with no type letters; the uptime is optional (`--uptime`, `-Uptime`). A manager's address without a port is port 162. |
| `snmpd` as an AgentX master | `fathom serve --agentx-master` | | Serves a recording, and `snmpd -X` subagents register with it. |
| snmpsim's `.snmprec` files | `fathom snapshot`, `fathom serve` | `Export-SnmpSnapshot`, `Import-SnmpSnapshot` | The same file format: a recording made here plays in snmpsim, and snmpsim's play here. |
| `snmpdf`, `snmpnetstat`, `snmpdelta`, `snmpusm`, `snmpvacm` | | | Not built. Read the objects they read with `get` and `table`. |

## The options

`fathom` takes long options only. Net-SNMP's letters are refused, naming the option that replaced them:

```text
fathom: -c is not an option; use --community
see: fathom get --help
```

| Net-SNMP | `fathom` | PowerShell |
| --- | --- | --- |
| `-v 1`, `-v 2c`, `-v 3` | `--snmp-version 1`, `2c` or `3` | `-Version` |
| `-c public` | `--community public`, or `FATHOM_COMMUNITY` | `-Community` |
| `-t 2` (seconds) | `--timeout 2s` (or `500ms`, `00:00:02`) | `-Timeout 2s` |
| `-r 1` | `--retries 1` | `-Retries 1` |
| `-u ops` | `--user ops` | `-User ops`, a user the configuration declares |
| `-l authPriv` | implied by which protocols the user has | implied by which protocols the user has |
| `-a SHA-256`, `-x AES` | `--auth-protocol SHA-256`, `--priv-protocol AES` | `Add-SnmpUser -Auth`, `-Priv` |
| `-A`, `-X` (passphrases) | `FATHOM_AUTH_PASSPHRASE`, `FATHOM_PRIV_PASSPHRASE`, a prompt, or the configuration's credentials directory | `Add-SnmpUser -AuthPassword`, `-PrivPassword`, each a `SecureString` |
| `-e` (engine ID) | `--engine-id`, or discovered | discovered from the agent |
| `-m`, `-M` (MIBs) | `--mibs <path>` for one run, `fathom mib import` to keep them | `Import-SnmpMib` |
| `-On`, `-Oq`, … (output) | `--output text`, `table`, `json`, `jsonl` or `csv`; every record has the name and the OID | the sample's properties: `Object`, `Value` |

## What's different

- **Names work everywhere.** The standard modules are compiled in, so there's no `MIBS` variable to set, and a name
  works wherever an OID does. A vendor's MIB loads once, with `fathom mib import` or `Import-SnmpMib`, and every later run
  uses it.
- **No secret on the command line.** There's no option that takes a passphrase, because shell history and the process
  list keep what's typed there. A community may be an option, but `FATHOM_COMMUNITY` or the configuration keeps it out of
  both.
- **The output is for people, and for programs.** The default output is one `name = value` line an object, as the MIB
  renders the value. `--output json`, `jsonl` and `csv` are for scripts, results go to stdout, and every message and the
  log go to stderr, so stdout always parses. In PowerShell, every result is an object.
- **Each failure has its own exit code.** A script can tell a device that didn't answer (`3`) from a refused v3 user
  (`4`), a wrong command (`2`), and an answer from some targets but not others (`6`). [When it fails](../how-to/cli.md#when-it-fails)
  has the table.
- **A write asks.** On a terminal, `fathom set` and `Set-SnmpValue` ask before they write. A script says `--yes`, or
  `-Confirm:$false`, on purpose.
- **A configuration names your network.** With `--config fathom.yaml`, a target is a name (`core-1`) and a scope is a
  path (`lab/dc-a`): one command reads every target beneath it, each with its own community and timeout.

## Next steps

- [The CLI path](cli.md), or [the PowerShell path](powershell.md).
- [Use the CLI](../how-to/cli.md): every command and option.
