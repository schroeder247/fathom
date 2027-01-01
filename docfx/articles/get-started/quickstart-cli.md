# Quickstart: the CLI

`fathom` reads, walks and writes SNMP devices from a terminal, MIB-aware, with commands named for the task —
the same ones the PowerShell module has. Five minutes, no hardware: the lab serves two switches on loopback.

## Prerequisites

- [Install](install.md): the `fathom` binary from a release, or a built checkout, where
  `fathom …` means `dotnet run --project src/Fathom.Snmp.Cli -- …`. The lines below show the tool's own command line.
- The lab, in a second terminal:

  ```bash
  dotnet run --project samples/Lab
  ```

  Output:

  ```text
  core-1 answers on 127.0.0.1:1161, core-2 on 127.0.0.1:1162 (community 'public'). Ctrl+C stops the lab.
  ```

## 1. Get

`get` takes a target (`host`, `host:port` or `[::1]:port`; a host name resolves) and any number of names or OIDs,
batched into GET requests as needed.

```bash
fathom get 127.0.0.1:1161 sysName sysUpTime sysLocation
```

Output:

```text
sysName.0 = core-1
sysUpTimeInstance = 3.04:05:06.00
sysLocation.0 = dc-a, rack 4
```

Every line is the MIB name and the value as the MIB renders it; `sysUpTime.0` is named `sysUpTimeInstance` because
the MIB has a name for that exact instance. `--community` defaults to `public` and `--snmp-version` defaults to `2c`.
`--next` reads each object's successor instead.

## 2. Walk

```bash
fathom walk 127.0.0.1:1161 ifOperStatus
```

Output:

```text
ifOperStatus.1 = up
ifOperStatus.2 = down
```

The walk prints as it arrives — `| head` stops it early — and ends at the subtree's boundary. On v2c it reads with
GETBULK; `--page-size` says how many objects each request asks for.

## 3. Table

```bash
fathom table 127.0.0.1:1161 ifTable
```

Output (the first nine columns):

```text
index  ifIndex  ifDescr  ifType          ifMtu  ifSpeed     ifAdminStatus  ifOperStatus  ifLastChange
1      1        Gi1/0/1  ethernetCsmacd  1500   1000000000  up             up            00:00:00.00
2      2        Gi1/0/2  ethernetCsmacd  1500   1000000000  up             down          00:00:00.00
```

`get` and `walk` of a table print the same table; `--list` prints its objects one by one. One line a row, keyed by its index; the columns are the ones the device implements, named and rendered by the MIB.
`--output json` or `--output csv` writes the same rows for a program or a spreadsheet.

## 4. Ask what something is

```bash
fathom probe 127.0.0.1:1161
fathom describe ifOperStatus
```

Example output (timings vary):

```text
target          endpoint        reachable  ping_ms  answers  round_trip_ms  sys_name  up_time     error
127.0.0.1:1161  127.0.0.1:1161  true       0        true     13.1           core-1    3.04:05:06
name:        ifOperStatus
oid:         1.3.6.1.2.1.2.2.1.8
module:      IF-MIB,RFC1213-MIB
kind:        Column
syntax:      Integer
access:      ReadOnly
enumeration: up(1), down(2), testing(3), unknown(4), dormant(5), notPresent(6), lowerLayerDown(7)
```

`probe` reports ICMP ping (`reachable`) and the SNMP response (`answers`) separately. A host can block
ping and still answer SNMP. `describe` looks up an object in the local MIB without contacting the device.

## 5. Write

`set` takes object–value pairs, each value typed by the MIB — `down` for an enumeration. On a terminal it asks
first; `--what-if` says what it would write and sends nothing:

```bash
fathom set 127.0.0.1:1161 ifAdminStatus.2 down --what-if
```

Output:

```text
what if: set ifAdminStatus.2 = down on 127.0.0.1:1161
```

`--yes` writes without asking, which a script needs.

## 6. Work over an environment with a config

Hand the CLI the same config the SDK and PowerShell read, and a target is a name in it, a scope a path in it, and
the commands that work over a tree exist:

```bash
fathom get core-1 sysName --config samples/Lab/lab.yaml       # a name from the configuration, with its words
fathom walk lab/dc-a ifDescr --config samples/Lab/lab.yaml    # a scope path: every target beneath it
fathom identify --config samples/Lab/lab.yaml                 # what every target is: vendor, model, version, serial
fathom table lab ifTable --columns ifDescr,ifOperStatus --config samples/Lab/lab.yaml   # every port of every device, in one table
fathom table core-1 lldpRemTable --config samples/Lab/lab.yaml   # what is plugged into each port
fathom template lab --config samples/Lab/lab.yaml             # Zabbix by default. Add --format prometheus for snmp_exporter.
fathom watch --config samples/Lab/watch.yaml                  # continuous samples. Stop with Ctrl+C.
```

Your own starts with two commands, and the devices that answer are in it by name:

```bash
fathom config init campus --community public --config fathom.yaml
fathom config add 10.0.0.0/24 --config fathom.yaml
```

The second one [scans the network](../reference/network-requirements.md#what-scans-a-network): it asks all 254 addresses,
so run it only on a network you are responsible for. Give it single addresses to ask only those.

A word is first a name in the config and then an address, so `fathom get 127.0.0.1:1162 sysName --config
samples/Lab/lab.yaml` still reads the device at that address.

## When something is wrong

A device that does not answer is one clean line, and exit code `3`; a command that is wrong is exit code `2`
(every code is in `fathom --help`):

```bash
fathom get 127.0.0.1:9 sysName --timeout 1s
```

Output:

```text
fathom: '127.0.0.1:9' did not answer within 3s (3 attempts of 1s)
```

`fathom help <command>` explains any command, with examples.

## Next steps

- [Use the CLI](../how-to/cli.md) — every command and option: `get`, `walk`, `table`, `set`, `probe`, `describe`,
  `resolve`, `watch`, `compare`, `template`, `trap`, `record`, `serve`, `mib`, `secret`, `config init`, `config add`,
  `config show`, `config validate`, SNMPv3, output formats, and with `--config` also `identify`.
- [Tutorial](../tutorial/index.md) — the same environment, in C#.
