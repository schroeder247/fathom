# SNMP and Fathom, in plain words

Read this page before any learning path if SNMP, or Fathom's words for it, are new to you. It explains how SNMP works,
the words the rest of the documentation uses, and which C# type, cmdlet and `fathom` command does each task. There's no
code here: the same ideas serve a C# developer, a PowerShell administrator and an operator at a terminal.

## Managers, agents, and the two ports

```mermaid
flowchart LR
    manager["Manager<br/>your script, Fathom, a monitoring server"]
    agent["Agent<br/>on a switch, a router, a server, a UPS"]
    manager -- "GET, GETNEXT, GETBULK, SET<br/>to UDP 161" --> agent
    agent -- "the response" --> manager
    agent -- "traps and informs<br/>to UDP 162" --> manager
```

| Part | What it does |
| --- | --- |
| Agent | Runs on a device, keeps its management facts, and answers requests on UDP port 161. |
| Manager | Asks agents for those facts, and changes the writable ones. A script that reads a switch is a manager. |
| Notification receiver | Listens on UDP port 162 for the notifications agents send on their own: a **trap**, which no one acknowledges, or an **inform**, which the receiver acknowledges. |

Fathom is both sides in one engine: it reads devices as a manager, receives notifications, and serves agents of its own.
[The lab](lab.md) is Fathom serving two switches, which is why every example in this documentation runs with no hardware.

## Objects, OIDs, and the MIB

- An **object** is one fact a device keeps: its name, how long it has been up, a port's status.
- An **object identifier (OID)** is the object's address in one tree that every vendor shares, written as numbers with
  dots: `1.3.6.1.2.1.1.5` is the device's name.
- A **MIB module** is a text file that names the OIDs beneath one branch and says what each holds: its type, whether it
  can be written, what its numbers mean. `SNMPv2-MIB` names `sysName` (`1.3.6.1.2.1.1.5`); `IF-MIB` names the
  interface table. **The MIB**, in Fathom, is every module it has loaded: the standard ones are built in, and a vendor's
  are loaded from their files.
- An **instance** is one value of an object. A single value has the instance `.0` (`sysName.0`); a table's value has its
  row's index (`ifDescr.2` is the second interface's description). In Fathom, a name without an instance means every
  instance it names: `sysName` reads its one value, `ifDescr` every row.
- Each value has a **type**: an integer (often an enumeration, where `1` means `up` and `2` means `down`), a string of
  octets, a counter that only grows and wraps (`Counter32`, `Counter64`), a gauge that goes up and down, a time in
  hundredths of a second (`TimeTicks`), an IP address, or an OID. Fathom renders each the way its MIB says, so an
  enumeration reads as `up`, not `1`.

## Tables

Much of what a device knows is a table. In `ifTable`, each **column** is an object (`ifDescr`, `ifOperStatus`,
`ifInOctets`) and each **row** is one interface, picked out by its **index**. The device keeps the table as a list of
instances: `ifDescr.1`, `ifDescr.2`, …, `ifOperStatus.1`, `ifOperStatus.2`, ….

A **walk** reads every instance beneath an OID, in order, until it leaves that branch. Reading a **table** is a walk of
it, shaped back into rows by what the MIB says a row is.

## The operations

| Operation | What it does |
| --- | --- |
| GET | Reads the instances it names, in one request. |
| GETNEXT | Reads the instance after each one it names. A walk is a series of them. |
| GETBULK | Reads many instances after each one it names, in one request (SNMPv2c and v3). A walk uses it when it can, which is how a large table reads quickly. |
| SET | Writes the instances it names, all or none: if one value is refused, none is written. |
| Trap, inform | A notification an agent sends on its own, such as "this link went down". |

## Versions and security

| Version | Who may ask | What protects it |
| --- | --- | --- |
| SNMPv1, SNMPv2c | Anyone who knows the **community** string. A device usually has a read community and a separate write community. | Nothing: the community crosses the network in clear text. |
| SNMPv3 | A named **user**, at one of three security levels: `noAuthNoPriv` (a name only), `authNoPriv` (signed with an authentication passphrase, such as SHA-256), or `authPriv` (signed and encrypted with a privacy passphrase, such as AES). | The user's keys, made from the passphrases and localized to the agent's **engine ID**. |

On the agent, **VACM** decides what each user or community may read, write and be notified of. A community or a
passphrase is a password: Fathom never needs one on a command line, where shell history and the process list keep it,
and redacts it from what it logs. Each path shows where to keep one instead.

## The words Fathom adds

Fathom describes the network you manage as one **configuration**. The same configuration is a YAML file, the cmdlets
that build it, or C# code, and every face reads it the same way: `fathom --config fathom.yaml`,
`Set-FathomContext -Path ./fathom.yaml`, or a .NET host's `Fathom` section.

| Word | In a configuration file | What it is |
| --- | --- | --- |
| configuration | the `Fathom:` section | Everything Fathom knows about the network you manage: where the devices are, how to reach them, and what to poll. |
| target | a row under `Targets:`, with its `Name` and `Address` | Where and how to reach one device: its address, version, community or v3 user, timeout and retries. |
| environment | an entry under `Environments:` | One address space, such as a site or a lab. |
| scope | an entry under `Scopes:` | A named group of targets in an environment, such as a data centre. A path names it: `lab/dc-a`. |
| policy | an entry under `Policies:` | Words for the targets it selects, by name, tag or network, wherever the tree put them. |
| watch | an entry under `Watches:` | What to poll, and how often. While the configuration runs, Fathom polls it and keeps the latest value of each object. |
| sink | an entry under `Sinks:` | Where polled values go: the log, a database, or an analysis that flags what is unusual. |
| the MIB | the `Mibs:` section | The MIB modules to load, beside the standard ones. |
| context | — | The configuration made live. A PowerShell runspace has one (`Set-FathomContext`, `Get-FathomContext`); a `fathom` command makes one from `--config` for its run; a C# program makes one with `FathomContext.From` or `AddFathom()`. |

Words **cascade** down the tree. A `Community` or a `Timeout` said on an environment reaches every scope and target
beneath it, and the nearest one wins:

```mermaid
flowchart LR
    env["environment lab<br/>Community: public<br/>Timeout: 2s"] --> scope["scope dc-a"]
    scope --> t1["target core-1<br/>takes 2s"]
    scope --> t2["target core-2<br/>Timeout: 5s<br/>takes 5s"]
```

To see which word is in force for a target, and which level said it, ask the configuration: `fathom config show
--target core-2`, or `Get-FathomConfiguration -Target core-2`. [The configuration file](../reference/config-file.md) lists
every key.

## One task, three faces

Every task has a C# member, a cmdlet and a `fathom` command, and the command's help names its cmdlet.

| To | C# | PowerShell | CLI |
| --- | --- | --- | --- |
| Read objects | `ReadAsync`, or `GetAsync` on a channel | `Get-SnmpValue` | `fathom get` |
| Read everything beneath an OID | `WalkAsync` | `Invoke-SnmpWalk` | `fathom walk` |
| Read a table as rows | `TableAsync` | `Get-SnmpTable` | `fathom table` |
| Write objects | `SetAsync` | `Set-SnmpValue` | `fathom set` |
| Ask whether a device is up, and an agent | `SnmpProbe.ProbeAsync` | `Test-SnmpTarget` | `fathom probe` |
| Say what the MIB says of an object | `mib.Describe` | `Get-SnmpMibNode` | `fathom describe` |
| Turn a name into an OID, and back | `mib.Reference`, `mib.Resolve` | `Resolve-SnmpName` | `fathom resolve` |
| Load a vendor's MIB | `Mibs:` in the configuration | `Import-SnmpMib` | `fathom mib import` |
| Say what each device is | `IdentifyAsync` | `Get-SnmpIdentity` | `fathom identify` |
| Find who is on each port, and the cables between devices | `NeighborsAsync`, `LinksAsync` | `Get-SnmpNeighbor`, `Get-SnmpLink` | `fathom neighbors`, `fathom links` |
| Find who a router routes with: OSPF, BGP, IS-IS | `RoutingNeighborsAsync` | `Get-SnmpRoutingNeighbor` | `fathom routing` |
| Poll on an interval | `Observe`, and the configuration's plane | `Watch-SnmpValue` | `fathom watch` |
| Write a Zabbix or Prometheus template | `ZabbixTemplateExporter`, `PrometheusTemplateExporter` | `Export-SnmpTemplate` | `fathom export` |
| Record a device, and read a recording | `SnapshotAsync` | `Export-SnmpSnapshot`, `Import-SnmpSnapshot` | `fathom snapshot`, `fathom serve` |
| Send a trap or an inform | `sender.Trap`, `sender.Inform` | `Send-SnmpTrap` | `fathom trap` |
| Receive traps and informs | `UdpSnmpNotificationReceiver` | `Receive-SnmpTrap` | |
| Read the configuration in force, and where each word came from | `GetEffectiveConfiguration` | `Get-FathomConfiguration` | `fathom config show` |

## Next steps

- [Coming from Net-SNMP](coming-from-net-snmp.md), if you know `snmpget` and `snmpwalk`.
- [The lab](lab.md), to try what you read.
- Pick your path: [C#](csharp.md), [PowerShell](powershell.md), or [the CLI](cli.md).
