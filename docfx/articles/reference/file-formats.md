# Files and formats

Every file Fathom reads or writes beside its configuration, and every format it prints or serves: who writes it, who
reads it, where it lives, and its exact shape, so a script can produce one or parse one. The configuration's keys are in
[The configuration file](config-file.md); the strings written in `When` and `Where` are in [Expressions](expressions.md).

## At a glance

| File or output | Written by | Read by | Section |
| --- | --- | --- | --- |
| configuration (`.yaml`, `.yml`, `.json`, `.ini`, a key-per-file directory) | you; `Export-FathomConfiguration` | every face, every host | [Configuration files](#configuration-files) |
| saved variable set (`.json`) | the SDK's `SnmpVariableSet.ToJson()` | an agent's or an AgentX subagent's `Serves`; `SnmpVariableSet.Load` | [Saved variable set](#saved-variable-set) |
| recording (`.snmprec`) | `fathom snapshot`, `Export-SnmpSnapshot`; snmpsim; LibreNMS's test data | `fathom serve`, `Import-SnmpSnapshot`, an agent's or an AgentX subagent's `Serves` | [Recordings](#recordings) |
| MIB module (`.mib`, `.txt`, `.my`, `.smi`, or none) | vendors and standards bodies | `Mibs`, `--mibs`, `fathom mib import`, `Import-SnmpMib` | [MIB modules](#mib-modules) |
| compiled MIB assembly (a `.dll`, `manifest.json`, `manifest.sig`) and signing keys | `fathom mib import`, `fathom mib build`, `fathom mib key`, `Import-SnmpMib`, a host at start | every face | [Compiled MIB assemblies](#compiled-mib-assemblies) |
| engine state (`.state`) | a v3 agent or receiver, at every start | the same, at its next start | [Engine state](#engine-state) |
| credentials (a file per key, or per user) | you | every face; a USM user store | [Credentials](#credentials) |
| command output (`text`, `table`, `json`, `jsonl`, `csv`) | every `fathom` command | your script | [The CLI's output](#the-clis-output) |
| templates (Zabbix YAML, snmp_exporter `generator.yml`) | `fathom export`, `Export-SnmpTemplate` | Zabbix; snmp_exporter's generator | [Templates](#templates) |
| HTTP payloads (JSON, server-sent events) | a host's `MapFathom()` | dashboards, scripts | [The HTTP API](#the-http-api) |
| history (the `snmp_samples` table) | the `store` sink | your queries | [The history store](#the-history-store) |
| logs, metrics and traces | every part of Fathom | the host's providers | [Logs, metrics and traces](#logs-metrics-and-traces) |

## Configuration files

Read by extension: `.yaml` and `.yml` by Fathom's own YAML reader, `.json` and `.ini` by the framework's, and a directory
as one file per key. Beside the file, an optional overlay named for the stage (`fathom.Staging.yaml` for `fathom.yaml`) is
laid over it, then environment variables, then the directory `CREDENTIALS_DIRECTORY` names, each winning the keys it holds
([How a file is read](config-file.md#how-a-file-is-read), with each source's spelling of a key). The root must be `Fathom:`;
a file without it is refused, naming what its root holds. In PowerShell, a data file (`.psd1`) is read too, by `Set-FathomContext -Path` and
`Import-FathomConfiguration -Path`, laid over and followed as a YAML file is. An `.env` file is refused when read: its variables are set in the
environment of the process that reads the configuration.

The YAML reader reads the first document, refuses a key said twice in one mapping, and reads only `true`, `false`, `null`,
`~` and an empty value as anything but text. A file's encoding is found from its byte-order mark, UTF-8 when there is none.

**What `Export-FathomConfiguration` writes.** A file to run again: every format it writes, `Set-FathomContext -Path` reads back
into the same configuration. YAML, JSON and INI under a `Fathom:` root, a PowerShell data file (`.psd1`) as the hashtable
`-Properties` takes, or a key-per-file directory, as its `-Path`'s extension names (`.yaml`, `.yml`, `.json`, `.ini`,
`.psd1`) or `-Format` says (`KeyPerFile` for a directory). An environment file is not written, since nothing reads one
back as a configuration. A secret
(every `Community`, `WriteCommunity`, `Communities`, `WriteCommunities`, `AuthPassword`, `PrivPassword`, `AuthKey`,
`PrivKey`) is written as `***` unless `-IncludeSecret` asks for it; then, on Linux and macOS, the file is made readable by
its owner alone (`0600`, a directory `0700`). Empty sections are left out, a list's items are numbered from 0 in the
flat formats, and a switch is `True` or `False`. Refused, naming the key: a value of more than one line in INI, a key that cannot be a file name in a key-per-file directory (a network such as `10.0.0.0/8`, which a
`Communities` map uses as its key), a key-per-file directory that is not empty, and an existing file under `-NoClobber`.
The files are UTF-8 without a byte-order mark. The session's own configuration is written with the sections other
packages claim (`Store`, `AgentX`); a configuration object holds only the core's.

**The schema.** `docs/fathom.schema.json` describes every section for an editor, the core's and those Fathom's packages
claim (`Store`, `AgentX`); it is generated from the options types ([The schema, for your editor](config-file.md#the-schema-for-your-editor)).

## Saved variable set

A device's variables at one instant, as JSON: what an agent answers from (`Agents: <name>: Serves`), what an AgentX
subagent serves (`AgentX: Subagents: <name>: Serves`), and what the SDK's `SnmpVariableSet.ToJson()` writes and `FromJson`
reads. A relative `Serves` path is the working directory's.

<!-- format: variable-set -->
```json
{
  "Variables": [
    { "Oid": "1.3.6.1.2.1.1.3.0", "Name": "sysUpTime.0", "Type": "TimeTicks", "Value": "123456" },
    { "Oid": "1.3.6.1.2.1.1.5.0", "Name": "sysName.0", "Type": "OctetString", "Value": "core-1" },
    { "Oid": "1.3.6.1.2.1.2.2.1.6.1", "Name": "ifPhysAddress.1", "Type": "OctetString", "Hex": "001B21FF0007" },
    { "Oid": "1.3.6.1.2.1.2.2.1.7.1", "Name": "ifAdminStatus.1", "Type": "Integer", "Value": "1" },
    { "Oid": "1.3.6.1.2.1.4.20.1.1.10.0.0.1", "Name": "ipAdEntAddr.10.0.0.1", "Type": "IpAddress", "Value": "10.0.0.1" },
    { "Oid": "1.3.6.1.2.1.1.2.0", "Name": "sysObjectID.0", "Type": "ObjectIdentifier", "Value": "1.3.6.1.4.1.8072.3.2.10" },
    { "Oid": "1.3.6.1.2.1.31.1.1.1.6.1", "Name": "ifHCInOctets.1", "Type": "Counter64", "Value": "18446744073709551000" }
  ]
}
```

One entry a variable, in OID order. `Oid` is dotted (a leading dot is accepted). `Name` is the MIB's name for it, for a
reader, and is ignored when the file is read. `Type` is the SMI type's name, and the value is either `Value`, as text, or
`Hex`, as hex digits:

| `Type` | `Value` |
| --- | --- |
| `Integer` | a signed 32-bit number |
| `Counter32`, `Gauge32` | an unsigned 32-bit number |
| `TimeTicks` | hundredths of a second, unsigned 32-bit |
| `Counter64` | an unsigned 64-bit number |
| `OctetString` | its text as UTF-8; an octet string that is not text (a MAC address) is written as `Hex` |
| `IpAddress` | an IPv4 address, dotted |
| `ObjectIdentifier` | dotted |
| `Opaque` | always `Hex` when written; a `Value` read is hex, with or without `0x` |
| `Null`, `NoSuchObject`, `NoSuchInstance`, `EndOfMibView` | neither: the type alone |

Written: an octet string is `Value` when its bytes are valid UTF-8 with no control character but a tab or a line break,
and `Hex` (upper-case) otherwise. Read: `Hex` wins when both are given, and hex digits are read in either case. Property
names are case-sensitive and strict: an unknown or repeated property is refused (`"oid"` is not `"Oid"`). A file that is
refused names why: `not a saved variable set: …`, or `'<oid>': '<value>' is not a <Type>: …`; an agent serving it adds
`agent '<name>' cannot serve <path>:` in front.

No command writes this file: the command line and the shell record a device as a recording (`fathom snapshot`,
`Export-SnmpSnapshot`), which `Serves` takes as well, by its `.snmprec` extension.

## Recordings

snmpsim's `.snmprec` format: one variable a line, `OID|TAG|VALUE`, the tag the value's BER type number. `fathom snapshot`
and `Export-SnmpSnapshot` write one (beneath `internet`, `1.3.6.1`, unless a subtree is named); `fathom serve` and
`Import-SnmpSnapshot` read one, as do an agent's `Serves` and an AgentX subagent's, snmpsim, and LibreNMS, whose test
data holds thousands.

<!-- format: snmprec -->
```text
# core-1, recorded for the lab
1.3.6.1.2.1.1.1.0|4|Acme switch | rev B
1.3.6.1.2.1.1.2.0|6|1.3.6.1.4.1.8072.3.2.10
1.3.6.1.2.1.1.3.0|67|123456
1.3.6.1.2.1.1.5.0|4|core-1
1.3.6.1.2.1.2.2.1.6.1|4x|001b21ff0007
1.3.6.1.2.1.2.2.1.7.1|2|1
1.3.6.1.2.1.2.2.1.10.1|65|5242880
1.3.6.1.2.1.4.20.1.1.10.0.0.1|64|10.0.0.1
1.3.6.1.2.1.25.2.3.1.5.1|66|8388608
1.3.6.1.2.1.31.1.1.1.6.1|70|18446744073709551000
```

| Tag | SMI type | `VALUE` |
| --- | --- | --- |
| `2` | INTEGER | a signed 32-bit number |
| `4` | OCTET STRING | its text |
| `4x` | OCTET STRING | hex: written when any byte is outside printable ASCII (`0x20`–`0x7E`) |
| `5` | NULL | nothing |
| `6` | OBJECT IDENTIFIER | dotted |
| `64`, `64x` | IpAddress | an IPv4 address, dotted, or its four bytes in hex |
| `65` | Counter32 | an unsigned 32-bit number |
| `66` | Gauge32 | an unsigned 32-bit number |
| `67` | TimeTicks | hundredths of a second |
| `68x` | Opaque | hex (`68` reads its text) |
| `70` | Counter64 | an unsigned 64-bit number |

A line is split at its first two `|`, so a value may hold `|` itself. A line that starts with `#`, and an empty line, is
skipped; the OID may start with a dot. Written: in OID order, hex in lower case, `\n` after every line, UTF-8 without a
byte-order mark, and an agent's "nothing here" left out. A recording is a still picture, so a line naming one of snmpsim's
variation modules (`65:numeric`) is refused. A line that is refused is named: `line 7 is not OID|TAG|VALUE: '…'`,
`line 7 names a snmpsim variation module ('65:numeric')`, `line 7 has a tag that is not a BER type number: '…'`, or
`line 7 (1.3.6.1.2.1.1.3.0, tag 67) has a value its type cannot hold: '…'`; a long line is cut at 80 characters in the message.

`fathom snapshot --out` writes the file only once the walk has finished, so a walk that fails leaves the file as it was.
`Export-SnmpSnapshot` writes one device to one `-Path`, and refuses a second device to the same path.

## MIB modules

The SMI text a module is written in, SMIv2 and SMIv1 (`ACCESS`, `TRAP-TYPE`) alike. A module is found by its header,
`NAME DEFINITIONS ::= BEGIN`, never by its file name, and a file may hold several. A directory (`Mibs: Directories`) is read
recursively, and a word with `*` or `?` in it is a glob beneath the directory before its first wildcard
(`vendors/**/*-MIB`). Loading names reads the files with the extensions `.mib`, `.txt`, `.my`, `.smi` or none; compiling a
directory to types (`fathom mib import <dir>`, `Import-SnmpMib`, a host's `Compile`) reads every file in it, so keep a MIB
directory to MIB files. Text is UTF-8, its encoding found from a byte-order mark. An import that no file supplies is
resolved from the built-in set: `SNMPv2-SMI`, `SNMPv2-TC`, `SNMPv2-CONF`, `RFC1155-SMI`, `RFC-1212`, `RFC-1215`,
`RFC1065-SMI`, `RFC1213-MIB` and the standard modules Fathom carries.

`Mibs: NetSnmpDirectories` adds net-snmp's directories: those `MIBDIRS` names (separated as the platform separates a path
list; a leading `+` adds to the defaults), else `~/.snmp/mibs`, `/usr/local/share/snmp/mibs` and `/usr/share/snmp/mibs`
(`~/.snmp/mibs` and `C:\usr\share\snmp\mibs` on Windows), those that exist. `MIBS` and `MIBFILES` are not read.

## Compiled MIB assemblies

A module compiled to .NET types, so its tables are typed rows: an assembly, the manifest that says what it was compiled
from, and the manifest's signature. Each scope keeps its own cache:

| Scope | Linux | macOS | Windows |
| --- | --- | --- | --- |
| this user | `~/.local/share/fathom-snmp/mibs` (`$XDG_DATA_HOME` when set) | `~/Library/Application Support/fathom-snmp/mibs` | `%LOCALAPPDATA%\fathom-snmp\mibs` |
| every user | `/var/lib/fathom-snmp/mibs` | `/Library/Application Support/Fathom SNMP/mibs` | `%ProgramData%\Fathom SNMP\mibs` |

`FATHOM_MIBS_HOME` moves both, to `$FATHOM_MIBS_HOME/current-user` and `$FATHOM_MIBS_HOME/all-users`.

A cache holds the scope's signing key (`signing.key`, never readable by others; this user's is wrapped by ASP.NET Core
Data Protection, its key ring in `protection/` beside it) and public key (`signing.pub`), and one directory per compiled file, named by the first 16 hex digits of
the SHA-256 of the MIB file's full path, so a moved file compiles to a new entry:

```text
~/.local/share/fathom-snmp/mibs/
  signing.key
  signing.pub
  3f2a9c01d4e5b6a7/
    Fathom.Mibs.ACME-MIB.dll
    manifest.json
    manifest.sig
```

`manifest.json` names the modules, every file the compilation read with its SHA-256 (the compiled file first, then the
files its imports were found in), the assembly and its SHA-256, and the versions of Fathom and of its code generator:

```json
{
  "Modules": [ "ACME-MIB" ],
  "Sources": [ { "Path": "/etc/fathom/mibs/ACME-MIB.mib", "Sha256": "…" } ],
  "Assembly": "Fathom.Mibs.ACME-MIB.dll",
  "AssemblySha256": "…",
  "FathomVersion": "0.1.0",
  "GeneratorVersion": "5"
}
```

`manifest.sig` is an ECDSA P-256 signature over the manifest's exact bytes, under the scope's key. An entry is in one of
four states, which `fathom mib list` prints:

| State | Means |
| --- | --- |
| `current` | the signature verifies, the assembly hashes to what was signed, and every source is unchanged |
| `stale` | genuine, but a source changed or is gone, or another version of Fathom compiled it; this user's entries compile again at start (`Mibs: Compile`), every user's when someone imports them again |
| `refused` | the signature does not verify under this machine's or this user's key or a trusted key, or the assembly is not what was signed; never loaded |
| `missing` | nothing compiled yet |

A scope's public key that others can write to is not trusted, and every entry under it is refused.

**Built once, shipped everywhere.** `fathom mib key --out signing.pem` makes a P-256 private key (PEM, readable by its
owner alone; an existing file is never overwritten) and prints its public key. `fathom mib build ACME-MIB.mib --out dist
--key signing.pem` writes the assembly, `manifest.json` and `manifest.sig` into `dist`. A machine that names `dist` in
`Mibs: Assemblies` and the public key in `Mibs: TrustedKeys` (PEM text, or a PEM or DER file) loads it with no MIB text
present; the sources are not checked for an assembly a trusted key vouches for.

## Engine state

An SNMPv3 agent or receiver with a fixed identity counts its starts (`snmpEngineBoots`, RFC 3414 §2.2), and replay
protection rests on that count only ever rising, so it is kept in a file and rewritten, one higher, at every start:

<!-- format: engine-state -->
```text
engineId = 80001F88054C3A2B1D9E0F11223344556677
boots = 12
```

The file is `EngineIdFile` when the configuration names one. Otherwise, for an `EngineId`, it is
`fathom-snmp/engines/<engine id in upper-case hex>.state` under the first directory `STATE_DIRECTORY` lists (systemd's
`StateDirectory=`), else the account's local application data. An `EngineIdFile` with no `EngineId` mints an identity there
once: the enterprise number (`Enterprise`, 99999 unless said), format 5, and 16 random octets.

Lines are trimmed; empty lines and lines that start with `#` are skipped; keys are not case-sensitive and unknown keys are
ignored; an empty file is a first start. An engine id is 5 to 32 octets. The file is written to `<file>.tmp`, flushed, and
moved over the old one, under a lock on `<file>.lock` that another starting process waits up to 10 seconds for; the lock
file stays. Permissions are the process's default.

## Credentials

**A credentials directory.** One file per key: its name is the key with `__` between the parts
(`Fathom__Security__Users__0__AuthPassword`), its content the value, one trailing line break removed. A file whose name
starts with `ignore.` is skipped. Every face reads the directory `CREDENTIALS_DIRECTORY` names over the configuration,
which is how systemd's `LoadCredential=` and a container's secret mount hand a process its secrets.

**A USM user store.** A directory of one file per user, for a host that registers the store in code
(`UsmUsers.FromDirectory(dir)`, or `UsmUsers.FromSystemdCredentials()` for `$CREDENTIALS_DIRECTORY/usm.<user>`): the file's
name is the user's, after any prefix, and its content is the user's keys, one `key = value` a line:

<!-- format: credential -->
```text
# ops, provisioned 2026-12-01
auth = SHA-256
authPassword = ops-auth-passphrase
priv = AES
privPassword = ops-priv-passphrase
```

| Key | Value |
| --- | --- |
| `auth`, `priv` | the protocols, in net-snmp's names (`SHA-256`, `AES-256`) or Fathom's (`HmacSha256`, `Aes256`) |
| `authPassword`, `privPassword` | the passphrases, at least 8 characters |
| `authKey`, `privKey` | a localised key in place of a passphrase, hex (`0x` optional) |
| `context` | the context name |
| `engineId` | the authoritative engine, hex |

Lines are trimmed and `#` lines skipped. A file with an unknown key, an unknown protocol, or keys that do not make a user
(privacy without authentication, a passphrase under 8 characters, a key of the wrong length) is skipped and logged
(event 1109); the other users load. The directory is read again when a file changes. On Linux, `KeyringUsmUserStore`
keeps the same text in the kernel keyring instead, as `user` keys named `fathom:usm:<user>`.

A value written as an encrypted token (`enc.v1.…`) is refused wherever a configuration holds it: a secret is kept out of the
file, not encrypted in it.

## The CLI's output

`--output` takes `text` (the default), `table`, `json`, `jsonl` and `csv` on the commands that print records: `get`,
`walk`, `table`, `set`, `watch`, `probe`, `describe`, `resolve`, `identify`, `neighbors`, `links`, `config show` and
`mib list`. Records go to standard output and everything else (notes, questions, the log, failures) to standard error,
both UTF-8 without a byte-order mark. [Output formats](../how-to/cli.md#output-formats) shows each with a run against the
lab; this is the shape a script parses.

| Format | Shape |
| --- | --- |
| `text` | the command's own lines; without them, the values separated by tabs |
| `table` | a header and aligned columns, two spaces apart, written when the command ends |
| `json` | one array: `[`, one compact object a line separated by commas, `]`; `[]` when there is nothing |
| `jsonl` | one compact object a line, each written and flushed as it arrives: the form for `watch`, which refuses `json` and `table` because they wait for the end |
| `csv` | a header (always, even with no rows), a field holding `,`, `"` or a line break in quotes with `"` doubled; lines end as the platform ends them |

Values: a number is a JSON number (a Counter64 keeps every digit), a switch `true` or `false`, a missing value empty or
`null`, a time UTC in round-trip form (`2026-12-04T06:35:11.0493590Z`). JSON escapes characters outside ASCII as `\uXXXX`.

| Command | Columns |
| --- | --- |
| `get`, `walk`, `set`, `watch` | `target`, `object` (`sysName.0`), `oid`, `type` (the SMI type's name), `value` (a number where the MIB renders the number itself, otherwise the MIB's rendering: `up`, a time, display-hinted text), `raw` (the wire value where `value` is a rendering of it, else `null`), `at` |
| `table` | `index` and a column per table column (with a scope, `target` first); every cell the MIB's rendering, a missing cell empty |
| `probe` | `target`, `endpoint`, `reachable`, `ping_ms`, `answers`, `round_trip_ms`, `sys_name`, `up_time`, `error` |
| `describe` | `name`, `oid`, `module`, `kind`, `syntax`, `access`, `units`, `enumeration` (`up(1), down(2)`), `index`, `description` |
| `resolve` | `name`, `oid` |
| `identify` | `target`, `answered`, `model`, `vendor`, `modules` |
| `neighbors` | `target`, `port`, `neighbor`, `neighbor_port`, `management_addresses` |
| `links` | `a`, `b` |
| `config show` | `key`, `value`, `source`; with `--target`, `setting`, `value`, `origin`; secrets as `***` |
| `mib list` | `modules`, `scope`, `state`, `source`, `assembly` |

A read that failed is never a record: each target that did not answer is named once on standard error
(`fathom: core-2: …`), and the exit code says how it went ([When it fails](../how-to/cli.md#when-it-fails)).

**Targets on standard input.** `-` for a target reads the targets from standard input, one a line: each line trimmed,
empty lines and lines that start with `#` skipped, each word what it would be on the command line (an address, or with a
configuration a target's name or a scope's path). An empty list is refused.

`export` prints the template, `snapshot` the recording, and `mib key` the public key in PEM.

## Templates

`fathom export --format zabbix|prometheus` and `Export-SnmpTemplate -Format zabbix|prometheus` write a template from a
device's walk, from the configuration's watches, or for a scope (`fathom export acme/hq --config …`).

**Zabbix.** A YAML export, `zabbix_export` at version `6.4`, which Zabbix 6.4 and later import (the lab imports it into
7.4). A template has an item per scalar (type `SNMP_AGENT`, its `snmp_oid` the instance, its `key` the MIB name, `FLOAT` for
a number and `TEXT` otherwise, the MIB's `UNITS` and `DESCRIPTION`, a value map for an enumeration, and change-per-second
preprocessing for a counter), a discovery rule per table (`<table>.discovery`, `discovery[{#SNMPVALUE},<first column>]`)
with an item prototype per column (`<column>[{#SNMPINDEX}]`), and a value map per enumeration. Each object's UUID is derived
from its name, so exporting again gives the same UUIDs and an import updates rather than duplicates. Exported for a
scope, it adds a template per watch, with a trigger per rule and per observed policy, and a host per target, in a host group named for its environment, with its SNMP interface and its tags; the
community and v3 passphrases are macros (`{$SNMP_COMMUNITY}`, `{$SNMPV3_AUTHPASS}`, `{$SNMPV3_PRIVPASS}`) of the secret
type, never the values. A trigger compares the value, names an object (`Object.Name == "ifOperStatus.2"` for one row,
`Object.Name.StartsWith("ifOperStatus.")` for every row, as the rule is written to fire in Fathom) and joins with `&&`,
`||` and `!`; a rule or an observed policy it cannot say refuses the export, naming the rule's key.

**Prometheus.** A module for snmp_exporter's generator (`generator.yml`, not `snmp.yml`): `modules: <name>: walk:` with
the OIDs of the scalars and tables, and `lookups:` where a table has an index and a description column. Run the generator
on it to make the `snmp.yml` snmp_exporter loads; it names and types the metrics. The module is named by
`--template-name`, else the device's `sysName`.

## The HTTP API

`app.MapFathom()` serves the routes under `Api: Path` (`/snmp`). JSON names are camel case (`targets`, `lastTickAt`), and
null values are written.

| Route | Returns |
| --- | --- |
| `GET /configuration` | the configuration as nested objects with the configuration's own key names, the packages' sections (`Store`, `AgentX`) included, secrets as `***` |
| `PUT /configuration/{key}` | a JSON value for the key, its parts separated by `/`: `204`; `405` unless `Api: Writable`; `400` with the reason when the write is refused |
| `GET /environments` | `[ { "name", "targets", "scopes": [ … ] } ]` |
| `GET /targets`, `GET /environments/{env}/targets`, `GET /targets/{name}` | `{ "name", "address", "version", "tags": { … }, "identity": { "objectId", "model", "vendor", "enterprise", "modules" } }`, `identity` `null` until identified; never a credential |
| `GET /targets/{name}/get?objects=a,b` | `[ { "environment", "scope", "target", "object", "oid", "type", "value", "at", "failure" } ]` |
| `GET /targets/{name}/table/{table}` | `[ { "index", "columns": { "<column>": "<value>" } } ]` |
| `POST /identify` | `{ "identified": <how many answered> }` |
| `POST /explore?hops=n` | `{ "targets": <how many the tree holds now> }` |
| `GET /plane/status` | `{ "polls", "answering", "broken", "ticks", "failures", "lastTickAt", "lastDuration", "lastFailureAt", "lastFailure" }` |
| `GET /plane?where=…` | server-sent events, below |

A sample's `value` over HTTP is its text as the MIB's display hint renders it (an enumeration's number, not its label), and a
table's cells are plain text.

**The plane as events.** `GET /plane` answers `text/event-stream`: a comment line `: connected`, then one event per
sample, a `data:` line holding the sample's JSON and an empty line. A failed read is an event too, its `failure`
`"<Type>: <message>"`, its `type` `Null` and its `value` empty. There are no `event:`, `id:` or `retry:` fields, so a client
that reconnects starts from now.

```text
: connected

data: {"environment":"lab","scope":"dc-a","target":"core-1","object":"sysName.0","oid":"1.3.6.1.2.1.1.5.0","type":"OctetString","value":"core-1","at":"2026-12-04T06:35:11.0493590+00:00","failure":null}

```

**Errors** are `application/problem+json` (`type`, `title`, `status`, `detail`): an unknown object is `400`, an unknown
table `404`. A `where` that does not compile is `400` with the reason as plain text.

## The history store

The `store` sink writes every sample it admits to one table, `snmp_samples`, in whatever relational database the host
gives `AddFathomStore` (SQLite in Fathom's own tests). The store creates the table if it is not there; it has no
migrations.

| Column | Holds |
| --- | --- |
| `Id` | a 64-bit key |
| `Target`, `Environment`, `Scope` | where the sample came from (nullable) |
| `Oid` | dotted |
| `Type` | the SMI type, as a number |
| `Number` | an INTEGER, Counter32, Gauge32, TimeTicks or Counter64 (a Counter64 above 2⁶³ as a negative 64-bit number) |
| `Bytes` | an OCTET STRING, Opaque or IpAddress, as its bytes; an OBJECT IDENTIFIER as its arcs |
| `At` | when it was read, as UTC ticks |

An index covers `(Target, Oid, At)`. A failed read is not stored. Samples are written in batches of `BatchSize`, or after
`FlushInterval` when a batch is not full, and a batch in hand is written when the host stops. With `Retention`, each write
deletes the rows older than it ([`Store`](config-file.md#store)).

## Logs, metrics and traces

**Logs.** Every event Fathom logs has a fixed id, listed with its level and message in [Diagnostics](diagnostics.md), in
categories `Fathom.{Kind}.{environment}.{scope}.{target}` (`Reads`, `Polls`, `Wire`, `Rules`), which `Logging` sets levels
for.

**Metrics and traces.** The meter and the activity source are both named `Fathom.Snmp.Core` (`Fathom.Snmp.AgentX` for AgentX).

| Instrument | Kind |
| --- | --- |
| `fathom.reads` | counter |
| `fathom.poll.ticks`, `fathom.poll.failed` | counters |
| `fathom.poll.duration` | histogram, seconds |
| `fathom.exchange.retransmits` | counter |
| `fathom.exchange.pending`, `fathom.host.udp.undelivered` | gauges |
| `fathom.usm.stats`, `fathom.usm.engine_boots` | observable counters |
| `fathom.plane.readers` | gauge |
| `fathom.plane.dropped` | counter |
| `fathom.targets` | gauge |
| `fathom.agentx.sessions`, `fathom.agentx.registrations`, `fathom.agentx.dispatched`, `fathom.agentx.timeouts`, `fathom.agentx.notifications`, `fathom.agentx.opened` | AgentX |

Spans are `snmp.poll` and `snmp.exchange`. Tags are `fathom.node`, `fathom.tick`, `fathom.target`, `fathom.operation`,
`fathom.agent`, `fathom.usm.counter`, `snmp.request_id`, `error.type`, `server.address` and `server.port`, and
`fathom.agentx.pdu` and `fathom.agentx.subagent` for AgentX. `FathomTelemetryNames` holds each as a constant, for a view or
an alert written in code.

## Next steps

- [The configuration file](config-file.md) and [Configuration cookbook](../configuration-cookbook.md).
- [The fathom CLI](../how-to/cli.md): every command, with runs against the lab.
- [Diagnostics](diagnostics.md): every event id.
