# Diagnostics

Every event the SDK logs, by id. The tables below are rendered from the `[LoggerMessage]` attributes of every assembly
that declares one, and `DesignConformanceTests.The_diagnostics_page_shows_the_catalogue_block_by_block` diffs them
against this page, so they cannot rot; `docs/EVENT-IDS.md` is the same catalogue as one table. Categories are
`Fathom.{Kind}.{path}` (`SnmpLogKind`: `Reads`, `Polls`, `Wire`, `Rules`; the path is the node's place in the tree), so
a level set on a node in the configuration (`Logging: { Level: Debug }`) is a filter rule on exactly its categories.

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
| **14xx** | analysis (`Fathom.Analysis`) | a series jumped: the `spikes` sink scored a sample as a spike |
| **15xx** | notifications: traps and informs, in and out | a trap never arrived, an inform was never acknowledged |
| **16xx** | the listener and its sockets | you are serving, and a caller is unhappy; an address came or went |
| **17xx** | the directory (`Fathom.Ldap`) | the estate read from LDAP is smaller than expected, an entry was left out, a refresh failed |
| **20xx** | MIB import | names do not resolve, a module was skipped |

## Every event

A level of `None` is the configuration's: the method takes its level from whatever asked for the event, so a rule
(1010), an `Audit` policy (1015), the `log` sink (1023) and the `spikes` sink (1400) each log at the level they name.

### 10xx: reads and polls

<!-- event-ids: 10xx -->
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
| Fathom.Core | 1030 | Warning | `SnmpLog.RuleFailed` | `rule '{Message}' could not be judged against {Target} {ObjectName}; the other rules continue, and this one is still asked of every sample, its later failures unsaid` |
| Fathom.Core | 1031 | Error | `SnmpLog.ReaderFailed` | `the plane's {Reader} stopped on a failure; the plane and its other readers continue` |
| Fathom.Core | 1032 | Warning | `SnmpLog.ReaderFellBehind` | `a reader of the plane fell behind: its buffer of {Buffer} sample(s) is full, so its oldest samples give way to the newest; the polls do not wait` |
| Fathom.Core | 1033 | Information | `SnmpLog.ReaderCaughtUp` | `a reader of the plane caught up, having dropped {Dropped} sample(s) while it was behind` |

### 11xx: the wire, v3 and USM

<!-- event-ids: 11xx -->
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
| Fathom.Wire | 1109 | Error | `UsmLog.UsmCredentialUnreadable` | `USM credential for user '{UserName}' could not be read and was skipped: {Reason}` |
| Fathom.Core | 1110 | Warning | `V3Log.V3ClockWentBackwards` | `USM engine at {EndPoint} reports boots {Boots}, time {Time}, behind the boots {KnownBoots}, time {KnownTime} already seen: it restarted without keeping snmpEngineBoots, or the Report is a replay; discovering it again` |

### 13xx: the exchange (the socket)

<!-- event-ids: 13xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 1300 | Warning | `ExchangeLog.NoAnswer` | `'{Target}' did not answer within {Timeout:0.##}s (request-id {RequestId})` |
| Fathom.Core | 1301 | Debug | `ExchangeLog.ReplyUnmatched` | `A reply with request-id {RequestId} from {Source} matched no request in flight and was dropped` |
| Fathom.Core | 1302 | Warning | `ExchangeLog.ReplyFromWrongSource` | `A reply with request-id {RequestId} came from {Source}, not from {Expected}, and was dropped` |
| Fathom.Core | 1303 | Debug | `ExchangeLog.DatagramUndecodable` | `A datagram of {Bytes} byte(s) from {Source} could not be read as an SNMP message and was dropped` |
| Fathom.Core | 1304 | Warning | `ExchangeLog.ReceiveFailed` | `Receiving on {Socket} failed; the socket stays open` |
| Fathom.Core | 1305 | Debug | `ExchangeLog.Retransmitting` | `'{Target}' did not answer; retransmitting ({Attempt} of {Retries})` |
| Fathom.Core | 1306 | Debug | `ExchangeLog.Opened` | `opened a channel to '{Name}'` |

### 14xx: analysis

`Fathom.Analysis`'s `spikes` sink logs under its own name, `Fathom.Rules.{sink}`, at the level its
`Settings: { Level: … }` names, `Warning` when it names none.

<!-- event-ids: 14xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Analysis | 1400 | None | `SnmpSpikeSink.Spike` | `spike: {Series} = {Value} {Unit} (score {Score:0.##}, p = {PValue:0.####}) at {At}` |

### 15xx: notifications

<!-- event-ids: 15xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 1501 | Warning | `V3Log.InformUnacknowledged` | `Inform to {EndPoint} was never acknowledged after {Attempts} attempt(s); the manager may not have it` |
| Fathom.Core | 1502 | Warning | `NotificationLog.NotificationUndecodable` | `A datagram from {Source} could not be decoded as a notification and was dropped: {Reason}` |
| Fathom.Core | 1503 | Debug | `NotificationLog.InformAcknowledged` | `An inform from {Source} (request-id {RequestId}) was acknowledged` |
| Fathom.Core | 1504 | Warning | `NotificationLog.InformNotAcknowledged` | `An inform from {Source} could not be acknowledged; the sender will send it again` |
| Fathom.Core | 1505 | Warning | `NotificationLog.NotificationDropped` | `A notification {TrapOid} from {Source} was dropped: the buffer was full under {Policy}` |
| Fathom.Core | 1506 | Warning | `NotificationLog.NotificationRefused` | `An SNMPv3 message from {Source} was refused by USM and not delivered: {Reason}` |

### 16xx: the listener and its sockets

<!-- event-ids: 16xx -->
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

`Fathom.Ldap` logs from its own block, under the category `Fathom.Directory`.

<!-- event-ids: 17xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Ldap | 1700 | Information | `LdapLog.Read` | `{BaseDn}: {Devices} device(s), {Levels} level(s), {Users} user(s); {Skipped} entry(ies) left out` |
| Fathom.Ldap | 1701 | Warning | `LdapLog.NoAddress` | `{Dn} carries none of {Attributes}, so it is no device; it is left out` |
| Fathom.Ldap | 1702 | Error | `LdapLog.RefreshFailed` | `{BaseDn} could not be read again; the estate stands as it was` |
| Fathom.Ldap | 1703 | Warning | `LdapLog.Unnameable` | `{Dn}: '{Name}' cannot be a level's name because it contains ':', which separates configuration keys; the entry and everything under it is left out` |

### 20xx: MIB import

<!-- event-ids: 20xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Core | 2000 | Debug | `MibLog.ModulesImported` | `Imported {ModuleCount} MIB module(s): {NodeCount} object(s) resolved` |
| Fathom.Core | 2001 | Warning | `MibLog.DefinitionUnresolved` | `MIB object '{Name}' from module {Module} could not be resolved to an OID (unresolved anchor '{Anchor}')` |
| Fathom.Core | 2002 | Information | `MibLog.DirectoryLoading` | `Loading MIB modules from directory {Directory}` |
| Fathom.Core | 2003 | Warning | `MibLog.ModuleParseFailed` | `MIB module {Module} could not be parsed and was skipped; every other module still resolves` |
| Fathom.Core | 2004 | Warning | `MibLog.ModuleFileUnreadable` | `MIB file {File} could not be read and was skipped` |
| Fathom.Core | 2010 | Information | `MibAssemblyLog.Loaded` | `MIB assembly {Assembly} loaded from the {Scope} cache: {Modules}` |
| Fathom.Core | 2011 | Information | `MibAssemblyLog.Stale` | `MIB assembly for {Source} in the {Scope} cache is stale and is not loaded: {Reason}` |
| Fathom.Core | 2012 | Warning | `MibAssemblyLog.Refused` | `MIB assembly at {Path} was refused and is not loaded: {Reason}` |
| Fathom.Core | 2013 | Information | `MibAssemblyLog.Compiled` | `{Source} compiled into the {Scope} cache: {Modules}` |
| Fathom.Core | 2014 | Warning | `MibAssemblyLog.CompileFailed` | `{Source} did not compile and stays names only: {Reason}` |
| Fathom.Core | 2015 | Information | `MibAssemblyLog.Superseded` | `MIB module {Module} from {Assembly} replaces the one {Replaced} provided` |
| Fathom.Core | 2016 | Information | `MibAssemblyLog.Recomposed` | `MIB types composed again (generation {Generation}): {Modules} module(s)` |
| Fathom.Core | 2017 | Error | `MibAssemblyLog.RecomposeFailed` | `MIB types could not be composed again; the set that worked stays in place` |

## Failures that are logged and thrown

These reach the caller as exceptions too; [Errors](errors.md) says what each type means. Every warning and error the
SDK logs is on this list or one of the two after it, and
`DesignConformanceTests.Every_warning_and_error_is_filed_on_the_diagnostics_page` fails on one that is not.

<!-- failures: logged and thrown -->
- **1002** a read through a node failed, after however many samples it had yielded: the exception that ended it reaches the caller unchanged.
- **1102** the agent answered with an error-status: `SnmpErrorException` carries the status and its index.
- **1106** a v3 exchange failed USM: the reply did not authenticate, fell outside the time window, or came back unencrypted to an authPriv request, or the engine refused the user; `SnmpAuthenticationException` says which.
- **1300** a target did not answer within its timeout: said for each attempt, and once the retransmits are spent the caller gets `SnmpUnreachableException`. In a poll, that is a failed tick (1006).

## Failures that are logged, not thrown

<!-- failures: logged, not thrown -->
- **1006** a poll tick failed: the cadence continues and the objects are asked again next tick; `SnmpPollStatus.Failures` counts it.
- **1009** the configuration changed but the tree could not follow it: the tree is as it was.
- **1012** a service could not be resolved: its last known endpoints stand.
- **1014** the MIB corpus changed but could not be imported again: the corpus is as it was.
- **1021** a device could not be identified: it is composed as declared.
- **1024** a sink stopped on a failure: the plane continues without it.
- **1026** a changed configuration named a sink kind nobody registered, or a `Where` that does not parse: the sinks fed before stay as they were.
- **1027** the followed configuration changed to one that does not validate: the last good configuration stays live, and **1028** says when it validates again and the change is taken.
- **1030** a rule could not be judged against a sample (its `When` threw): the other rules continue, and it is still asked of every sample, its later failures unsaid.
- **1031** the plane's rules or its policies stopped on a failure: the plane and its other readers continue.
- **1109** a USM user's credential could not be read, from a file or the keyring: that user is skipped, so their requests are refused as an unknown user, and every other user still works.
- **1301**, **1302**, **1303** a reply that matched no request, came from the wrong source, or could not be read: dropped, and the request that was waiting times out on its own.
- **1304** receiving on a socket failed: the socket stays open and goes on receiving.
- **1501** an inform was never acknowledged: `SendAsync` returns `false`.
- **1502**, **1600** a datagram that could not be decoded: dropped; the loop lives on.
- **1601** the agent failed handling a request: that request goes unanswered, and the listener goes on serving the rest.
- **1612** an address could not be bound: left out; the other addresses still serve.
- **1702** the directory could not be read again: the estate stands as it was. A first read that fails throws instead.
- **2017** the MIB types could not be composed again: the set that worked stays in place.

## The ones that mean "something is quietly degraded"

<!-- failures: quietly degraded -->
- **1029** a neighbour-discovery seed names no target in its environment: it explores nothing, and the event lists the
  targets the environment holds.
- **1032** a reader of the plane fell behind: it is losing its oldest samples, never a poll; **1033** says how many once
  it has caught up, and `fathom.plane.dropped` counts them all.
- **1110** a v3 engine's clock went backwards: it restarted without keeping `snmpEngineBoots`, or the Report is a replay.
  The engine is discovered again, once per exchange.
- **1302** replies from the wrong source: two agents on one host, or a spoofed reply.
- **1305** retransmits: a target that answers, late.
- **1504** an inform could not be acknowledged: the sender will send it again.
- **1505** a notification was dropped: the receiver's buffer was full under its policy, and `DroppedCount` counts each
  one.
- **1506**, **1603** a v3 notification or request went no further than USM. The reason is the usmStats counter it
  raised or the security level it fell short of: a wrong passphrase, a skewed clock or a scan, which nothing else
  shows unless you poll usmStats. The notification is not delivered; the request reaches no agent.
- **1602** an agent has USM users but no engine identity, so it serves v1 and v2c only; the event names the key to
  set to serve v3.
- **1611** the host's addresses changed: a listener followed it.
- **1701**, **1703** a directory entry was left out: it has no address, or a `:` in its name or a level's above it. The
  estate is smaller than the directory, and **1700** counts what was left out.
- **2001** a MIB object whose anchor no module defines is left out: every other name still resolves, but that one
  will not.
- **2003**, **2004** a MIB module skipped: every other module still resolves, but a name from that one will not.
- **2012** a MIB assembly is not loaded, unless it is compiled again (**2013**): its signature does not verify under a
  key trusted here, or its DLL does not hash to what its manifest signed.
- **2014** a MIB did not compile: it stays names only, and nothing is typed from it.

## Metrics and traces beside the log

The same layers export the meter `Fathom.Core` (`fathom.poll.ticks`, `fathom.poll.failed`, `fathom.poll.duration`,
`fathom.exchange.retransmits`, `fathom.reads`, `fathom.plane.dropped`, and the gauges `fathom.targets`, `fathom.exchange.pending`,
`fathom.plane.readers`, `fathom.host.udp.undelivered`) and the activity source `Fathom.Core` (a `snmp.poll` span per
tick with a `snmp.exchange` client span per datagram). In process, `FathomContext.Status` is the same state folded up
the tree. See [Scale an environment](../how-to/scale-an-environment.md).

## Next

- [Errors](errors.md): what is thrown.
- [Troubleshoot](../how-to/troubleshoot.md).
