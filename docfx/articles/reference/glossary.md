# Glossary

One word per idea, and the word is the type's: learn a word here and you will find it in IntelliSense. The SNMP half
of each word comes from the RFCs, the .NET half from the framework. The docs teach each in context; this is the quick
lookup.

## SNMP's own words

| Word | Meaning |
| --- | --- |
| **SNMP** | the Simple Network Management Protocol: how a program asks a network device about itself |
| **agent** | the server on a device that answers, on UDP or TCP port 161 (TLS/DTLS port 10161) |
| **manager** | the program that asks; Fathom, when it reads and writes |
| **object** | one kind of thing a device exposes, such as `sysName` or `ifInOctets` |
| **instance** | one value of an object: `sysName.0` for a scalar, `ifInOctets.3` for row 3 of a table |
| **scalar** | an object that exists once per device; its instance ends `.0` |
| **MIB** | the schema that names objects and gives their types: a text module from a standards body or a vendor |
| **SMI** | the type system MIBs are written in: Integer32, OCTET STRING, Counter32, Gauge32, TimeTicks and the rest |
| **GET**, **GETNEXT**, **GETBULK**, **SET** | the four operations: read these, read what follows, read the next *N*, write |
| **walk** | reading everything beneath a point in the OID tree |
| **community** | the shared word that is the credential of SNMPv1 and v2c, sent in clear text |
| **USM** | the user-based security model of SNMPv3: a user with optional authentication and privacy (RFC 3414) |
| **TSM** | the transport security model of SNMPv3 (`securityModel = 4`, RFC 5591): delegates authentication and encryption to TLS or DTLS |
| **TLS / DTLS** | SNMPv3 over mutual TLS (TCP 10161/10162) or DTLS 1.2 (UDP 10161/10162, `Fathom.Snmp.Dtls`) with certificate mapping (RFC 6353) |
| **engine ID** | the name of one SNMP entity under v3, which keys are tied to |
| **context engine ID** | the SNMPv3 engine ID that owns a management context (RFC 5343 discovery uses `localEngineID` `0x8000000006`) |
| **conformance** | generated interfaces for RFC 2580 groups and compliances, plus metadata for capability statements and refinements |
| **RowStatus** | the RFC 2579 textual convention controlling creation, activation, suspension, and destruction of conceptual table rows |
| **AgentX** | the agent extensibility protocol (RFC 2741): a **master** SNMP agent dispatches registered subtrees to **subagents** over TCP 705 or a Unix socket |
| **trap**, **inform** | a message a device sends unprompted, to UDP port 162; an inform is acknowledged, a trap is not |

[SNMP in five minutes](../get-started/snmp-primer.md) explains these in order.

## The environment

| Word | Type | Meaning |
| --- | --- | --- |
| **Fathom host** | `FathomHost` | the root: a config realised as a running host, holding the environments, the plane, the channels, the MIB and the status. A PowerShell runspace has one (`Set-FathomConfig`) |
| **config** | `FathomConfig` | the one options graph everything lines up with: the fluent verbs, the cmdlets, `fathom.yaml` and `appsettings.json` all write it |
| **environment** | `FathomEnvironment` | one address space: its scopes, its targets, and the words they inherit |
| **scope** | `IFathomScope` | a named group of targets and the words every target beneath inherits; named by path (`lab/dc-a`) |
| **target node** | `IFathomTargetNode` | one device in the tree: its target, its variable branches, its circuit breaker |
| **target** | `SnmpTarget` | where and how to reach one device: address, version, community or user, timeout, retries |
| **variable branch** | `ISnmpVariableScope` | what a target pulls beneath one OID prefix (`system`, `ifTable`), and how often |
| **policy** | `Policies:` | a rule that selects targets by name, tag, network or what they implement, wherever the tree put them, and says what must hold |
| **resilience** | `Resilience:` | a named Polly pipeline (`Retry`, `Timeout`, `CircuitBreaker`, `RateLimiter`) applied to exchanges |
| **secret store** | `Secrets:` | an external store (Azure Key Vault, HashiCorp Vault, AWS Secrets Manager, OS store) referenced by `secret://name/path` |
| **discovery** | `Discover:` | where a scope's targets come from when it does not list them: a service, a host name, a network sweep, a device's LLDP neighbours or ARP table |
| **sweep**, network scan | `SnmpSweep`, `Discover:` | asking every address of a network, the empty ones too; [what does it](network-requirements.md#what-scans-a-network) |

## The wire

| Word | Type | Meaning |
| --- | --- | --- |
| **channel** | `ISnmpChannel` | a client bound to one target: `GetAsync`, `WalkAsync`, `SetAsync`, `GetVariablesAsync` |
| **exchange** | `ISnmpExchange` | one request, one reply: the shared sockets, and the target's resilience above them |
| **PDU** | `Pdu` | one request or reply, a list of varbinds (RFC 3416) |
| **varbind** | `Varbind` | one (OID, value) pair on the wire |
| **OID** | `Oid` | an object identifier, `1.3.6.1.2.1.1.5.0` |
| **value** | `SnmpValue` | a typed SMI value; compares with numbers, converts with `As<T>()` |
| **circuit** | `IFathomCircuit` | a target's breaker state: closed, open, half-open |

## Names and MIBs

| Word | Type | Meaning |
| --- | --- | --- |
| **the MIB** (`mib`) | `SnmpMib` | the corpus: names, OIDs and types. `SnmpMib.Default` is the embedded standard set |
| **module**, **node** | `MibModule`, `MibNode` | one `DEFINITIONS ::= BEGIN … END`; one named node in it |
| **variable set** | `SnmpVariableSet` | one device's variables, keyed by OID and typed by the MIB: what a read returns and what an agent serves |
| **table**, **row** | `SnmpTable`, `SnmpRow` | a conceptual table shaped from a walk; a row is its index and its columns |

## Watching

| Word | Type | Meaning |
| --- | --- | --- |
| **sample** | `SnmpVariableSample` | one measurement of one object at a moment, stamped with its environment, scope, target and tags |
| **plan** | `FathomPollPlan` | what to poll and how often, as data, refined by every level it passes |
| **monitor** | `FathomMonitor` | what `Watch(plan)` returns: a live stream with `Current`, `Status` and `Windows` |
| **watch** | `Watches:` | a named subscription over the data plane's stream, routing matching samples to sinks and rules |
| **rule** | `Rules:` | a sample predicate on a watch that emits a log event or alert when held past its threshold |
| **sink** | `IFathomSampleSink`, `Sinks:` | a destination that consumes samples from a watch (`log`, `file`, `webhook`, `store`, `spikes`, or custom) |
| **plane** | `FathomDataPlane` | the one shared observation of everything the config's `Variables:` pull; a watch subscribes to it |
| **stream** | `IAsyncEnumerable<T>` | anything that arrives over time; `await foreach` and async LINQ |
| **status** | `FathomPollStatus` | what the polls know about themselves, folded up the tree |

## The other side

| Word | Type | Meaning |
| --- | --- | --- |
| **agent**, **listener** | `ISnmpAgent`, `ISnmpListener` | the server side: an agent answers from a variable set, a listener binds it to a socket |
| **twin** | `SnmpTwin` | a served variable set that follows a real target |
| **notification** | `SnmpNotification` | a trap or an inform, sent or received |
| **sender**, **receiver** | `ISnmpNotificationSender`, `ISnmpNotificationReceiver` | send traps and informs; receive them as a stream |
| **VACM** | `Vacm` | view-based access control: what a group may read, write and be notified of (RFC 3415) |
| **template** | `ISnmpTemplateExporter` | a monitoring definition for Zabbix or Prometheus, exported from a set or a plan |

The docs explain how these fit: [The model](../concepts/model.md), [Components](../concepts/components.md) and
[Where a fact is said](../concepts/where-a-fact-is-said.md).
