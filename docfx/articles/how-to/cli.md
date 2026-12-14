# Use the CLI

`fathom` is the SDK at a terminal. Its commands are named for the task and mirror the
[PowerShell module](../powershell/index.md): `get` reads, `walk` reads everything beneath a subtree, `table`
reads rows and columns, `set` writes, `trap` sends a trap or an inform to a manager, `probe` asks whether a device is up and an agent, `describe` says what the
MIB says of an object, `resolve` turns a name into an OID and back, and `export` writes a monitoring template, and `snapshot` and `serve` record a device and play it back.
With a configuration, `identify`, `neighbors`, `routing`, `links` and `watch` work over its tree, and `config show` and
`config validate` read it back, and `mib` compiles vendor MIB text into the types every run uses. Names work everywhere OIDs do,
because the standard modules are compiled in.

## Prerequisites

- The repository built with the .NET SDK `global.json` pins.
- Something to talk to. Every output on this page comes from the lab: `dotnet run --project samples/Lab` serves
  two switches, `core-1` on `127.0.0.1:1161` and `core-2` on `127.0.0.1:1162` (community `public`, which on the
  lab also writes), and `samples/Lab/lab.yaml` is the configuration that names them. Against a real target,
  substitute its address.

## Install and run

Run it from the source tree:

```text
dotnet run --project src/Fathom.Snmp.Cli -- get 127.0.0.1:1161 sysName
```

Output:

```text
sysName = core-1
```

Or build once and call the binary; put its folder on your `PATH` and the rest of this page reads as written:

```text
dotnet build src/Fathom.Snmp.Cli
src/Fathom.Snmp.Cli/bin/Debug/net10.0/fathom get 127.0.0.1:1161 sysName
```

## The shape of a command

```text
fathom <command> <target> [arguments] [options]
```

A target is `host`, `host:port` or an IPv6 literal in brackets (`[::1]:1161`); port 161 is the default, and a host
name resolves — through the SDK's channel factory, the path `Get-SnmpValue` takes — before anything is sent. With
`--config`, a word is first a target or a scope path in the configuration and then an address. Options go anywhere
after the command.

Every command explains itself, with examples:

```text
fathom help walk
```

Output (abridged):

```text
Description:
  Read every object beneath a subtree (Invoke-SnmpWalk).

Usage:
  fathom walk <target> <subtree> [options]

Options:
  --page-size <n>                 How many objects each GETBULK of the walk asks for (default: 25). SNMPv1 walks with GETNEXT.
  --community <text>              The community string, for an address given here. [default: public]
  --timeout <duration>            How long one exchange may take: 2s, 500ms, 00:00:02, or seconds (default: 5s).

Examples:
  fathom walk 10.0.0.1 system
  fathom walk 10.0.0.1 ifTable --page-size 50
  fathom walk acme/hq system --config fathom.yaml
```

`fathom <command> --help` (or `-h`) prints the same; `fathom --help` lists the commands and `fathom --version`
prints the tool's version.

### Options

| Option | Default | Meaning |
| --- | --- | --- |
| `--community <text>` | `FATHOM_COMMUNITY`, else `public` | the community string. An argument is seen in the process list and kept in shell history; `FATHOM_COMMUNITY` is not |
| `--snmp-version 1\|2c\|3` | `2c` | the protocol version; `--user` implies `3` |
| `--timeout <duration>` | `5s` | how long one exchange may take: `2s`, `500ms`, `00:00:02`, or seconds — as the module binds `-Timeout` |
| `--retries <n>` | `2` | how many times a request is sent again after the first |
| `--mibs <path>` | none | a MIB file or directory to load before the command resolves names; repeat for more |
| `--config <file>` | `FATHOM_CONFIG`, else `fathom.yaml` in the per-user configuration folder | the configuration (`fathom.yaml`, `.json`, `.ini`, or a key-per-file directory), read as every face reads one: the file, its environment overlay, `Fathom__…` environment variables and the credentials directory over it. A target is then a name in it, a scope a path (`lab`, `lab/dc-a`, `*`), a v3 user a name in its `Security` section |
| `--output text\|table\|json\|jsonl\|csv` | `text` | how the records are written; see [Output formats](#output-formats) |
| `--verbose`, `--quiet` | neither | the wire log (each request, each retransmit; for `serve`, each request answered or declined) on stderr; or stderr kept to failures |
| `--user <name>` | none | the SNMPv3 user; see [SNMPv3](#snmpv3) |
| `--auth-protocol`, `--priv-protocol` | none | the v3 user's protocols, when the configuration does not declare the user |
| `--engine-id <hex>` | discovered | the agent's engine ID, when known: the keys are localized to it and discovery is skipped |

A word given on the command line wins over the environment, which wins over the configuration file — beside a
target the configuration names, too. A command's own options — `get --next`, `walk --page-size`, `set --yes`,
`--what-if` and `--type`, `export --format` and `--template-name` — are under that command below. A target of `-`
reads targets from standard input, one a line, as one scope: `cut -f1 hosts.tsv | fathom get - sysName`.

## get

`get` is `Get-SnmpValue`: the objects, in one request.

```text
fathom get 127.0.0.1:1161 sysName sysUpTime sysLocation
```

Output:

```text
sysName = core-1
sysUpTime = 3.04:05:06.00
sysLocation = dc-a, rack 4
```

Every line is the MIB name and the value as the MIB renders it: an enumeration by its label, a `PhysAddress` by
its DISPLAY-HINT, an OID value by its name. A scalar goes by its own name, its one instance being `.0`; the
records of `--output json` and `csv` keep the instance's name, which for `sysUpTime.0` is `sysUpTimeInstance` because
DISMAN-EVENT-MIB names that exact instance.

With `--next`, each object's successor — the object need not exist to have one — in one GETNEXT, as
`Get-SnmpValue -Next` reads it:

```text
fathom get 127.0.0.1:1161 sysDescr.0 ifIndex --next
```

Output:

```text
sysObjectID = linux
ifIndex.1 = 1
```

## walk

`walk` is `Invoke-SnmpWalk`: every object beneath the subtree, printed as it arrives (`| head` stops it early),
ending at the subtree's boundary.

```text
fathom walk 127.0.0.1:1161 ifOperStatus
```

Output:

```text
ifOperStatus.1 = up
ifOperStatus.2 = down
```

At v2c and v3 a walk reads with GETBULK; `--page-size` is how many objects each request asks for (GETBULK's
max-repetitions, 25 when not given). It changes the round trips, never the answer. SNMPv1 has no GETBULK and
walks with GETNEXT, one object at a time.

```text
fathom walk 127.0.0.1:1161 ifDescr --page-size 2
```

Output:

```text
ifDescr.1 = Gi1/0/1
ifDescr.2 = Gi1/0/2
```

A walk rooted at an instance (`fathom walk 127.0.0.1:1161 sysName.0`) answers that instance.

## table

`table` is `Get-SnmpTable`: a conceptual table, by name or OID, one line a row, its cells rendered by the MIB.
As text, a header and tab-separated cells, so it pipes into `cut`; `--output table` aligns the columns.

```text
fathom table 127.0.0.1:1161 ifTable --output table
```

Output (the first nine columns):

```text
index  ifIndex  ifDescr  ifType          ifMtu  ifSpeed     ifAdminStatus  ifOperStatus  ifLastChange
1      1        Gi1/0/1  ethernetCsmacd  1500   1000000000  up             up            00:00:00
2      2        Gi1/0/2  ethernetCsmacd  1500   1000000000  up             down          00:00:00
```

A name that is not a table is refused, saying what it is:

```text
fathom: 'ifDescr' is not a table: the MIB defines ifDescr as a column
```

## set

`set` is `Set-SnmpValue`: pairs of an object and a value, written in one request — one transaction, so all of
them are written or none. The MIB types each value: an enumeration takes its label (`down`) or its number, an OID
its name or dotted form, a string its text. What the agent says it now holds is printed.

A write changes a production device, so on a terminal `set` asks first, as the module's High impact does:

```text
fathom set 127.0.0.1:1161 sysLocation "rack 9"
```

Output:

```text
write sysLocation.0 = rack 9 on 127.0.0.1:1161? [y/N] y
sysLocation = rack 9
```

Anything but `y` or `yes` writes nothing (`fathom: nothing written`, exit `0`). `--yes` writes without asking:

```text
fathom set 127.0.0.1:1161 sysLocation "dc-a, rack 4" ifAdminStatus.2 down --yes
```

Output:

```text
sysLocation = dc-a, rack 4
ifAdminStatus.2 = down
```

`--what-if` says what it would write, each value as the MIB reads it, and sends nothing:

```text
fathom set 127.0.0.1:1161 sysLocation "rack 9" --what-if
```

Output:

```text
what if: set sysLocation.0 = rack 9 on 127.0.0.1:1161
```

With no terminal to ask on — a script, a pipe — and neither option, nothing is written and the command is refused
(exit `2`):

```text
fathom: set changes the device, and there is no terminal to ask on: add --yes to write without asking, or --what-if to see what would be written
```

A value the object cannot hold is refused before anything is asked or sent, naming what it can hold:

```text
fathom: 'sideways' cannot be written to ifAdminStatus.2: 'sideways' is not a value of ifAdminStatus: give one of up(1), down(2), testing(3)
```

The agent refusing the write is its answer: `noAccess` or `authorizationError` exits `4` (refused), any other
error-status — `notWritable`, `wrongType` — `5`.

An object no loaded MIB defines has no syntax to type the value by, so `--type` says it: `integer`, `unsigned`,
`counter32`, `counter64`, `gauge`, `timeticks`, `string`, `hex`, `oid` or `ipaddress` (net-snmp's letters `i u c
s x o a t` are taken too). Without it, such an object is refused before anything is sent; with a MIB, `--type` is
not needed and a disagreeing one is refused.

## trap

`trap` sends a notification to a manager: a trap, or with `--inform` an inform, which the manager acknowledges
(`Send-SnmpTrap`). The notification is named by the MIB (`linkDown`, `coldStart`) or written as an OID, and its varbinds
are object–value pairs typed by the MIB, as `set`'s are. An address without a port is the manager's port, 162, not an
agent's 161, and so is a target `--config` names whose address names no port. `--uptime` is at most what TimeTicks
carries, about 497 days:

```text
fathom trap 127.0.0.1:1162 linkDown ifIndex.2 2 ifAdminStatus.2 down
```

Output, on stderr; stdout stays empty:

```text
fathom: trap linkDown sent to 127.0.0.1:1162
```

A trap is not answered, so sent is all there is to say. `--inform` waits for the acknowledgement, and sends the same
request again, as `--retries` says, until it comes:

```text
fathom trap 127.0.0.1:1162 linkUp ifIndex.2 2 --inform
```

Output:

```text
fathom: inform linkUp acknowledged by 127.0.0.1:1162
```

An inform nobody acknowledges exits `3`, no answer, as a read of a dark device does:

```text
fathom trap 127.0.0.1:9 coldStart --inform --timeout 1s
```

Output:

```text
warn: Fathom.SnmpNotificationSender[1501] Inform to 127.0.0.1:9 was never acknowledged after 3 attempt(s); the manager may not have it
fathom: '127.0.0.1:9' did not acknowledge the inform (3 attempt(s) of 1s)
```

`--what-if` says what would be sent and where, and sends nothing:

```text
fathom trap 10.0.0.5 coldStart --what-if
```

Output:

```text
what if: send trap coldStart to 10.0.0.5:162
```

`--uptime 3d` sets the `sysUpTime.0` the notification carries, which is otherwise how long the `fathom` process has
been up: a fraction of a second. A name the MIB defines as anything but a notification is refused with exit code `2`,
and so is `--inform` at `--snmp-version 1`, which has no inform. To see what arrives, use a receiver:
`Receive-SnmpTrap` in PowerShell, or net-snmp's `snmptrapd`.

## probe

`probe` is `Test-SnmpTarget`: a ping, then one read of `sysName.0` and `sysUpTime.0`, of each target. It answers
whether the host is reachable, whether the agent answers, the round trip, and what the agent calls itself:

```text
fathom probe 127.0.0.1:1161 127.0.0.1:1162 127.0.0.1:9 --timeout 500ms --retries 0
```

Output:

```text
target          endpoint        reachable  ping_ms  answers  round_trip_ms  sys_name  up_time     error
127.0.0.1:1161  127.0.0.1:1161  true       0        true     13.1           core-1    3.04:05:06
127.0.0.1:1162  127.0.0.1:1162  true       0        true     0.3            core-2    3.04:05:06
127.0.0.1:9     127.0.0.1:9     true       0        false                                         '127.0.0.1:9' did not answer within 0.5s
```

Every target is probed; when some did not answer the command exits `6`, and `3` when none did, so a script can
tell part of the list is dark. `reachable` is blank where no ICMP echo can be sent from this host (a container
without the capability, a host with no `ping`); the SNMP answer decides.

## describe

`describe` is `Get-SnmpMibNode`: what the MIB says of an object — its OID, module, kind, syntax (the textual
convention and the base type), access, units, enumeration, index and description, the facts it has. No device is
asked. A name, an instance (`sysName.0`) or an OID:

```text
fathom describe 1.3.6.1.2.1.2.2.1.7
```

Output:

```text
name:        ifAdminStatus
oid:         1.3.6.1.2.1.2.2.1.7
module:      IF-MIB,RFC1213-MIB
kind:        Column
syntax:      Integer
access:      ReadWrite
enumeration: up(1), down(2), testing(3)
```

```text
fathom describe sysName
```

Output:

```text
name:        sysName
oid:         1.3.6.1.2.1.1.5
module:      SNMPv2-MIB,RFC1213-MIB
kind:        Scalar
syntax:      DisplayString (OctetString)
access:      ReadWrite
```

The embedded standard set keeps no descriptions; a module loaded with `--mibs` shows its `DESCRIPTION` and
`UNITS`.

## resolve

`resolve` is `Resolve-SnmpName`: a name to its OID, or an OID to its name, instance included. No device is asked.

```text
fathom resolve sysName
fathom resolve 1.3.6.1.2.1.1.5.0
```

Output:

```text
1.3.6.1.2.1.1.5
sysName.0
```

## export

Walk what a device implements and write a monitoring template of it: Zabbix by default, `--format prometheus` for
an `snmp_exporter` module. A Zabbix template is named after the target as written, a Prometheus module after the
device's own `sysName`; `--template-name` names either. The subtree defaults to mib-2.

```text
fathom export 127.0.0.1:1161 system --format prometheus
```

Output:

```text
modules:
  core-1:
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

```text
fathom export 127.0.0.1:1161 system > core-1.yaml
```

Output (abridged):

```text
zabbix_export:
  version: "6.4"
  template_groups:
  - uuid: 4e6527b7d8214d7e92ebc09f6bbc44e9
    name: Templates/Fathom
  templates:
  - uuid: dd778a912c6641bdadf8d3613eba37a1
    template: 127.0.0.1:1161
    name: 127.0.0.1:1161
    items:
    - uuid: d998bbcc48424f4990e952663c7a5b26
      name: sysName
      type: SNMP_AGENT
      snmp_oid: 1.3.6.1.2.1.1.5.0
      key: sysName
```

Verifying the Zabbix template against a real server is [Verify a template in Zabbix](verify-in-zabbix.md). A scope
of a configuration exports as the configuration says — see [With a configuration](#with-a-configuration).

## Output formats

`--output` writes the same records in the form the reader needs: `text` is the command's own lines (above), a scalar
by its bare name (`sysName = core-1`, its one instance being `.0`) and a row with its instance (`ifDescr.2 = eth1`),
`table` aligned columns, `json` one array of objects a program parses, `jsonl` one object a line, written and
flushed as each arrives (the form for `watch`, and for anything a script reads as it goes), `csv` the same columns with a header,
quoted as RFC 4180 says. A read's record is its target, the object's name with its instance (`sysName.0`), its OID, its type, the value as the MIB
renders it, the raw value where the rendering is not it — an enumeration's number, a TimeTicks count — as a
number, and when it was read:

```text
fathom get 127.0.0.1:1161 sysName ifAdminStatus.1 --output json
```

Output:

```text
[
{"target":"127.0.0.1:1161","object":"sysName.0","oid":"1.3.6.1.2.1.1.5.0","type":"OctetString","value":"core-1","raw":null,"at":"2026-12-11T19:27:46.0345202Z"},
{"target":"127.0.0.1:1161","object":"ifAdminStatus.1","oid":"1.3.6.1.2.1.2.2.1.7.1","type":"Integer","value":"up","raw":1,"at":"2026-12-11T19:27:46.0345202Z"}
]
```

```text
fathom get 127.0.0.1:1161 sysName ifAdminStatus.1 --output csv
```

Output:

```text
target,object,oid,type,value,raw,at
127.0.0.1:1161,sysName.0,1.3.6.1.2.1.1.5.0,OctetString,core-1,,2026-12-11T19:27:46.6151994Z
127.0.0.1:1161,ifAdminStatus.1,1.3.6.1.2.1.2.2.1.7.1,Integer,up,1,2026-12-11T19:27:46.6151994Z
```

```text
fathom get 127.0.0.1:1161 sysName ifAdminStatus.1 --output table
```

Output:

```text
target          object           oid                    type         value   raw  at
127.0.0.1:1161  sysName.0        1.3.6.1.2.1.1.5.0      OctetString  core-1       2026-12-11T19:27:47.1823081Z
127.0.0.1:1161  ifAdminStatus.1  1.3.6.1.2.1.2.2.1.7.1  Integer      up      1    2026-12-11T19:27:47.1823081Z
```

A table's records are its rows (`index` and the columns), a probe's its findings, `describe`'s the node's facts.
JSON and CSV are written as the read arrives; nothing found is `[]`, or the CSV header alone. Questions,
diagnostics and the log go to stderr, so stdout always parses.

## SNMPv3

`--user` names the user, and implies `--snmp-version 3`. A user the configuration's `Security` section declares is
used as declared — its protocols and passphrases come from there:

```text
fathom get 10.0.0.9 sysName --config fathom.yaml --user ops
```

Otherwise `--auth-protocol` and `--priv-protocol` say the user's security level — neither is noAuthNoPriv, the
first alone authNoPriv, both authPriv — by the SDK's names (`HmacSha256`, `Aes128`, …) or the common ones
(`SHA-256`, `AES`). A passphrase is **never** a command-line argument, because shell history and the process list
keep what is typed there: it comes from `FATHOM_AUTH_PASSPHRASE` and `FATHOM_PRIV_PASSPHRASE`, or, on a terminal
with neither set, from a prompt that does not echo.

```text
export FATHOM_AUTH_PASSPHRASE FATHOM_PRIV_PASSPHRASE     # set from your secret store
fathom get 10.0.0.9 sysName --user ops --auth-protocol SHA-256 --priv-protocol AES
fathom set 10.0.0.9 sysLocation "rack 9" --user ops --auth-protocol SHA-256 --priv-protocol AES --yes
```

The output is a read's, as above. `--engine-id 80001f8880…` names the agent's engine ID when it is known, so the
request is sent without discovering it first. A request that cannot work is refused before anything is sent:
`--snmp-version 3` with no user (`SNMPv3 needs a user: --user <name> …`), `--priv-protocol` without
`--auth-protocol`, a passphrase shorter than RFC 3414 allows, and — with no terminal — a passphrase in neither
variable, naming the variable.

## With a configuration

Hand the CLI the same configuration the SDK and PowerShell read, and a target is a name in it, a scope a path in it,
and the commands that work over a tree exist. Every line then names its target:

```text
fathom get core-1 sysName --config samples/Lab/lab.yaml
```

Output:

```text
core-1	sysName = core-1
```

A scope path reads every target beneath it — the depth is the blast radius:

```text
fathom walk lab/dc-a sysName --config samples/Lab/lab.yaml
```

Output:

```text
core-1	sysName = core-1
core-2	sysName = core-2
```

`get`, `walk`, `table`, `set` and `probe` take a target's name or a scope's path (`*` is every target); a word the
configuration does not name is tried as an address. A named target is read with the configuration's words — its community,
version, user and reach; the options on the command line describe an address.

`identify` asks every target of a scope what it is and which modules it implements:

```text
fathom identify --config samples/Lab/lab.yaml
```

Output:

```text
core-1	linux (netSnmp)	IF-MIB, IP-MIB, LLDP-MIB
core-2	linux (netSnmp)	IF-MIB, IP-MIB, LLDP-MIB
```

A target that did not answer is listed as `did not answer`, and the command exits `6` (`3` when none did).

`neighbors` is who is on each port, as LLDP hears it — the port, the neighbour, its port and where it is managed:

```text
fathom neighbors core-1 --config samples/Lab/lab.yaml
```

Output:

```text
core-1:Gi1/0/1	core-2	Gi1/0/24	127.0.0.1
```

`routing` is who a router talks routing to, each protocol from its standard MIB — the protocol, the neighbour's router
id (an IS-IS system id as routers print it), the address the protocol reaches it at, the state, and a BGP peer's AS.
Every state is listed, since a peer that is down is the one worth seeing; `--protocol ospf`, `bgp` or `isis` reads one:

```text
fathom routing core-1 --config samples/Lab/lab.yaml
```

Output:

```text
ospf	10.255.0.2	10.40.0.2	full
bgp	10.255.0.2	10.255.0.2	established	AS 64512
bgp	192.0.2.1	192.0.2.1	established	AS 64500
bgp	-	198.51.100.1	active	AS 64501
isis	0102.5500.0002	10.40.0.2	up
```

A scope lists each target's under its name, and `--output csv` or `table` gives every column, `up` among them:

```text
fathom routing lab --protocol ospf --config samples/Lab/lab.yaml --output table
```

Output:

```text
target  protocol  neighbor    address    state  up    remote_as
core-1  ospf      10.255.0.2  10.40.0.2  full   true
core-2  ospf      10.255.0.1  10.40.0.1  full   true
```

`links` is the cables between a scope's targets:

```text
fathom links --config samples/Lab/lab.yaml
```

Output:

```text
core-1:Gi1/0/1	core-2:Gi1/0/24
```

`watch` runs the configuration's `Watches:` and prints every sample until Ctrl-C — or those a predicate selects, in the
plane's grammar (`fathom watch 'Object.Name.StartsWith("ifOperStatus.")' --config fathom.yaml`). The lab's configuration declares
no watches, so there it says `watch: the configuration declares no watches; add a Watches: section`.

`export` of a scope writes what the configuration says of it: a host per target and, per watch, a Zabbix template
(`<template-name> - <watch>`) with its triggers; each host carries the `{$SNMP_COMMUNITY}` (or v3) macros its
interface uses, never the configuration's secret. As Prometheus, one module with the same `lookups` the module's export
writes.

```text
fathom export lab --config samples/Lab/lab.yaml --template-name Lab
```

Output (abridged):

```text
zabbix_export:
  version: "6.4"
  host_groups:
  - uuid: 8e7b4534566e4cc088bf02ef463616e2
    name: lab
  hosts:
  - host: core-1
    name: core-1
    groups:
    - name: lab
    interfaces:
    - type: SNMP
      ip: 127.0.0.1
      port: "1161"
```

Every command that prints records takes `--output` the same way (all but `export`, which writes a template, and
`config validate`, which answers with its exit code): `fathom identify --config samples/Lab/lab.yaml --output table`
aligns the identities under `target  answered  model  vendor  modules`.

## Record a device, and play it back

`snapshot` records what a device answers — everything beneath `internet` by default, or a subtree — in snmpsim's
`.snmprec` format, one variable a line; `serve` answers as the recording until Ctrl-C:

```text
fathom snapshot 127.0.0.1:1161 ifDescr
```

Output:

```text
1.3.6.1.2.1.2.2.1.2.1|4|Gi1/0/1
1.3.6.1.2.1.2.2.1.2.2|4|Gi1/0/2
```

```text
fathom snapshot 10.0.0.1 --out edge-1.snmprec
fathom serve edge-1.snmprec --listen 127.0.0.1:16100
fathom get 127.0.0.1:16100 sysName
```

A recording is a fixture any test can talk to, and the format is snmpsim's, so a recording made here plays in snmpsim
and LibreNMS's recordings play here. A value that is not text is written as hex, with an `x` after its tag (`4x`).

### Serve it with AgentX

`--agentx-master` makes the served recording an AgentX master as well (RFC 2741): subagents — `snmpd -X`, a vendor's
daemon, another `fathom serve` — register their subtrees with it, and a manager reads theirs and the recording's as one
device. Its address is snmpd.conf's `agentXSocket` word, `unix:/var/agentx/master` when it is left out.
`--subagent-of` is the other way round: the recording becomes subtrees of a running master's tree — snmpd's — under the
`--subtree`s it names, registered again whenever the master restarts:

```text
fathom serve edge-1.snmprec --agentx-master tcp:127.0.0.1:7705
fathom serve ups.snmprec --subagent-of tcp:127.0.0.1:7705 --subtree upsMIB
fathom get 127.0.0.1:1161 sysName.0 upsIdentManufacturer.0 upsEstimatedMinutesRemaining.0
```

Output — the master, the subagent, and the read through the master:

```text
fathom: serving 2 object(s) from edge-1.snmprec at 127.0.0.1:1161 until Ctrl-C
fathom: AgentX master at tcp:127.0.0.1:7705: subagents' subtrees join the recording's
```

```text
fathom: serving 2 object(s) from ups.snmprec into the AgentX master at tcp:127.0.0.1:7705 until Ctrl-C
fathom: session 1: the master registered 1 of 1 subtree(s)
```

```text
sysName = edge-1
upsIdentManufacturer = Acme UPS
upsEstimatedMinutesRemaining = 42
```

The recording's community guards the subagents' objects too. A master for a long-running service, and a subagent of code
of your own, are [Extend an agent with AgentX](agentx.md).

## Read the configuration back

`config show` prints every key in force and the source that supplied it — the file (by its full path), environment
variables, or `default` for a value the configuration's types hold that nobody said. A secret is shown as `***`:

```text
fathom config show --config samples/Lab/lab.yaml
```

Output (the path abridged):

```text
Environments:lab:Community = ***  (file …/samples/Lab/lab.yaml)
Environments:lab:Retries = 1  (file …/samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:0:Address = 127.0.0.1:1161  (file …/samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:0:Name = core-1  (file …/samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:1:Address = 127.0.0.1:1162  (file …/samples/Lab/lab.yaml)
Environments:lab:Scopes:dc-a:Targets:1:Name = core-2  (file …/samples/Lab/lab.yaml)
Environments:lab:Timeout = 00:00:02  (file …/samples/Lab/lab.yaml)
```

With `--target`, one target's settled words, each with where it came from in the tree — `default`,
`environment <name>`, `scope <path>`, `target row`, or `policy <name>`:

```text
fathom config show --target core-1 --config samples/Lab/lab.yaml --output table
```

Output:

```text
setting         value            origin
Path            lab/dc-a/core-1  the tree
Address         127.0.0.1:1161   target row
Version         V2c              default
Community       ***              environment lab
User                             default
Timeout         00:00:02         environment lab
Retries         1                environment lab
MaxRepetitions  25               default
Deadline                         default
InFlight                         default
Rate                             default
Breaker                          default
Interval                         default
Stagger                          default
```

The columns are `key  value  source` without `--target`, `setting  value  origin` with it, in every `--output`.
A target a `Discover` found — a sweep, a service, an exploration — is shown too, by its address: its address and
the words its `Discover` block gives say `discovery <service>`, and the levels above it name themselves as they do
for a declared row.

`config validate` composes the configuration and says so — exit `0` — or exits `2` with what is wrong and the key it
is at, the same words a context or a host refuses it with:

```text
fathom config validate --config samples/Lab/lab.yaml
```

Output:

```text
samples/Lab/lab.yaml: valid -- 2 target(s) in 1 environment(s)
```

## Vendor names

`--mibs` loads a module or a directory of them before the command runs, so vendor names resolve:

```text
fathom get 10.0.0.9 acmeSerial.0 --mibs ./vendor-mibs
fathom describe acmeSerial --mibs ./vendor-mibs/ACME-MIB.txt
```

## Compile vendor MIBs into types

`fathom mib import` compiles MIB text into a signed assembly of its types in your cache, as `Import-SnmpMib` does, so
every later run — the CLI, the module, a service reading the same configuration — has the module as types. A file
finds what it imports among the files beside it; a directory compiles every file in it, says each one that does not
compile, and exits `1` if any did not:

```text
fathom mib import ./vendor-mibs
```

Output (the cache paths abridged), for a vendor's three files — its SMI module, its TC module and the MIB that uses
both:

```text
ACME-FAN-MIB	current-user	~/.local/share/fathom-snmp/mibs/b1f6f186f2458356/Fathom.Mibs.ACME-FAN-MIB.dll
ACME-SMI	current-user	~/.local/share/fathom-snmp/mibs/124be738b65682ca/Fathom.Mibs.ACME-SMI.dll
```

and on stderr, for the TC module, which defines no objects of its own:

```text
fathom: ACME-TC.mib: textual conventions only, nothing to compile; the modules that import it use them
```

`--scope all-users` writes the machine's cache instead, which needs elevation. `mib list` shows what the caches hold
and whether each entry still holds (`current`, `stale` when its MIB text changed, `refused` when it does not
verify); `mib verify` exits `0` when every entry holds and `1` with each that does not; `mib remove ACME-FAN-MIB`
deletes a module's entry, asking first on a terminal (`--yes`, `--what-if` as for `set`). A configuration whose
`Mibs` names MIB text is compiled the same way when a command opens it.

To build once and ship — in CI, signed with your own key — see
[typed MIBs](typed-mibs.md#build-once-ship-trust-the-key): `fathom mib key --out ci-signing.pem`, then
`fathom mib build ./mibs/ACME-MIB.mib --out ./dist/acme --key ci-signing.pem`.

## What a configuration logs

Results go to stdout; the context's log goes to stderr, through .NET's console logging provider, one line a record.
So a watch's rule that matches, a policy's audit, a `log` sink and a poll that failed are lines an operator sees,
and `fathom watch --config fathom.yaml > samples.tsv` keeps the samples file clean:

```text
warn: Fathom.Rules.acme[1010] port is down: acme/hq/core-1 ifOperStatus.2 = 2 at 2026-11-20T20:13:30.0000000+00:00
```

What a command already reports as its own outcome — a read's wire, its span and the resilience pipeline's
telemetry — is not said again, so a read that answers writes nothing to stderr, as the module's cmdlets do. The
configuration's `Logging` section filters the rest — Information and up by default, `Logging: { Level: Warning }` for
warnings only — and the context enables redaction, so a community or a passphrase a record carries as structured
state is erased before it is written.

## When it fails

Each outcome has its own exit code, so a script can tell a dark switch from a wrong passphrase from a typo;
`fathom --help` prints the same table. Everything a failure says is one line on stderr, beginning `fathom:`.

| Exit code | Means | On stderr |
| --- | --- | --- |
| `0` | done (and `set` declined at its prompt) | |
| `1` | it could not be done on this machine: a file, a port or a permission; a MIB that does not compile or no longer holds | `fathom: … another program holds that address and port; choose another port.` |
| `2` | the command was wrong: an unknown command or option, a missing argument, an unknown object, subtree or table name, an unknown version, v3 without `--user`, a passphrase that is missing or cannot work, a value the MIB cannot hold, `set` with no terminal and no `--yes`, a host name that resolves to nothing | `fathom: no loaded MIB defines 'thereIsNoSuchObject.0'; load the module that does, or write the OID` |
| `3` | no answer: the target did not answer in time, or could not be reached | `fathom: '127.0.0.1:9' did not answer within 3s (3 attempts of 1s) …` |
| `4` | refused: the agent rejected the SNMPv3 user or its passphrases, or the principal may not do this | `fathom: usmStatsWrongDigests Report from …: the authentication passphrase or protocol for 'ops' is not the agent's` |
| `5` | the agent answered with an error-status (`noSuchName`, `notWritable`, `wrongType`, …) or broke the protocol | `fathom: agent returned error-status 17 (notWritable) at index 1` |
| `6` | some targets answered and some did not; each that did not is named | `fathom: core-2: did not answer` |
| `7` | an error inside fathom: a bug, reported with its stack and a request to report it | |
| `130`, `143` | interrupted by Ctrl-C, or ended by SIGTERM (`watch` and `serve` run until then, and exit `0`) | |

A script retries on `3`, stops on `2` and `4`, and reads `6` as a partial answer. A usage error says where the help is:

```text
fathom: unknown SNMP version '4'; try 1, 2c or 3
see: fathom get --help
```

A host name nothing resolves is `2`, naming it:

```text
fathom: target 'no-such-host.invalid': could not resolve host 'no-such-host.invalid' — nodename nor servname provided, or not known
```

The text after the dash is the operating system's resolver's, and varies by platform.

fathom is not Net-SNMP, and its old Net-SNMP-shaped spellings are refused naming the word that replaced them —
`-c` is `--community`, `-v` `--snmp-version`, `-t` `--timeout`, `-u` `--user`, `-a`/`-x` `--auth-protocol`/`--priv-protocol`,
`-e` `--engine-id`, `-m` `--mibs`, `-p`/`--plan` `--config`, `-f` `--format`, `-T`/`--template` `--template-name`,
`-Cn`/`-Cr` `walk --page-size`, `getnext` `get --next`, `bulkget` `walk --page-size`, `translate` `resolve`; `-A`/`-X`
say where a passphrase comes from instead, and `set`'s type letters are `--type`, needed only where no MIB types the value:

```text
fathom: -c is not an option; use --community
see: fathom get --help
```

## Shell completion

`fathom completion bash`, `zsh`, `fish` or `pwsh` prints a completion script for commands, options and the values
an option takes. Install it where the shell looks, or source it:

```text
fathom completion bash > ~/.local/share/bash-completion/completions/fathom
fathom completion zsh > "${fpath[1]}/_fathom"
fathom completion fish > ~/.config/fish/completions/fathom.fish
fathom completion pwsh >> $PROFILE
```

## Next steps

- [Quickstart: the CLI](../get-started/quickstart-cli.md)
- [Verify a template in Zabbix](verify-in-zabbix.md)
- [Learn the fathom command line](../learn/cli.md) — the same commands as a path, from a first read to scripts, with exercises
- [PowerShell](../powershell/index.md) — the same commands as cmdlets, with a session context
