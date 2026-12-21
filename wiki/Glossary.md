One word per idea, and the word is the type's: learn a word here and you will find it in IntelliSense. The SNMP half
of each word comes from the RFCs, the .NET half from the framework. The docs teach each in context; this is the quick
lookup.

## The environment

| Word | Type | Meaning |
| --- | --- | --- |
| **context** | `FathomContext` | the root: a configuration realised as a running host, holding the environments, the plane, the channels, the MIB and the status. A PowerShell runspace has one (`Set-FathomContext`) |
| **configuration** | `FathomConfiguration` | the one options graph everything lines up with: the fluent verbs, the cmdlets, `fathom.yaml` and `appsettings.json` all write it |
| **environment** | `FathomEnvironment` | one address space: its scopes, its targets, and the words they inherit |
| **scope** | `IFathomScope` | a named group of targets and the words every target beneath inherits; named by path (`lab/dc-a`) |
| **target node** | `IFathomTargetNode` | one device in the tree: its target, its variable branches, its circuit breaker |
| **target** | `SnmpTarget` | where and how to reach one device: address, version, community or user, timeout, retries |
| **variable branch** | `ISnmpVariableScope` | what a target pulls beneath one OID prefix (`system`, `ifTable`), and how often |
| **policy** | `Policies:` | a rule that selects targets by name, tag, network or what they implement, wherever the tree put them, and says what must hold |
| **discovery** | `Discover:` | where a scope's targets come from when it does not list them: a service, a host name, a network sweep |

## The wire

| Word | Type | Meaning |
| --- | --- | --- |
| **channel** | `ISnmpChannel` | a client bound to one target: `GetAsync`, `WalkAsync`, `SetAsync`, `ReadAsync` |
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
| **monitor** | `FathomMonitor` | what `Observe(plan)` returns: a live stream with `Current`, `Status` and `Windows` |
| **plane** | `FathomDataPlane` | the one shared observation of everything the configuration's `Variables:` pull; a watch subscribes to it |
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

The docs explain how these fit: [The model](https://schroeder247.github.io/fathom/articles/concepts/model.html), [Components](https://schroeder247.github.io/fathom/articles/concepts/components.html) and
[Where a fact is said](https://schroeder247.github.io/fathom/articles/concepts/where-a-fact-is-said.html).

## See also

[[FAQ]] · [[Architecture]] · [[Coming from Net-SNMP]]
