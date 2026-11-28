<!--
This Source Code Form is subject to the terms of the Mozilla Public
License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
-->
# Fathom 0.1.0-alpha.5

Fixes the low-severity findings of the functional review ([docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md))
and the last logging gap, each with tests written first; new protocol verbs checked against Net-SNMP 5.9.5.

## Added

- **"The configuration" is the one name for the setup** the YAML file declares, everywhere: `FathomConfiguration`
  (was `FathomContextOptions`; `SnmpConfiguration`'s helpers are its static members), `New-` / `Import-` /
  `Export-FathomConfiguration` with `-Configuration`, `fathom --config`, HTTP `/configuration`. "Plan" means only
  `SnmpPollPlan`, what one watch polls.
- **The effective configuration, with where each value came from:** `Get-FathomConfiguration -Effective` and
  `fathom config show` list every key with its value and source (a file, environment variables, set in place,
  code); `-Target` / `--target` shows a target's settled settings with their origin in the tree (default,
  environment, scope, target row, policy). Secrets show as `***`. `fathom config validate` checks a file.
- **Settings that were code-only are configuration keys:** `MaxRepetitions` (the walk's page size) at every level;
  an agent's `WriteCommunity`, `WriteCommunities` (per network) and `WriteUsers`; and `Serves: <path>` for an
  agent that serves a saved variable set (`SnmpVariableSet.ToJson` / `FromJson`). C# lambda conditions and channel
  decorators stay in code by nature.
- **A redesigned CLI**, named for tasks like the PowerShell module rather than cloning Net-SNMP, on
  System.CommandLine: `get` (`--next`), `walk` (`--page-size`), `table`, `set` (typed by the MIB; asks first,
  `--yes`, `--what-if`), `probe`, `describe`, `resolve`, `export`, and with `--config`: `identify`,
  `neighbors`, `links`, `watch`. Long options (`--community`, `--snmp-version`, `--timeout 2s`, `--retries`,
  `--mibs`, `--output text|table|json|csv`), help with examples per command.
- **SNMPv3 from the CLI** with `--user`: from the configuration's Security section, or `--auth-protocol` /
  `--priv-protocol` with passphrases only from `FATHOM_AUTH_PASSPHRASE` / `FATHOM_PRIV_PASSPHRASE` or a hidden
  prompt — never on the command line.
- **GETNEXT and GETBULK:** `GetNextAsync` / `GetBulkAsync` on every channel, `Get-SnmpValue -Next` and
  `-NonRepeaters`/`-MaxRepetitions`, and the walk's page size (`SnmpTarget.MaxRepetitions`). A walk rooted at
  an instance (`sysName.0`) answers that instance.
- **`$oid.Text`**, the dotted form of an OID for scripts; an OID stays a list of arcs you can index.

## Fixed

- **One rendering rule:** every surface — `Get-SnmpValue`, walks, tables, Export-Csv and the CLI — shows a
  value by its MIB definition: DISPLAY-HINT (dates, MAC addresses), enumeration labels, OID values by name.
  Typed values still cast. A sample's JSON carries the rendered `Text`.
- `Get-SnmpTable` takes a table's OID and explains a scalar; `Set-SnmpValue` takes `''` and enumeration labels.
- Timeouts take `500ms`; a timeout message gives the total and the attempts.
- Imported MIBs keep their DESCRIPTION, shown by `Get-SnmpMibNode`.
- The `Fathom:` drive uses one path separator; `Get-Help` examples print as code, output and explanation.
- Validation: `Hops` 1–16, v3 passphrases of at least 8 characters, keys of the hash's length, and a file with
  no `Fathom:` root is refused.
- Notifications carry the process uptime; a payload sysUpTime.0 stays in the payload; a receiver whose address
  changes in place rebinds; disposing a waiting reader is safe.
- The store sink honours `BatchSize` and flushes every `FlushInterval` (10 s).
- Zabbix exports a template per watch with the macros its hosts use (v3 hosts can poll); Prometheus modules
  are named by the template or the device, never the address.
- Discovery does not add a neighbour the tree already holds; an `lldp://` seed that names nothing is a warning.
- The agent logs every request its USM refuses (event 1603), without secrets.
- Identifying a target addressed by host name no longer fails when logging is on: a target's derived
  `ResolvedEndPoint` is not a log property (it threw from inside the logger before the name was resolved).

## Breaking changes

- **The rename:** `FathomContextOptions` → `FathomConfiguration`, `SnmpConfiguration` folded into it,
  `*-FathomDocument` → `*-FathomConfiguration`, `-Document` → `-Configuration`, `--document`/`--plan` →
  `--config`, `/document` → `/configuration`, `ISnmpNode.Document` → `.Configuration`.
- **The CLI:** Net-SNMP-style spellings are gone (`-c`, `-v`, `-t`, `-u`, `-l`, `-a/-A`, `-x/-X`, `-e`,
  `-Cn/-Cr`, `-p/--plan`, `-f`, `-T`, `-m`, `getnext`, `bulkget`, `translate`, set type letters); each now
  answers with its replacement. `--plan` is `--config`.

- CLI and module output render values by the MIB (labels and hints) where they showed raw numbers and hex.
- Short v3 passphrases, wrongly sized keys, and configuration files without a `Fathom:` root are refused.
- A Zabbix scope export is a template per watch.

## Still known


- `"$oid"` joins an OID's arcs with spaces (PowerShell joins every list); use `$oid.Text`.
- The compiled-in MIB corpus has no descriptions; imported modules do.
- Discovery recognises an existing neighbour by name or address, not yet by chassis ID.

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.5` in the file names.

# Fathom 0.1.0-alpha.4

Fixes the medium-severity findings of the functional review ([docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md))
and the gap alpha.3 left, each with tests written first; interoperation checked against Net-SNMP 5.9.5.

## Fixed

- **SNMPv3 traps and informs are received (M1).** A receiver authenticates and decrypts with the document's
  Security users: traps under the sender's engine ID (keys localized per engine, replay window per sender),
  informs with the receiver as the authoritative engine and a signed acknowledgement. Refusals are counted and
  logged (event 1506). Found on the way: v3 responses now echo the request's contextEngineID, which Net-SNMP
  requires.
- **v3 users write only when granted** (`writeUsers`, like Net-SNMP's `rwuser`); VACM still decides when present.
- **Logs are visible, and redacted (M3).** PowerShell writes the context's log records to its warning,
  information, debug and verbose streams (rules, audits, the log sink, identify); the CLI writes them to
  stderr. The context enables Microsoft.Extensions.Compliance redaction, so a `[Secret]` value never appears.
- **Large GETs are split (M4)** into PDUs that fit (1472 bytes, or the v3 agent's msgMaxSize) and read as
  one; a request no datagram can carry is a designed error, never a raw socket exception.
- **A v3 manager recovers when an agent restarts without keeping snmpEngineBoots (M5)**, re-discovering once
  and logging a warning (event 1110).
- **A target row takes Timeout, Retries and the other wire words (M6).**
- **The real reason a context cannot start is shown (M7)**, and `Mibs.Directories` globs work.
- **A bad save to a followed document keeps the last good document live (M8)**, with
  `FathomContext.DocumentError` and a warning naming the key (events 1027/1028).
- **Importing a MIB the standard corpus already holds no longer degrades it (M9)**: Net-SNMP's whole mibs
  directory now changes 0 of 7,034 nodes; a file that does not parse is an error naming the file and line.
- **Export-FathomDocument redacts the Agents section (M10).**
- **Secrets are redacted everywhere a person looks (M12):** `Options` views, `ConvertTo-Json`, the indexer
  and `ToDictionary()`, by the registered redactor; a received v1 trap's community too.
- **HTTP (M13):** routes that touch devices or write the document require authorization by default
  (`Api.AuthorizationPolicy`, or `Api.AllowAnonymous` for a lab); unknown names answer 400/404, never 500.

## Breaking changes

- SNMPv3 users of Fathom's agent no longer write until named in `writeUsers`.
- `MapFathom` refuses to mount the device and write routes without authorization services, unless
  `Api.AllowAnonymous` is set.
- A followed document whose file is deleted keeps its last good targets (with a warning) instead of dropping them.

## Still known

- The agent side of the v3 engine counts refusals in `Stats` but does not log them.
- `$ctx.GetSection(...).Value` returns the raw configuration, secrets included; documents built at the prompt
  hold their secrets in clear (they are yours to export).
- The low-severity findings in the review remain (rendering consistency, GETNEXT/GETBULK cmdlets, CLI `set`
  and v3 options, and others).

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.4` in the file names.

# Fathom 0.1.0-alpha.3

Fixes the six high-severity defects the functional review of alpha.2 found
([docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md)), each with tests written first, and checked
against Net-SNMP 5.9.5 where the defect was about interoperation.

## Fixed

- **H1 — the agent: reading and writing are granted separately.** `SnmpAgent` and `Serve` take a
  `writeCommunity`; without one, no community can write (v2c answers authorizationError, v1 noSuchName).
  `community: null` still lets anyone read, and never write.
- **H2 — the agent serves a v3 user only at its provisioned level** (a lower-level request gets
  authorizationError, never data in clear) **and reports a wrong digest** (usmStatsWrongDigests) instead of
  staying silent, so Net-SNMP shows "Authentication failure" rather than a timeout.
- **H3 — two names on one address are two targets**, in one scope or across scopes; none is dropped.
- **H4 — `Set-FathomContext -<Section>` replaces the section** it writes; list items of two different
  entries can no longer mix (no user can inherit another user's keys).
- **H5 — every notification a lossy receiver drops is counted and logged** (event 1505), in every
  `WhenFull` mode; **M2 —** under `Wait`, informs are acknowledged as they arrive even while the buffer is full.
- **H6 — the CLI resolves host names** through the same channel factory as the module. With it (M11):
  `neighbors <target>` prints the target's neighbours, an unknown name exits 2 as documented, `identify`
  exits 1 when a device did not answer, `fathom --version` prints the version, and `--help` after a verb
  prints help.

## Breaking changes

- An agent served with only a community no longer accepts SET. Grant writes with `writeCommunity:` (or a VACM
  write view); the documentation lab does so explicitly.
- A v3 request below a user's provisioned level is refused.
- CLI exit codes for unknown names changed from 1 to 2, as the docs always said.

## Still known

- Without a VACM, any SNMPv3 user of Fathom's agent may write, at any level it is served at.
- SNMPv3 traps and informs are not received; rules, audits and the log sink print nothing in PowerShell or the
  CLI; large GETs are not split; secrets show in clear in `Options` views and `ConvertTo-Json`; the HTTP
  endpoints have no authentication. These and the other medium and low findings are in the review.

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.3` in the file names.

# Fathom 0.1.0-alpha.2

- **Get-Help is the full help.** Every cmdlet's synopsis, description, parameters, inputs, outputs and
  examples, and `Get-Help about_Fathom`, ship with the module, compiled from the cmdlet pages with platyPS.
  A test fails if the shipped help and the pages disagree.
- Install steps for a release are in the README and the Install page.

Install as for 0.1.0-alpha.1 below, with `0.1.0-alpha.2` in the file names.

## Known issues found by the functional review

The full list, tested against Net-SNMP 5.9.5, is in [docs/REVIEW-0.1.0-alpha.2.md](docs/REVIEW-0.1.0-alpha.2.md).
The ones to know before using this alpha:

- **Security, Fathom's own agent:** a community given to `SnmpAgent` can also write; an authPriv user is
  answered over authNoPriv. Do not serve an agent on a network others can reach.
- **Received traps can be lost silently** with a lossy buffer (`DroppedCount` stays 0); SNMPv3 traps and
  informs are not received at all.
- **A document can drop a target silently** when a later scope reuses an earlier target's address, and
  `Set-FathomContext -<Section>` merges list items instead of replacing the section.
- **The CLI does not resolve host names**; use addresses.
- Rules, audits and the log sink print nothing in PowerShell or the CLI.
- Secrets (communities, v3 passphrases and keys) show in clear in `Options` views and `ConvertTo-Json`.

# Fathom 0.1.0-alpha.1

The first alpha. Open source under the [Mozilla Public License 2.0](LICENSE); provided as is, without
warranty — use it at your own risk, and try it against a lab before a production device.

## Install

- **PowerShell module** (PowerShell 7.6+): unzip `Fathom-0.1.0-alpha.1.zip` into a folder on
  `$env:PSModulePath`, then `Import-Module -Name Fathom`.
- **CLI**: unpack `fathom-0.1.0-alpha.1-<platform>` and run `fathom`; self-contained, no .NET needed.
- **SDK**: the `nuget/*.nupkg` packages, from a local feed.
- Check downloads against `SHA256SUMS.txt`.

## Known issues

- SNMPv3 AuthKey and PrivKey print in clear text in views (exported files redact them).
- Get-SnmpNeighbor and Get-SnmpArpEntry ignore -Community, -Timeout, -Version and -User beside a name.
- Piping a single target node into a read reads nothing, without an error.
- Import-SnmpMib accepts a file that does not parse, lists a file twice if imported twice, and reports a
  missing path with an unhelpful message; Get-SnmpMibNode -Subtree with an unknown name returns every node.
- A bare number in Add-SnmpPolicy -Set is days; Set-SnmpIdentify -Hops is not range-checked.
- Set-SnmpValue takes an enumeration's number, not its label.
- Discovery assumes port 161 and does not recognise a neighbour already in the tree.
- The CLI has no --version.
