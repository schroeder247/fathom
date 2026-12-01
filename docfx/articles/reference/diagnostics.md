# Diagnostics

Every event the SDK logs, by id. The table is generated from the `[LoggerMessage]` attributes in `Fathom.Core` and
`Fathom.Wire` and locked by `DesignConformanceTests.The_event_id_catalogue_is_generated_from_the_attributes`, so
it cannot rot; the copy that test diffs against is `docs/EVENT-IDS.md`. Categories are `Fathom.{Kind}.{path}`
(`SnmpLogKind`: `Reads`, `Polls`, `Wire`, `Rules`; the path is the node's place in the tree), so a level set on a
node in the configuration (`Logging: { Level: Debug }`) is a filter rule on exactly its categories.

A record that reports a target carries it as structured state (`[LogProperties]`), and the target's community
and USM passphrases are classified `[Secret]`. `AddSnmp` registers an erasing redactor for that classification
but does not enable redaction: a library does not reconfigure its host's logging, so an application host calls
`builder.Logging.EnableRedaction()` itself. A `FathomContext` *is* the host — the PowerShell module and the CLI
run on one — so it enables redaction, and the shell's streams and the CLI's stderr only ever see the value erased.

## The ranges

| Range | Layer | Read these when |
| --- | --- | --- |
| **10xx** | reads and polls: what a node was asked and what its poll did; policies, identification and sinks | a value is missing, a tick failed, the tree reconciled, a name resolved, the corpus reloaded, a policy was armed or released, a sink stopped |
| **11xx** | the wire: one logical operation, and v3/USM | an operation was retried or refused, a report came back, a credential could not be read |
| **13xx** | the exchange: the socket and the correlation table | nothing comes back, or the wrong thing does; a retransmit; a channel opened |
| **15xx** | notifications: traps and informs, in and out | a trap never arrived, an inform was never acknowledged |
| **16xx** | the listener and its sockets | you are serving, and a caller is unhappy; an address came or went |
| **17xx** | the directory (`Fathom.Ldap`) | the estate read from LDAP is smaller than expected, an entry was left out, a refresh failed |
| **20xx** | MIB import | names do not resolve, a module was skipped |

## Every event

### 10xx: reads and polls

| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 1000 | Debug | `SnmpLog.ReadStarting` | `{Node}: {Verb} {What}` |
| Fathom.Core | 1001 | Debug | `SnmpLog.ReadCompleted` | `{Node}: {Verb} yielded {Samples} sample(s) in {Elapsed:0.#}ms` |
| Fathom.Core | 1002 | Warning | `SnmpLog.ReadFailed` | `{Node}: {Verb} {What} failed after {Samples} sample(s)` |
| Fathom.Core | 1003 | Debug | `SnmpLog.ReadCancelled` | `{Node}: {Verb} cancelled after {Samples} sample(s)` |
| Fathom.Core | 1004 | Trace | `SnmpLog.Sample` | `{Node}: {ObjectName} = {Value}` |
| Fathom.Core | 1005 | Information | `SnmpLog.Observing` | `{Node}: observing {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s` |
| Fathom.Core | 1006 | Warning | `SnmpLog.PollFailed` | `{Node}: tick {Tick} failed; the cadence continues and the objects are asked again next tick` |
| Fathom.Core | 1007 | Information | `SnmpLog.Polling` | `{Node}: polling {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s` |
| Fathom.Core | 1008 | Information | `SnmpLog.Reconciled` | `{Node}: the configuration changed; {Targets} target(s), polls: {Added} started, {Removed} stopped, {Kept} kept` |
| Fathom.Core | 1009 | Error | `SnmpLog.ReconcileFailed` | `{Node}: the configuration changed but the tree could not follow it; the tree is as it was` |
| Fathom.Core | 1010 | None | `SnmpLog.Rule` | `{Message}: {Environment}/{Scope}/{Target} {ObjectName} = {Value} at {At:O}` |
| Fathom.Core | 1011 | Information | `SnmpLog.Discovered` | `'{Service}' resolved to {Endpoints} endpoint(s)` |
| Fathom.Core | 1012 | Warning | `SnmpLog.DiscoveryFailed` | `'{Service}' could not be resolved; its last known endpoints stand` |
| Fathom.Core | 1013 | Information | `SnmpLog.CorpusReloaded` | `the MIB corpus was imported again (generation {Generation}): {Nodes} node(s); the tree composes over the new names` |
| Fathom.Core | 1014 | Error | `SnmpLog.CorpusReloadFailed` | `the MIB corpus changed but could not be imported again; the corpus is as it was` |
| Fathom.Core | 1015 | None | `SnmpLog.PolicyMatched` | `policy '{Policy}' matched {Target}: {Message}` |
| Fathom.Core | 1016 | Information | `SnmpLog.PolicyDenied` | `policy '{Policy}' denies {Target}; it is not composed` |
| Fathom.Core | 1017 | Information | `SnmpLog.PolicyActivated` | `policy '{Policy}' is in force at {Target}: {ObjectName} = {Value}` |
| Fathom.Core | 1018 | Information | `SnmpLog.PolicyReleased` | `policy '{Policy}' is released at {Target}: {ObjectName} = {Value}` |
| Fathom.Core | 1019 | Information | `SnmpLog.PolicyExpired` | `policy '{Policy}' is released at {Target}: its hold of {Holds} has passed` |
| Fathom.Core | 1020 | Information | `SnmpLog.Identified` | `{Target} is {Model}{Vendor} and implements {Modules}` |
| Fathom.Core | 1021 | Warning | `SnmpLog.IdentifyFailed` | `{Target} could not be identified; it is composed as declared` |
| Fathom.Core | 1022 | Information | `SnmpLog.Explored` | `{Service} reaches {Count} neighbour(s) of {Seed}: {Addresses}` |
| Fathom.Core | 1023 | None | `SnmpLog.Sample` | `{Environment}/{Scope}/{Target}: {ObjectName} = {Value} at {At}` |
| Fathom.Core | 1024 | Error | `SnmpLog.SinkFailed` | `sink '{Sink}' ({Kind}) stopped on a failure; the plane continues without it` |
| Fathom.Core | 1025 | Information | `SnmpLog.SinkStarted` | `sink '{Sink}' ({Kind}) is fed{Where}` |
| Fathom.Core | 1026 | Error | `SnmpLog.SinksRefused` | `the changed configuration's sinks were refused; the sinks fed before stay as they were` |
| Fathom.Core | 1027 | Warning | `SnmpLog.ConfigurationChangeRefused` | `the followed configuration's change was not taken; the last good configuration stays live: {Reason}` |
| Fathom.Core | 1028 | Information | `SnmpLog.ConfigurationChangeTaken` | `the followed configuration validates again; its change is taken` |
| Fathom.Core | 1029 | Warning | `SnmpLog.SeedUnknown` | `'{Service}' names no target in {Environment}, so it explores nothing; the environment holds {Targets}` |
| Fathom.Core | 1032 | Warning | `SnmpLog.ReaderFellBehind` | `a reader of the plane fell behind: its buffer of {Buffer} sample(s) is full, so its oldest samples give way to the newest; the polls do not wait` |
| Fathom.Core | 1033 | Information | `SnmpLog.ReaderCaughtUp` | `a reader of the plane caught up, having dropped {Dropped} sample(s) while it was behind` |

### 11xx: the wire, v3 and USM

| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 1100 | Debug | `V3Log.OperationStarted` | `{Operation} to {EndPoint}: {Count} varbind(s), request-id {RequestId}` |
| Fathom.Core | 1101 | Debug | `V3Log.OperationCompleted` | `{Operation} from {EndPoint} completed: {Count} varbind(s), request-id {RequestId}` |
| Fathom.Core | 1102 | Warning | `V3Log.OperationError` | `{Operation} to {EndPoint} returned error-status {ErrorStatus} at index {ErrorIndex} (request-id {RequestId})` |
| Fathom.Core | 1103 | Debug | `V3Log.Retransmitting` | `{Operation} to {EndPoint} timed out; retransmitting ({Attempt} of {Retries}), message-id {MessageId}` |
| Fathom.Core | 1104 | Debug | `V3Log.V3Discovered` | `USM engine discovered at {EndPoint}: engineId {EngineId}, boots {Boots}, time {Time}` |
| Fathom.Core | 1105 | Debug | `V3Log.V3TimeResync` | `USM time-sync (Report) with {EndPoint}; rediscovering engine boots/time` |
| Fathom.Core | 1106 | Warning | `V3Log.V3AuthFailed` | `USM authentication failed for reply from {EndPoint}` |
| Fathom.Core | 1107 | Information | `V3Log.OperationSplit` | `{Operation} to {EndPoint} answered tooBig for {Count} varbind(s) (max-repetitions {MaxRepetitions}); asking again for less` |
| Fathom.Core | 1108 | Trace | `V3Log.VarbindReceived` | `{EndPoint}: {Oid} = {Value}` |
| Fathom.Core | 1110 | Warning | `V3Log.V3ClockWentBackwards` | `USM engine at {EndPoint} reports boots {Boots}, time {Time}, behind the boots {KnownBoots}, time {KnownTime} already seen: it restarted without keeping snmpEngineBoots, or the Report is a replay; discovering it again` |
| Fathom.Wire | 1109 | Error | `UsmLog.UsmCredentialUnreadable` | `USM credential for user '{UserName}' could not be read and was skipped: {Reason}` |

### 13xx: the exchange (the socket)

| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 1300 | Warning | `ExchangeLog.NoAnswer` | `'{Target}' did not answer within {Timeout:0.##}s (request-id {RequestId})` |
| Fathom.Core | 1301 | Debug | `ExchangeLog.ReplyUnmatched` | `A reply with request-id {RequestId} from {Source} matched no request in flight and was dropped` |
| Fathom.Core | 1302 | Warning | `ExchangeLog.ReplyFromWrongSource` | `A reply with request-id {RequestId} came from {Source}, not from {Expected}, and was dropped` |
| Fathom.Core | 1303 | Debug | `ExchangeLog.DatagramUndecodable` | `A datagram of {Bytes} byte(s) from {Source} could not be read as an SNMP message and was dropped` |
| Fathom.Core | 1304 | Warning | `ExchangeLog.ReceiveFailed` | `Receiving on {Socket} failed; the socket stays open` |
| Fathom.Core | 1305 | Debug | `ExchangeLog.Retransmitting` | `'{Target}' did not answer; retransmitting ({Attempt} of {Retries})` |
| Fathom.Core | 1306 | Debug | `ExchangeLog.Opened` | `opened a channel to '{Name}'` |

### 15xx: notifications

| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 1501 | Warning | `V3Log.InformUnacknowledged` | `Inform to {EndPoint} was never acknowledged after {Attempts} attempt(s); the manager may not have it` |
| Fathom.Core | 1502 | Warning | `NotificationLog.NotificationUndecodable` | `A datagram from {Source} could not be decoded as a notification and was dropped: {Reason}` |
| Fathom.Core | 1503 | Debug | `NotificationLog.InformAcknowledged` | `An inform from {Source} (request-id {RequestId}) was acknowledged` |
| Fathom.Core | 1504 | Warning | `NotificationLog.InformNotAcknowledged` | `An inform from {Source} could not be acknowledged; the sender will send it again` |
| Fathom.Core | 1505 | Warning | `NotificationLog.NotificationDropped` | `A notification {TrapOid} from {Source} was dropped: the buffer was full under {Policy}` |
| Fathom.Core | 1506 | Warning | `NotificationLog.NotificationRefused` | `An SNMPv3 message from {Source} was refused by USM and not delivered: {Reason}` |

### 16xx: the listener and its sockets

| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 1600 | Warning | `ListenerLog.RequestUndecodable` | `A datagram from {Source} could not be decoded as a request and was dropped: {Reason}` |
| Fathom.Core | 1601 | Error | `ListenerLog.RequestFailed` | `The agent failed handling a request from {Source} and it went unanswered` |
| Fathom.Core | 1602 | Warning | `ListenerLog.NoEngineIdentity` | `Agent '{Agent}' serves v1 and v2c only: there are USM users, but no engine identity to serve them under. Set Fathom:Agents:{Agent}:EngineId to a stable hex identity, or Fathom:Agents:{Agent}:EngineIdFile to a path where one is minted and kept, to serve v3` |
| Fathom.Core | 1603 | Warning | `ListenerLog.RequestRefused` | `An SNMPv3 request from {Source} was refused by USM: {Reason}` |
| Fathom.Core | 1610 | Information | `SocketSetLog.Bound` | `listening on {EndPoint}: {Sockets} socket(s), one per address` |
| Fathom.Core | 1611 | Information | `SocketSetLog.AddressesChanged` | `the host's addresses changed; {EndPoint} now has {Added} more socket(s) and {Removed} fewer` |
| Fathom.Core | 1612 | Warning | `SocketSetLog.BindFailed` | `{EndPoint} could not be bound and is left out; the other addresses still serve` |

### 17xx: the directory

`Fathom.Ldap` logs from its own block (category `Fathom.Directory`); these are not in `docs/EVENT-IDS.md`, which covers
`Fathom.Core` and `Fathom.Wire`.

| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Ldap | 1700 | Information | `LdapLog.Read` | `{BaseDn}: {Devices} device(s), {Levels} level(s), {Users} user(s); {Skipped} entry(ies) left out` |
| Fathom.Ldap | 1701 | Warning | `LdapLog.NoAddress` | `{Dn} carries none of {Attributes}, so it is no device; it is left out` |
| Fathom.Ldap | 1702 | Error | `LdapLog.RefreshFailed` | `{BaseDn} could not be read again; the estate stands as it was` |
| Fathom.Ldap | 1703 | Warning | `LdapLog.Unnameable` | `{Dn}: '{Name}' cannot be a level's name because it contains ':', which separates configuration keys; the entry and everything under it is left out` |

### 20xx: MIB import

| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 2000 | Debug | `MibLog.ModulesImported` | `Imported {ModuleCount} MIB module(s): {NodeCount} object(s) resolved` |
| Fathom.Core | 2001 | Warning | `MibLog.DefinitionUnresolved` | `MIB object '{Name}' from module {Module} could not be resolved to an OID (unresolved anchor '{Anchor}')` |
| Fathom.Core | 2002 | Information | `MibLog.DirectoryLoading` | `Loading MIB modules from directory {Directory}` |
| Fathom.Core | 2003 | Warning | `MibLog.ModuleParseFailed` | `MIB module {Module} could not be parsed and was skipped; every other module still resolves` |
| Fathom.Core | 2004 | Warning | `MibLog.ModuleFileUnreadable` | `MIB file {File} could not be read and was skipped` |

## Failures that are logged, not thrown

- **1006** a poll tick failed: the cadence continues and the objects are asked again next tick; `SnmpPollStatus.Failures` counts it.
- **1009** the configuration changed but the tree could not follow it: the tree is as it was.
- **1012** a service could not be resolved: its last known endpoints stand.
- **1014** the MIB corpus changed but could not be imported again: the corpus is as it was.
- **1021** a device could not be identified: it is composed as declared.
- **1024** a sink stopped on a failure: the plane continues without it.
- **1026** a changed configuration named a sink kind nobody registered, or a `Where` that does not parse: the sinks fed before stay as they were.
- **1301**, **1302**, **1303** a reply that matched no request, came from the wrong source, or could not be read: dropped, and the request that was waiting times out on its own.
- **1501** an inform was never acknowledged: `SendAsync` returns `false`.
- **1502**, **1600** a datagram that could not be decoded: dropped; the loop lives on.
- **1612** an address could not be bound: left out; the other addresses still serve.

## The ones that mean "something is quietly degraded"

- **1302** replies from the wrong source: two agents on one host, or a spoofed reply.
- **1305** retransmits: a target that answers, late.
- **1032** a reader of the plane fell behind: it is losing its oldest samples, never a poll; **1033** says how many once
  it has caught up, and `fathom.plane.dropped` counts them all.
- **1504** an inform could not be acknowledged: the sender will send it again.
- **1611** the host's addresses changed: a listener followed it.
- **2003**, **2004** a MIB module skipped: every other module still resolves, but a name from that one will not.

## Metrics and traces beside the log

The same layers export the meter `Fathom.Core` (`fathom.poll.ticks`, `fathom.poll.failed`, `fathom.poll.duration`,
`fathom.exchange.retransmits`, `fathom.reads`, `fathom.plane.dropped`, and the gauges `fathom.targets`, `fathom.exchange.pending`,
`fathom.plane.readers`, `fathom.host.udp.undelivered`) and the activity source `Fathom.Core` (a `snmp.poll` span per
tick with a `snmp.exchange` client span per datagram). In process, `FathomContext.Status` is the same state folded up
the tree. See [Scale an environment](../how-to/scale-an-environment.md).

## Next

- [Errors](errors.md): what is thrown.
- [Troubleshoot](../how-to/troubleshoot.md).
