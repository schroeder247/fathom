# Learn the fathom command line

This path takes an administrator from a first `fathom get` to maps of the network, templates, recordings, and scripts
that run with no one at the keyboard. It has six levels, and each builds on the ones before it. You don't need to know
C#: every page and section it sends you to is written for the terminal.

> [!NOTE]
> Scripting in PowerShell? [The PowerShell path](powershell.md) teaches the same tasks as cmdlets, whose results are
> objects. Every `fathom` command names its cmdlet in its help, so you can use both.

| Level | Stage | When you finish it, you can |
| --- | --- | --- |
| [1. Read a device](#level-1-read-a-device) | Beginner | Read objects from a device, find any command's options and examples, and read what a failure says |
| [2. Walks, tables, and the MIB](#level-2-walks-tables-and-the-mib) | Beginner | Read whole subtrees and tables, ask the MIB what an object is, and write results for a spreadsheet or a program |
| [3. Work from a configuration](#level-3-work-from-a-configuration) | Intermediate | Name your devices in a file, read a whole scope at once, check the file, and find where each setting came from |
| [4. Write and secure](#level-4-write-and-secure) | Intermediate | Preview and make a write, and keep communities and passphrases out of history and the process list |
| [5. Watching, maps, templates, and recordings](#level-5-watching-maps-templates-and-recordings) | Advanced | Identify devices, map their cables, poll on an interval, export a template, and record a device to replay |
| [6. Script it](#level-6-script-it) | Advanced | Write scripts that act on exit codes and JSON, read secrets from files, and run on a schedule |

Each level has the same parts:

- **What you'll learn:** the skills the level adds.
- **Read:** the pages and sections to read, in order.
- **Try it:** exercises to run against [the lab](lab.md), each with a solution to compare yours with.
- **Check yourself:** what you should be able to do before you move on.

The commands are written for Bash or zsh. In PowerShell or cmd, the `fathom` lines are the same; the lines around them,
such as `echo $?`, are the shell's own ([level 6](#level-6-script-it) shows each).

## Before you start

- You use a terminal: run a command, read its output, redirect it to a file, and pipe it into another command.
- You have `fathom`: from a release, as [Install](../get-started/install.md#install-from-a-release) shows, or from a
  checkout, where `fathom …` means `dotnet run --project src/Fathom.Snmp.Cli -- …`.
- [The lab](lab.md) is running. It needs a checkout and the .NET SDK; without them, [serve a recording](lab.md#installed-from-a-release-with-no-checkout)
  of a device you may read, and skip the writes.
- Know `snmpget` and `snmpwalk`? Read [Coming from Net-SNMP](coming-from-net-snmp.md). New to SNMP? Read
  [SNMP and Fathom, in plain words](snmp-and-fathom.md).

> [!TIP]
> Every command explains itself, with examples: `fathom help <command>`, or `fathom <command> --help`. `fathom --help`
> lists the commands, the exit codes and the environment variables.

## Level 1: Read a device

**Stage:** Beginner. **Before it:** [Before you start](#before-you-start).

### What you'll learn

- Read one object, or several in one request, by name or by OID.
- Name a target: a host, `host:port`, or an IPv6 address in brackets.
- Find a command's options and examples without leaving the terminal.
- Read the one line a failure writes, and its exit code.

### Read

1. [Quickstart: the CLI](../get-started/quickstart-cli.md), sections 1 to 4, and *When something is wrong*.
2. [Use the CLI](../how-to/cli.md): [The shape of a command](../how-to/cli.md#the-shape-of-a-command),
   [Options](../how-to/cli.md#options) and [get](../how-to/cli.md#get).

### Try it

**Exercise 1.1: Read core-2.** Read `core-2`'s name, location and uptime in one request.

<details>
<summary>Solution</summary>

```text
fathom get 127.0.0.1:1162 sysName sysLocation sysUpTime
```

Output:

```text
sysName = core-2
sysLocation = dc-a, rack 5
sysUpTime = 3.04:05:06.00
```

One request carries all three. The uptime is days, then hours, minutes and seconds.

</details>

**Exercise 1.2: Find an option.** Without leaving the terminal, find out how to read the object *after* `sysName.0`, as
`snmpgetnext` does, and read it from `core-1`.

<details>
<summary>Solution</summary>

`fathom help get` lists `--next` among its options:

```text
fathom get 127.0.0.1:1161 sysName.0 --next
```

Output:

```text
sysLocation = dc-a, rack 4
```

</details>

**Exercise 1.3: Ask a device that isn't there.** Read `sysName` from `127.0.0.1:9`, where nothing answers, waiting one
second, and print the exit code.

<details>
<summary>Solution</summary>

```text
fathom get 127.0.0.1:9 sysName --timeout 1s
echo $?
```

Output:

```text
fathom: '127.0.0.1:9' did not answer within 3s (3 attempts of 1s); a wrong community or an access list on the agent looks the same as a host that is down: check --community (or FATHOM_COMMUNITY) and which managers the agent allows
3
```

The wait is three seconds because a request is sent again twice (`--retries 2`) before it gives up. Exit code `3` is
*no answer*.

</details>

### Check yourself

- You can read any object from any device you may reach, by name.
- You know where a command's options and examples are, with no web page open.
- You know that a wrong community looks like a device that is down, and exits `3`.

## Level 2: Walks, tables, and the MIB

**Stage:** Beginner. **Before it:** level 1.

### What you'll learn

- Walk everything beneath an object, and stop early.
- Read a table as rows and columns.
- Ask the MIB what an object is, and turn names into OIDs and back, with no device asked.
- Write the same results as aligned columns, CSV or JSON.
- Load a vendor's MIB once, for every later run.

### Read

1. [Use the CLI](../how-to/cli.md): [walk](../how-to/cli.md#walk), [table](../how-to/cli.md#table),
   [describe](../how-to/cli.md#describe), [resolve](../how-to/cli.md#resolve) and
   [Output formats](../how-to/cli.md#output-formats).
2. [Vendor names](../how-to/cli.md#vendor-names) and [Compile vendor MIBs into types](../how-to/cli.md#compile-vendor-mibs-into-types).

### Try it

**Exercise 2.1: Find the dark port.** Which of `core-1`'s ports is down? Give its description.

<details>
<summary>Solution</summary>

```text
fathom walk 127.0.0.1:1161 ifOperStatus
fathom get 127.0.0.1:1161 ifDescr.2
```

Output:

```text
ifOperStatus.1 = up
ifOperStatus.2 = down
ifDescr.2 = Gi1/0/2
```

The walk's last number is the row. One `table` read gives both columns at once; exercise 2.3 does that.

</details>

**Exercise 2.2: Ask the MIB.** What values may `ifAdminStatus` be set to, and may it be written? What is
`1.3.6.1.2.1.1.6.0`?

<details>
<summary>Solution</summary>

```text
fathom describe ifAdminStatus
fathom resolve 1.3.6.1.2.1.1.6.0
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
sysLocation.0
```

Neither command sends anything: the MIB answers.

</details>

**Exercise 2.3: Hand a table to a spreadsheet.** Save `core-1`'s interface table as `core-1.csv`, and show only its
index, description and status columns.

<details>
<summary>Solution</summary>

```text
fathom table 127.0.0.1:1161 ifTable --output csv > core-1.csv
cut -d, -f1,3,8 core-1.csv
```

Output:

```text
index,ifDescr,ifOperStatus
1,Gi1/0/1,up
2,Gi1/0/2,down
```

CSV has a header, so a spreadsheet opens it as it is. The log and any message go to stderr, so the file holds only rows.

</details>

### Check yourself

- You can choose between `get`, `walk` and `table` for a question.
- You can say what any object is and what it accepts, with no device.
- You know which `--output` a person reads and which a program reads.

## Level 3: Work from a configuration

**Stage:** Intermediate. **Before it:** level 2.

### What you'll learn

- Name devices in a configuration file, grouped in environments and scopes, with settings said once for many.
- Read a target by its name, and every target of a scope by its path.
- Check a configuration before you use it.
- Find which setting is in force for a target, and where it came from.

### Read

1. [Use the CLI: With a configuration](../how-to/cli.md#with-a-configuration) and
   [Read the configuration back](../how-to/cli.md#read-the-configuration-back).
2. [SNMP and Fathom: The words Fathom adds](snmp-and-fathom.md#the-words-fathom-adds).
3. [The configuration file](../reference/config-file.md): read the YAML, skip the C# tabs, and read
   [How a file is read](../reference/config-file.md#how-a-file-is-read).
4. The [configuration cookbook](../configuration-cookbook.md): [Before you start](../configuration-cookbook.md#before-you-start),
   then the recipe closest to your estate; [Expressions](../reference/expressions.md) when a file selects by a condition.

### Try it

**Exercise 3.1: Describe an office.** Write `office.yaml` with an environment `office` and a scope `hq` holding two
switches, `sw-1` at `127.0.0.1:1161` and `sw-2` at `127.0.0.1:1162`. Say the community and a two-second timeout once,
for both, but give `sw-2` five seconds. Check the file.

<details>
<summary>Solution</summary>

```yaml
Fathom:
  Environments:
    office:
      Community: public
      Timeout: 00:00:02
      Scopes:
        hq:
          Targets:
            - Name: sw-1
              Address: 127.0.0.1:1161
            - Name: sw-2
              Address: 127.0.0.1:1162
              Timeout: 00:00:05
```

```text
fathom config validate --config office.yaml
```

Output:

```text
office.yaml: valid -- 2 target(s) in 1 environment(s)
```

</details>

**Exercise 3.2: Read the scope.** Read `sysName` from every switch in `hq`, in one command.

<details>
<summary>Solution</summary>

```text
fathom get office/hq sysName --config office.yaml
```

Output:

```text
sw-1	sysName = core-1
sw-2	sysName = core-2
```

Each line starts with the target's name in the configuration. The answers arrive in whatever order the switches answer.

</details>

**Exercise 3.3: Who said that?** Which timeout does `sw-2` run with, and which part of the file said it? And its
community?

<details>
<summary>Solution</summary>

```text
fathom config show --target sw-2 --config office.yaml
```

Output:

```text
Path = office/hq/sw-2  (the tree)
Address = 127.0.0.1:1162  (target row)
Version = V2c  (default)
Community = ***  (environment office)
User =   (default)
Timeout = 00:00:05  (target row)
Retries = 2  (default)
MaxRepetitions = 25  (default)
Deadline =   (default)
InFlight =   (default)
Rate =   (default)
Breaker =   (default)
Interval =   (default)
Stagger =   (default)
```

The nearest level wins: the target's row says five seconds. The community is a secret, so it shows as `***`.

</details>

**Exercise 3.4: Break it on purpose.** Change `sw-2`'s address to `127.0.0.1:99999`, and check the file again.

<details>
<summary>Solution</summary>

```text
fathom config validate --config office.yaml
echo $?
```

Output:

```text
fathom: the Fathom configuration is not usable:
  • Fathom:Environments:office:Scopes:hq:Targets:1 (sw-2): '127.0.0.1:99999' is not an address ('127.0.0.1:99999' is not a valid host:port)
2
```

The message names the key, the target and the value. Put the address back before level 4.

</details>

### Check yourself

- You can read one device, or every device of a scope, by the names your file gives them.
- You know a setting said on an environment reaches every target beneath it, and the nearest one wins.
- You check a file with `config validate` before a script or a service uses it.

## Level 4: Write and secure

**Stage:** Intermediate. **Before it:** level 3.

### What you'll learn

- Preview a write, make it, and put it back.
- Write from a script, where no one can answer a question.
- Keep a community out of shell history and the process list.
- Read through an SNMPv3 user, with passphrases that never touch the command line.

### Read

1. [Use the CLI](../how-to/cli.md): [set](../how-to/cli.md#set) and [SNMPv3](../how-to/cli.md#snmpv3).
2. [SNMP and Fathom: Versions and security](snmp-and-fathom.md#versions-and-security).

### Try it

**Exercise 4.1: Move a switch.** Preview changing `core-1`'s location to `dc-a, rack 9`. Then make the change, read it
back, and put it back.

<details>
<summary>Solution</summary>

```text
fathom set 127.0.0.1:1161 sysLocation "dc-a, rack 9" --what-if
fathom set 127.0.0.1:1161 sysLocation "dc-a, rack 9" --yes
fathom get 127.0.0.1:1161 sysLocation
fathom set 127.0.0.1:1161 sysLocation "dc-a, rack 4" --yes
```

Output:

```text
what if: set sysLocation.0 = dc-a, rack 9 on 127.0.0.1:1161
sysLocation = dc-a, rack 9
sysLocation = dc-a, rack 9
sysLocation = dc-a, rack 4
```

Without `--yes`, `set` asks on a terminal first. `--what-if` sends nothing.

</details>

**Exercise 4.2: Write with no one to ask.** Run the write with no terminal to ask on, as a scheduled script does, without
`--yes`. What happens, and why?

<details>
<summary>Solution</summary>

```text
fathom set 127.0.0.1:1161 sysLocation "dc-a, rack 9" < /dev/null
echo $?
```

Output:

```text
fathom: set changes the device, and there is no terminal to ask on: add --yes to write without asking, or --what-if to see what would be written
2
```

Nothing is written. A script that writes says `--yes`, on purpose.

</details>

**Exercise 4.3: Keep the community out of history.** Read `core-2`'s name with the community from the environment, not
the command line.

<details>
<summary>Solution</summary>

```text
export FATHOM_COMMUNITY=public
fathom get 127.0.0.1:1162 sysName
```

Output:

```text
sysName = core-2
```

In a real shell, set the variable from your secret store, not by typing it. A configuration file can hold the community
too, and [level 6](#level-6-script-it) keeps it out of the file as well.

</details>

**Exercise 4.4: What v3 needs.** Ask for SNMPv3 with no user. What does `fathom` say, and does it send anything?

<details>
<summary>Solution</summary>

```text
fathom get 127.0.0.1:1161 sysName --snmp-version 3
```

Output:

```text
fathom: SNMPv3 needs a user: --user <name> (with --auth-protocol and --priv-protocol as the user's security level asks)
see: fathom get --help
```

A request that can't work is refused before anything is sent, with exit code `2`. The passphrases come from
`FATHOM_AUTH_PASSPHRASE` and `FATHOM_PRIV_PASSPHRASE`, or a prompt that doesn't echo: [SNMPv3](../how-to/cli.md#snmpv3).

</details>

### Check yourself

- You never write to a device without previewing it first, or saying `--yes` on purpose in a script.
- No community or passphrase you use is in your shell history.
- You know which v3 security level each pair of protocol options gives.

## Level 5: Watching, maps, templates, and recordings

**Stage:** Advanced. **Before it:** level 4.

### What you'll learn

- Ask every device of a configuration what it is, and which MIB modules it implements.
- Find who is on each port, and the cables between your devices.
- Poll on an interval, and keep every sample in a file.
- Export a Zabbix template, or a Prometheus module, from what a device implements.
- Record a device, and serve the recording as a device of your own.
- Send a trap, or an inform the manager acknowledges.

### Read

1. [Use the CLI: With a configuration](../how-to/cli.md#with-a-configuration), for `identify`, `neighbors`, `routing`,
   `links` and `watch`, and [export](../how-to/cli.md#export).
2. [Record a device, and play it back](../how-to/cli.md#record-a-device-and-play-it-back), and
   [What a configuration logs](../how-to/cli.md#what-a-configuration-logs).
3. [trap](../how-to/cli.md#trap): a notification to a manager.

### Try it

**Exercise 5.1: What's in the lab, and how is it cabled?** Say what each lab switch is, and which port of `core-1`
connects to which port of `core-2`.

<details>
<summary>Solution</summary>

```text
fathom identify --config samples/Lab/lab.yaml --quiet
fathom links --config samples/Lab/lab.yaml
```

Output:

```text
core-1	linux (netSnmp)	IF-MIB, IP-MIB, LLDP-MIB
core-2	linux (netSnmp)	IF-MIB, IP-MIB, LLDP-MIB
core-1:Gi1/0/1	core-2:Gi1/0/24
```

`--quiet` keeps stderr to failures; without it, the log says what `identify` found. `fathom neighbors core-1` lists who
is on each of `core-1`'s ports, including devices the configuration doesn't name.

</details>

**Exercise 5.2: Keep a record.** Run the lab's watch (`samples/Lab/watch.yaml`) for twelve seconds, and keep every sample
in `samples.jsonl`. Show the first two.

<details>
<summary>Solution</summary>

```text
timeout 12 fathom watch --config samples/Lab/watch.yaml --output jsonl > samples.jsonl
head -2 samples.jsonl
```

Output:

```text
{"target":"core-2","object":"sysName.0","oid":"1.3.6.1.2.1.1.5.0","type":"OctetString","value":"core-2","raw":null,"at":"2026-12-11T19:16:07.7621157Z"}
{"target":"core-1","object":"sysName.0","oid":"1.3.6.1.2.1.1.5.0","type":"OctetString","value":"core-1","raw":null,"at":"2026-12-11T19:16:07.7620825Z"}
```

`jsonl` writes each sample as it arrives, so the file grows while the watch runs. `watch` runs until it's stopped, and
the log of its polls goes to stderr, not the file.

</details>

**Exercise 5.3: Hand a switch to Zabbix.** Export a Zabbix template named `Lab switch` from what `core-1` implements.

<details>
<summary>Solution</summary>

```text
fathom export 127.0.0.1:1161 --template-name "Lab switch" > lab-switch.yaml
head -9 lab-switch.yaml
```

Output:

```text
zabbix_export:
  version: "6.4"
  template_groups:
  - uuid: 4e6527b7d8214d7e92ebc09f6bbc44e9
    name: Templates/Fathom
  templates:
  - uuid: b23ff533e4dc4ae3a35592b29403dba9
    template: Lab switch
    name: Lab switch
```

`--format prometheus` writes an `snmp_exporter` module instead.

</details>

**Exercise 5.4: Make a device of your own.** Record `core-2`, serve the recording on port `16100`, and read it there.

<details>
<summary>Solution</summary>

In one terminal:

```text
fathom snapshot 127.0.0.1:1162 --out core-2.snmprec
fathom serve core-2.snmprec --listen 127.0.0.1:16100
```

`snapshot` says how many objects it recorded, and the file's full path. Then `serve` says:

```text
fathom: serving 62 object(s) from core-2.snmprec at 127.0.0.1:16100 until Ctrl-C
```

In another:

```text
fathom get 127.0.0.1:16100 sysName sysLocation
```

Output:

```text
sysName = core-2
sysLocation = dc-a, rack 5
```

The recording is snmpsim's format, so it's a fixture for any test, and it answers until Ctrl+C.

</details>

**Exercise 5.5: Preview an alarm.** Without sending anything, see what `fathom trap` would send to a manager at
`127.0.0.1` to say `core-1`'s second port went down.

<details>
<summary>Solution</summary>

```text
fathom trap 127.0.0.1 linkDown ifIndex.2 2 ifAdminStatus.2 down --what-if
```

Output:

```text
what if: send trap linkDown (ifIndex.2 = 2, ifAdminStatus.2 = down) to 127.0.0.1:162
```

An address without a port is port 162, where managers listen. Drop `--what-if` to send it; `--inform` waits for the
manager to acknowledge, and exits `3` when it never does.

</details>

### Check yourself

- You can map a network you've just been handed: what each device is, and what's cabled to what.
- You can poll on an interval and keep the samples in a file a program reads.
- You can give a monitoring system a template, and give a test a device.

## Level 6: Script it

**Stage:** Advanced. **Before it:** level 5.

### What you'll learn

- Act on `fathom`'s exit codes, in Bash, PowerShell and cmd.
- Read many targets from a file or a pipe, and tell a partial answer from a full one.
- Filter JSON output with a tool such as `jq`.
- Keep secrets out of the configuration file and the environment, in a credentials directory.
- Run a check on a schedule, with every path and setting written out.

### Read

1. [Use the CLI: When it fails](../how-to/cli.md#when-it-fails): every exit code, and what a script does with each.
2. [Use the CLI: Options](../how-to/cli.md#options): a target of `-` reads targets from standard input, and which word
   wins when an option, a variable and the file disagree.
3. [The configuration file: How a file is read](../reference/config-file.md#how-a-file-is-read) and
   [Secrets](../reference/config-file.md#secrets).
4. [Shell completion](../how-to/cli.md#shell-completion), and [Install: As a container image](../get-started/install.md#as-a-container-image)
   for a host where you'd rather not install anything.

A script runs with no one to read a prompt, so it says everything itself: `--config` with a full path, `--yes` on a
write, and `--output json`, `jsonl` or `csv` for anything it reads. The exit code is `$?` in Bash, `$LASTEXITCODE` in
PowerShell, and `%ERRORLEVEL%` in cmd.

### Try it

**Exercise 6.1: A partial answer.** Put the two lab switches and `127.0.0.1:9` in `hosts.txt`, one a line. Read
`sysName` from all three in one command, waiting one second and sending nothing again, and print the exit code.

<details>
<summary>Solution</summary>

```text
printf '127.0.0.1:1161\n127.0.0.1:1162\n127.0.0.1:9\n' > hosts.txt
fathom get - sysName --timeout 1s --retries 0 < hosts.txt
echo $?
```

Output:

```text
127.0.0.1:1161	sysName = core-1
127.0.0.1:1162	sysName = core-2
fathom: 127.0.0.1:9: '127.0.0.1:9' did not answer within 1s; a wrong community or an access list on the agent looks the same as a host that is down: check --community (or FATHOM_COMMUNITY) and which managers the agent allows
6
```

Exit code `6` is *some answered and some did not*, and each that didn't is named on stderr. `fathom probe -` reads the
same file, and reports a device that doesn't answer as a row rather than a failure.

</details>

**Exercise 6.2: Filter JSON.** Print the switch and the description of every port in the lab that is down, from one
`table` read of the whole configuration.

<details>
<summary>Solution</summary>

```text
fathom table lab ifTable --config samples/Lab/lab.yaml --output json | jq -r '.[] | select(.ifOperStatus == "down") | "\(.target) \(.ifDescr)"'
```

Output:

```text
core-1 Gi1/0/2
```

Each row is an object with the target, the index and every column, named as the MIB names it. In PowerShell,
`ConvertFrom-Json` reads the same output.

</details>

**Exercise 6.3: Keep the community out of the file.** Remove `Community: public` from exercise 3.1's `office.yaml`, and
supply it from a credentials directory instead: one file a key, as systemd's `LoadCredential`, Docker and Kubernetes
hand a process its secrets. Show where `sw-1`'s community comes from.

<details>
<summary>Solution</summary>

The file's name is the key, with `__` between its parts:

```text
mkdir -p creds
printf 'public' > creds/Fathom__Environments__office__Community
CREDENTIALS_DIRECTORY=$PWD/creds fathom config show --target sw-1 --config office.yaml | grep Community
```

Output:

```text
Community = ***  (environment office)
```

The community is said on the environment, as before, but by a file only the service's account may read. Without the
directory, the same line says `(default)`. `fathom config show` without `--target` names the directory as the key's
source.

</details>

**Exercise 6.4: A check that runs every five minutes.** Write `check-switches.sh`: read every switch's name in the
`lab` environment, keep the answers as CSV, and exit `0` when all answered, `1` when some didn't, and `2` when the check
itself failed. Then run it from cron.

<details>
<summary>Solution</summary>

```bash
#!/usr/bin/env bash
# Every switch in the configuration answers, or this script says which did not.
fathom get lab sysName --config /etc/fathom/fathom.yaml --output csv --quiet > /var/tmp/switches.csv
case $? in
  0) exit 0 ;;                                                    # every switch answered
  3|6) echo "some switches did not answer" >&2; exit 1 ;;         # no answer, or a partial one
  *) echo "the check itself failed" >&2; exit 2 ;;                # a wrong configuration, a refused user, a bug
esac
```

```text
*/5 * * * * /usr/local/bin/check-switches.sh
```

The script names its configuration by its full path, because cron starts in another folder with another environment.
Run against the lab's configuration, it exits `0` and the CSV holds one row a switch. On Windows, Task Scheduler runs
the same command; on a Linux host with systemd, a timer unit does.

</details>

### Check yourself

- Your scripts branch on exit codes, and retry only on `3`.
- Your scripts read `json`, `jsonl` or `csv`, never the text meant for people.
- No secret is in a script, a configuration file, or a scheduled task's command line.

## Quick reference

The commands this path uses, by task. `fathom help <command>` has every option, and [Use the CLI](../how-to/cli.md) every
detail.

```text
# Read
fathom get 10.0.0.1 sysName sysUpTime                     # objects, by name, in one request
fathom get 10.0.0.1 ifDescr.1 --next                      # the object after each one
fathom walk 10.0.0.1 ifTable                              # everything beneath a subtree
fathom table 10.0.0.1 ifTable --output csv                # a table as rows
fathom probe 10.0.0.1                                     # is it up, and an agent?

# Ask the MIB (sends nothing)
fathom describe ifOperStatus                              # kind, syntax, access, enumeration
fathom resolve 1.3.6.1.2.1.1.5.0                          # a name for an OID, or an OID for a name
fathom mib import ./vendor-mibs                           # load a vendor's MIBs for every later run

# Write
fathom set 10.0.0.1 sysLocation "rack 9" --what-if        # what would be written
fathom set 10.0.0.1 sysLocation "rack 9" --yes            # write without asking

# With a configuration
fathom get core-1 sysName --config fathom.yaml            # a target by name
fathom get lab/dc-a sysName --config fathom.yaml          # every target of a scope
fathom identify --config fathom.yaml                      # what every target is
fathom neighbors core-1 --config fathom.yaml              # who is on each port
fathom routing core-1 --config fathom.yaml                # OSPF neighbours, BGP peers, IS-IS adjacencies
fathom links --config fathom.yaml                         # the cables between targets
fathom watch --config fathom.yaml --output jsonl          # poll the configuration's watches
fathom config validate --config fathom.yaml               # does it compose?
fathom config show --target core-1 --config fathom.yaml   # what a target runs with, and who said it

# Notifications
fathom trap 10.0.0.5 coldStart                            # a trap, to the manager's port 162
fathom trap 10.0.0.5 linkDown ifIndex.2 2 --inform        # an inform, acknowledged

# Templates and recordings
fathom export 10.0.0.1 > template.yaml                    # a Zabbix template
fathom export 10.0.0.1 --format prometheus                # a Prometheus snmp_exporter module
fathom snapshot 10.0.0.1 --out device.snmprec             # record a device
fathom serve device.snmprec --listen 127.0.0.1:16100      # answer as the recording
```

## Next steps

- [Use the CLI](../how-to/cli.md): every command and option.
- [The PowerShell path](powershell.md): the same tasks as cmdlets, whose results are objects.
- [Use the CLI: When it fails](../how-to/cli.md#when-it-fails), when a device doesn't answer the way you expect.
