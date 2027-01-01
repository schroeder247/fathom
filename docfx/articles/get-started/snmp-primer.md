# SNMP in five minutes

Everything Fathom does is an SNMP conversation, and the rest of these docs use SNMP's words without stopping to explain
them. This page is those words, for a reader who has never used the protocol. If you already run `snmpwalk` in your
sleep, skip to [Install](install.md).

## Two sides

SNMP (the Simple Network Management Protocol) is how a program asks a network device about itself. The device runs an
**agent**: a small server, almost always on **UDP port 161**, that answers questions about the switch, router, printer
or server it lives on. The program asking is the **manager**. Fathom is a manager first (it reads and writes devices), and it is an agent too, which is how these docs run every
example with no hardware: Fathom serves a pretend device on your own machine and then reads it.

```mermaid
flowchart LR
    M["Manager (Fathom)"] -->|"GET · GETBULK · SET (UDP 161)"| A["Agent (switch / router)"]
    A -->|"Response PDU"| M
    A -->|"Trap · Inform (UDP 162)"| R["Notification receiver (Fathom)"]
```

## What a device holds: objects, named by OID

An agent exposes **objects**: the device's name, its uptime, the bytes each port has received. Every object has an
**OID** (object identifier), a path of numbers through one worldwide tree:

```text
1.3.6.1.2.1.1.5.0        sysName.0        the device's name
1.3.6.1.2.1.1.3.0        sysUpTime.0      how long it has been up
1.3.6.1.2.1.2.2.1.10.3   ifInOctets.3     bytes received on interface 3
```

Nobody remembers the numbers. A **MIB** (management information base) is the schema that names them: a text file, written
by a standards body or a vendor, that says `1.3.6.1.2.1.1.5` is called `sysName`, holds a string, and can be written.
Fathom ships the standard MIBs, so you write `sysName` and it sends the numbers. A device from a vendor with its own
MIB needs that vendor's file before its names resolve; [Your MIBs](../tutorial/03-your-mibs.md) is that step.

## Scalars and tables

An object comes in one of two shapes.

- A **scalar** exists once per device. Its one **instance** is the object's OID with `.0` on the end: `sysName.0`
  (and `sysUpTime.0` carries the MIB name `sysUpTimeInstance`). In Fathom you may write `sysName` and the `.0` is
  understood.
- A **table** has a row per thing: `ifTable` has a row per network interface. Each **column** (`ifDescr`, `ifInOctets`)
  is an object, and a row's **index** goes on the end of the OID: `ifInOctets.3` is the bytes-received column for the
  interface whose index is 3.

```mermaid
flowchart TD
    MIB2["1.3.6.1.2.1 (mib-2)"] --> SYS["1 (system)"]
    MIB2 --> IF["2 (interfaces)"]
    SYS --> SYSN["5 (sysName)"]
    SYSN --> SCALAR[".0 — scalar instance"]
    IF --> IFT["2.1 (ifTable / ifEntry)"]
    IFT --> INOCT["10 (ifInOctets)"]
    INOCT --> CELL[".3 — row index 3"]
```

## The operations

| Operation | What it asks | In Fathom |
| --- | --- | --- |
| GET | the value of these exact instances | `GetVariablesAsync`, `Get-SnmpValue`, `fathom get` |
| GETNEXT | whatever instance comes after this OID in the tree | how a walk moves on SNMPv1 |
| GETBULK | up to *N* successors per repeating binding (`MaxRepetitions` / `--page-size`) | how a walk and a table read move on v2c and v3 |
| SET | change this instance to this value | `SetAsync`, `Set-SnmpValue`, `fathom set` |

A **walk** reads everything beneath a point in the tree by asking "what comes next?" until the answers leave it;
reading a **table** is a walk shaped into rows. One request and its reply travel as a **PDU** (protocol data unit),
and each (OID, value) pair inside is a **varbind** (variable binding). A request can carry many varbinds, which is
why reading ten objects from a device is one round trip, not ten.

## Values have types

A value is not just text. The MIB says each object's type, from a small set called the **SMI** (structure of
management information): an integer, a string of bytes, an OID, an IP address, a **Counter** (a number that only goes
up and wraps round, such as bytes received), a **Gauge** (a number that goes up and down, such as a temperature), and
**TimeTicks** (hundredths of a second). The types matter: the difference of two counter readings over time is a rate,
and the MIB can say that the integer `2` on `ifAdminStatus` means `down`.

## Three versions, two kinds of credential

| Version | Credential | Protection |
| --- | --- | --- |
| **v1**, **v2c** | a **community**: a shared word sent with every request, such as `public` | none: the community and the data cross the network in clear text |
| **v3** | a **user** (**USM**) or mutual TLS/DTLS certificates (**TSM**) | USM allows three levels, from no protection to authentication with privacy. TSM uses transport security |

Use v3 anywhere the network is not yours alone. v2c is still what most devices speak out of the box, and what the lab
examples use. Under v3 each side also has an **engine ID**, a name for that SNMP entity which the keys are tied to;
Fathom discovers a device's engine ID for you.

## When the device speaks first

Polling is the manager asking. A device can also tell the manager something unprompted, to **UDP port 162**:

- a **trap** is sent once and never acknowledged, so it can be lost;
- an **inform** is a trap the manager must acknowledge, and the device resends it until it does.

Both are **notifications**. See [Send and receive traps and informs](../how-to/traps-and-informs.md).

## Where Fathom's words begin

SNMP ends at one device. Fathom's own vocabulary starts where you have many:

| Fathom's word | Meaning |
| --- | --- |
| **target** | one device and how to reach it: address, version, community or user |
| **scope**, **environment** | a named group of targets, and the settings they share |
| **variable branch** (`Variables:`) | what to pull from the targets beneath a level, and how often |
| **monitor** / `Watches:` | a live observation of polled samples — with filters, rules, and sinks |
| **Fathom host** (`FathomHost`) | the running root that holds all of the above, built from one config |

Every other word is in the [glossary](../reference/glossary.md).

## Next steps

- [Install](install.md), then a quickstart for [C#](quickstart.md), [PowerShell](quickstart-powershell.md) or
  [the CLI](quickstart-cli.md).
- [Coming from Net-SNMP](../how-to/coming-from-net-snmp.md), if `snmpget` is already in your hands.
- [Security](../concepts/security.md), for communities, USM, TSM and access control in depth.
- [SNMP on the wire](../concepts/wire-and-protocol.md), for ASN.1 BER framing, SMIv2 types, and v3 discovery flows.
