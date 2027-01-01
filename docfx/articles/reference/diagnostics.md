# Diagnostics

Every event the SDK logs, by id. The tables below are rendered from the `[LoggerMessage]` attributes of every assembly
that declares one, and `DesignConformanceTests.The_diagnostics_page_shows_the_catalogue_block_by_block` diffs them
against this page, so they cannot rot; `docs/EVENT-IDS.md` is the same catalogue as one table. Categories are
`Fathom.{Kind}.{path}` (`FathomLogKind`: `Reads`, `Polls`, `Wire`, `Rules`; the path is the node's place in the tree), so
a level set on a node in the config (`Logging: { Level: Debug }`) is a filter rule on exactly its categories.

A record that reports a target carries it as structured state (`[LogProperties]`), and the target's community
and USM passphrases are classified `[Secret]`. `AddFathom` registers an erasing redactor for that classification
but does not enable redaction: a library does not reconfigure its host's logging, so an application host calls
`builder.Logging.EnableRedaction()` itself. A `FathomHost` *is* the host — the PowerShell module and the CLI
run on one — so it enables redaction, and the shell's streams and the CLI's stderr only ever see the value erased.

## The ranges

| Range | Layer | Read these when |
| --- | --- | --- |
| **10xx** | reads and polls: what a node was asked and what its poll did; policies, identification and sinks | a value is missing, a tick failed, the tree reconciled, a name resolved, the corpus reloaded, a policy was armed or released, a sink stopped |
| **11xx** | the wire: one logical operation, and v3/USM | an operation was retried or refused, a report came back, a credential could not be read |
| **13xx** | the exchange: the socket and the correlation table | nothing comes back, or the wrong thing does; a retransmit; a channel opened |
| **14xx** | analysis (`Fathom.Snmp.Analysis`) | a series jumped: the `spikes` sink scored a sample as a spike |
| **15xx** | notifications: traps and informs, in and out | a trap never arrived, an inform was never acknowledged |
| **16xx** | the listener and its sockets | you are serving, and a caller is unhappy; an address came or went |
| **18xx** | AgentX (`Fathom.Snmp.AgentX`): the master and the subagents | a subagent's objects are missing or `genErr`, a session closed, a registration was refused, a subagent cannot reach its master |
| **20xx** | MIB import | names do not resolve, a module was skipped |

## Every event

A level of `None` is the config's: the method takes its level from whatever asked for the event, so a rule
(1010, and 1055 when it is over), an `Audit` policy (1015), the `log` sink (1023) and the `spikes` sink (1400) each log at the level they name.

### 10xx: reads and polls

<!-- event-ids: 10xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.Hosting | 1000 | Debug | `FathomLog.ReadStarting` | `{Node}: {Verb} {What}` |
| Fathom.Snmp.Hosting | 1001 | Debug | `FathomLog.ReadCompleted` | `{Node}: {Verb} yielded {Samples} sample(s) in {Elapsed:0.#}ms` |
| Fathom.Snmp.Hosting | 1002 | Warning | `FathomLog.ReadFailed` | `{Node}: {Verb} {What} failed after {Samples} sample(s)` |
| Fathom.Snmp.Hosting | 1003 | Debug | `FathomLog.ReadCancelled` | `{Node}: {Verb} cancelled after {Samples} sample(s)` |
| Fathom.Snmp.Hosting | 1004 | Trace | `FathomLog.Sample` | `{Node}: {ObjectName} = {Value}` |
| Fathom.Snmp.Hosting | 1005 | Information | `FathomLog.Watching` | `{Node}: watching {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s` |
| Fathom.Snmp.Hosting | 1006 | Warning | `FathomLog.PollFailed` | `{Node}: tick {Tick} failed; the cadence continues and the objects are asked again next tick` |
| Fathom.Snmp.Hosting | 1007 | Information | `FathomLog.Polling` | `{Node}: polling {Objects} object(s) every {Interval:0.#}s, offset {Offset:0.#}s` |
| Fathom.Snmp.Hosting | 1008 | Information | `FathomLog.Reconciled` | `{Node}: the config changed; {Targets} target(s), polls: {Added} started, {Removed} stopped, {Kept} kept` |
| Fathom.Snmp.Hosting | 1009 | Error | `FathomLog.ReconcileFailed` | `{Node}: the config changed but the tree could not follow it; the tree is as it was` |
| Fathom.Snmp.Hosting | 1010 | None | `FathomLog.Rule` | `{Message}: {Device} {ObjectName} = {Value} at {At:O}` |
| Fathom.Snmp.Hosting | 1011 | Information | `FathomLog.Discovered` | `'{Service}' resolved to {Endpoints} endpoint(s)` |
| Fathom.Snmp.Hosting | 1012 | Warning | `FathomLog.DiscoveryFailed` | `'{Service}' could not be resolved; its last known endpoints stand` |
| Fathom.Snmp.Hosting | 1013 | Information | `FathomLog.CorpusReloaded` | `the MIB corpus was imported again (generation {Generation}): {Nodes} node(s); the tree composes over the new names` |
| Fathom.Snmp.Hosting | 1014 | Error | `FathomLog.CorpusReloadFailed` | `the MIB corpus changed but could not be imported again; the corpus is as it was` |
| Fathom.Snmp.Hosting | 1015 | None | `FathomLog.PolicyMatched` | `policy '{Policy}' matched {Target}: {Message}` |
| Fathom.Snmp.Hosting | 1016 | Information | `FathomLog.PolicyDenied` | `policy '{Policy}' denies {Target}; it is not composed` |
| Fathom.Snmp.Hosting | 1017 | Information | `FathomLog.PolicyActivated` | `policy '{Policy}' is in force at {Target}: {ObjectName} = {Value}` |
| Fathom.Snmp.Hosting | 1018 | Information | `FathomLog.PolicyReleased` | `policy '{Policy}' is released at {Target}: {ObjectName} = {Value}` |
| Fathom.Snmp.Hosting | 1019 | Information | `FathomLog.PolicyExpired` | `policy '{Policy}' is released at {Target}: its hold of {Holds} has passed` |
| Fathom.Snmp.Hosting | 1020 | Information | `FathomLog.Identified` | `{Target} is {Model}{Vendor} and implements {Modules}` |
| Fathom.Snmp.Hosting | 1021 | Warning | `FathomLog.IdentifyFailed` | `{Target} could not be identified; it is composed as declared` |
| Fathom.Snmp.Hosting | 1022 | Information | `FathomLog.Explored` | `{Service} reaches {Count} neighbour(s) of {Seed}: {Addresses}` |
| Fathom.Snmp.Hosting | 1023 | None | `FathomLog.Sample` | `{Environment}/{Scope}/{Target}: {ObjectName} = {Value} at {At}` |
| Fathom.Snmp.Hosting | 1024 | Error | `FathomLog.SinkFailed` | `sink '{Sink}' ({Kind}) stopped on a failure; the plane continues without it` |
| Fathom.Snmp.Hosting | 1025 | Information | `FathomLog.SinkStarted` | `sink '{Sink}' ({Kind}) is fed{Where}` |
| Fathom.Snmp.Hosting | 1026 | Error | `FathomLog.SinksRefused` | `the changed config's sinks were refused; the sinks fed before stay as they were` |
| Fathom.Snmp.Hosting | 1027 | Warning | `FathomLog.ConfigurationChangeRefused` | `the followed config's change was not taken; the last good config stays live: {Reason}` |
| Fathom.Snmp.Hosting | 1028 | Information | `FathomLog.ConfigurationChangeTaken` | `the followed config validates again; its change is taken` |
| Fathom.Snmp.Hosting | 1029 | Warning | `FathomLog.SeedUnknown` | `'{Service}' names no target in {Environment}, so it explores nothing; the environment holds {Targets}` |
| Fathom.Snmp.Hosting | 1030 | Warning | `FathomLog.RuleFailed` | `rule '{Message}' could not be judged against {Target} {ObjectName}; the other rules continue, and this one is still asked of every sample, its later failures unsaid` |
| Fathom.Snmp.Hosting | 1031 | Error | `FathomLog.ReaderFailed` | `the plane's {Reader} stopped on a failure; the plane and its other readers continue` |
| Fathom.Snmp.Hosting | 1032 | Warning | `FathomLog.ReaderFellBehind` | `a reader of the plane fell behind: its buffer of {Buffer} sample(s) is full, so its oldest samples give way to the newest; the polls do not wait` |
| Fathom.Snmp.Hosting | 1033 | Information | `FathomLog.ReaderCaughtUp` | `a reader of the plane caught up, having dropped {Dropped} sample(s) while it was behind` |
| Fathom.Snmp.Hosting | 1034 | Information | `FathomLog.NeighborsOutside` | `{Service} leaves {Count} neighbour(s) in none of its Networks: {Addresses}` |
| Fathom.Snmp.Hosting | 1035 | Error | `FathomLog.HoldLiftFailed` | `a policy's hold on {Target} ended but the tree could not be routed again; its polls stay as they were until the next change` |
| Fathom.Snmp.Hosting | 1036 | Error | `FathomLog.IdentifyPassFailed` | `an identify pass failed; the devices are as the last pass left them, and the next pass runs on the cadence` |
| Fathom.Snmp.Hosting | 1037 | Information | `FathomLog.NotImplemented` | `{Node}: not polling {Objects}: the device's capabilities statement says it does not implement them` |
| Fathom.Snmp.Hosting | 1038 | Warning | `FathomLog.Unused` | `{Definition}` |
| Fathom.Snmp.Hosting | 1039 | Warning | `FathomLog.Doubled` | `{Declaration}` |
| Fathom.Snmp.Hosting | 1040 | Debug | `FathomLog.PollFailedAgain` | `{Node}: tick {Tick} failed too ({Failures} in a row): {Reason}` |
| Fathom.Snmp.Hosting | 1041 | Information | `FathomLog.PollRecovered` | `{Node}: tick {Tick} answered again, after {Failures} failed tick(s)` |
| Fathom.Snmp.Hosting | 1042 | Debug | `FathomLog.ReadFailedAgain` | `{Node}: {Verb} {What} failed too ({Failures} in a row): {Reason}` |
| Fathom.Snmp.Hosting | 1043 | Information | `FathomLog.ReadRecovered` | `{Node}: {Verb} {What} answered again, after {Failures} failed read(s)` |
| Fathom.Snmp.Core | 1045 | Error | `NotificationLog.NotificationFailed` | `The receiver failed handling a datagram from {Source} and it was dropped` |
| Fathom.Snmp.Hosting | 1046 | Information | `FathomLog.ConfigurationWritten` | `Configuration key '{Key}' was written over HTTP by '{User}'` |
| Fathom.Snmp.Hosting | 1047 | Warning | `FathomLog.ConfigurationWriteRefused` | `A write of config key '{Key}' over HTTP by '{User}' was refused: {Reason}` |
| Fathom.Snmp.Core | 1050 | Warning | `ExchangeLog.SendFailed` | `A datagram to '{Target}' could not be sent from this host ({Error})` |
| Fathom.Snmp.Core | 1051 | Warning | `V3Log.V3ReplyDiscarded` | `A reply from {EndPoint} (message-id {MessageId}) failed USM authentication and was discarded; still waiting for one that authenticates` |
| Fathom.Snmp.Hosting | 1052 | Warning | `FathomLog.SecretsStale` | `the secret store '{Store}' ({Kind}) could not give every secret again; those read before stay in use: {Reason}` |
| Fathom.Snmp.Hosting | 1053 | Information | `FathomLog.SecretsReadAgain` | `the secret store '{Store}' ({Kind}) gives every secret again` |
| Fathom.Snmp.Hosting | 1054 | Information | `FathomLog.SecretsRotated` | `{Count} secret(s) changed in the store '{Store}' ({Kind}); what uses them is made again` |
| Fathom.Snmp.Hosting | 1055 | None | `FathomLog.RuleCleared` | `cleared after {Duration}: {Message}: {Device} {ObjectName} = {Value} at {At:O}` |
| Fathom.Snmp.Hosting | 1056 | Error | `FathomLog.AlertUndelivered` | `sink '{Name}' could not deliver an alert to {Host}, and gave it up: {Alert}` |
| Fathom.Snmp.Hosting | 1057 | Information | `FathomLog.ExchangeFollowed` | `the socket set of {Exchange} follows its changed Exchange words: {Sockets} socket(s) of its own, bound to {Bind}; requests go out on it from now, and the set it replaces closes once what it waits for has answered` |
| Fathom.Snmp.Hosting | 1058 | Warning | `FathomLog.ExchangeNotFollowed` | `the socket set of {Exchange} could not be opened from its changed Exchange words, so the set in use stays in use: {Reason}` |
| Fathom.Snmp.Hosting | 1059 | Debug | `FathomLog.ExchangeOpened` | `the socket set of {Exchange} is open: {Sockets} socket(s) of its own, bound to {Bind}` |

### 11xx: the wire, v3 and USM

<!-- event-ids: 11xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.Core | 1100 | Debug | `V3Log.OperationStarted` | `{Operation} to {EndPoint}: {Count} varbind(s), request-id {RequestId}` |
| Fathom.Snmp.Core | 1101 | Debug | `V3Log.OperationCompleted` | `{Operation} from {EndPoint} completed: {Count} varbind(s), request-id {RequestId}` |
| Fathom.Snmp.Core | 1102 | Warning | `V3Log.OperationError` | `{Operation} to {EndPoint} returned error-status {ErrorStatus} at index {ErrorIndex} (request-id {RequestId})` |
| Fathom.Snmp.Core | 1103 | Debug | `V3Log.Retransmitting` | `{Operation} to {EndPoint} timed out; retransmitting ({Attempt} of {Retries}), message-id {MessageId}` |
| Fathom.Snmp.Core | 1104 | Debug | `V3Log.V3Discovered` | `USM engine discovered at {EndPoint}: engineId {EngineId}, boots {Boots}, time {Time}` |
| Fathom.Snmp.Core | 1105 | Debug | `V3Log.V3TimeResync` | `USM time-sync (Report) with {EndPoint}; rediscovering engine boots/time` |
| Fathom.Snmp.Core | 1106 | Warning | `V3Log.V3AuthFailed` | `USM authentication failed for reply from {EndPoint}` |
| Fathom.Snmp.Core | 1107 | Information | `V3Log.OperationSplit` | `{Operation} to {EndPoint} answered tooBig for {Count} varbind(s) (max-repetitions {MaxRepetitions}); asking again for less` |
| Fathom.Snmp.Core | 1108 | Trace | `V3Log.VarbindReceived` | `{EndPoint}: {Oid} = {Value}` |
| Fathom.Snmp.Wire | 1109 | Error | `UsmLog.UsmCredentialUnreadable` | `USM credential for user '{UserName}' could not be read and was skipped: {Reason}` |
| Fathom.Snmp.Core | 1110 | Warning | `V3Log.V3ClockWentBackwards` | `USM engine at {EndPoint} reports boots {Boots}, time {Time}, behind the boots {KnownBoots}, time {KnownTime} already seen: it restarted without keeping snmpEngineBoots, or the Report is a replay; discovering it again` |
| Fathom.Snmp.Core | 1111 | Debug | `V3Log.ContextEngineDiscovered` | `Context engine discovered at {EndPoint} (RFC 5343): {EngineId}` |

### 13xx: the exchange (the socket)

<!-- event-ids: 13xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.Core | 1300 | Debug | `ExchangeLog.NoAnswer` | `'{Target}' did not answer within {Timeout:0.##}s (request-id {RequestId})` |
| Fathom.Snmp.Core | 1301 | Debug | `ExchangeLog.ReplyUnmatched` | `A reply with request-id {RequestId} from {Source} matched no request in flight and was dropped` |
| Fathom.Snmp.Core | 1302 | Warning | `ExchangeLog.ReplyFromWrongSource` | `A reply with request-id {RequestId} came from {Source}, not from {Expected}, and was dropped` |
| Fathom.Snmp.Core | 1303 | Debug | `ExchangeLog.DatagramUndecodable` | `A datagram of {Bytes} byte(s) from {Source} could not be read as an SNMP message and was dropped` |
| Fathom.Snmp.Core | 1304 | Warning | `ExchangeLog.ReceiveFailed` | `Receiving on {Socket} failed; the socket stays open` |
| Fathom.Snmp.Core | 1305 | Debug | `ExchangeLog.Retransmitting` | `'{Target}' did not answer; retransmitting ({Attempt} of {Retries})` |
| Fathom.Snmp.Core | 1306 | Debug | `ExchangeLog.Opened` | `opened a channel to '{Name}'` |
| Fathom.Snmp.Core | 1307 | Debug | `Log.SessionOpened` | `{Transport} session to {Target} opened ({Protocol})` |
| Fathom.Snmp.Core | 1308 | Warning | `Log.SessionFailed` | `The {Transport} session to {Target} failed; the next request opens another` |
| Fathom.Snmp.Dtls | 1309 | Debug | `Log.SessionOpened` | `DTLS session to {Target} opened` |
| Fathom.Snmp.Dtls | 1310 | Warning | `Log.SessionFailed` | `The DTLS session to {Target} failed; the next request opens another` |
| Fathom.Snmp.Core | 1311 | Warning | `ExchangeLog.CircuitOpened` | `The circuit for '{Target}' opened: it is left alone for {Break:0.#}s, and each request meanwhile fails at once without being sent` |
| Fathom.Snmp.Core | 1312 | Information | `ExchangeLog.CircuitHalfOpened` | `The circuit for '{Target}' is half-open: one request goes through to see whether it answers` |
| Fathom.Snmp.Core | 1313 | Information | `ExchangeLog.CircuitClosed` | `The circuit for '{Target}' closed: it answered, and is asked as usual` |

### 14xx: analysis

`Fathom.Snmp.Analysis`'s `spikes` sink logs under its own name, `Fathom.Rules.{sink}`, at the level its
`Settings: { Level: … }` names, `Warning` when it names none.

<!-- event-ids: 14xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.Analysis | 1400 | None | `FathomSpikeSink.Spike` | `spike: {Series} = {Value} {Unit} (score {Score:0.##}, p = {PValue:0.####}) at {At}` |

### 15xx: notifications

<!-- event-ids: 15xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.Core | 1501 | Warning | `V3Log.InformUnacknowledged` | `Inform to {EndPoint} was never acknowledged after {Attempts} attempt(s); the manager may not have it` |
| Fathom.Snmp.Core | 1502 | Warning | `NotificationLog.NotificationUndecodable` | `A datagram from {Source} could not be decoded as a notification and was dropped: {Reason}` |
| Fathom.Snmp.Core | 1503 | Debug | `NotificationLog.InformAcknowledged` | `An inform from {Source} (request-id {RequestId}) was acknowledged` |
| Fathom.Snmp.Core | 1504 | Warning | `NotificationLog.InformNotAcknowledged` | `An inform from {Source} could not be acknowledged; the sender will send it again` |
| Fathom.Snmp.Core | 1505 | Warning | `NotificationLog.NotificationDropped` | `A notification {TrapOid} from {Source} was dropped: the buffer was full under {Policy}` |
| Fathom.Snmp.Core | 1506 | Warning | `NotificationLog.NotificationRefused` | `An SNMPv3 message from {Source} was refused by USM and not delivered: {Reason}` |
| Fathom.Snmp.Core | 1507 | Information | `Log.Withheld` | `Notification {TrapOid} withheld from {Target}: {Reason} (RFC 3413 §3.3)` |
| Fathom.Snmp.Core | 1508 | Information | `Log.Filtered` | `Notification {TrapOid} not sent to {Target}: filter profile {Profile} does not hold {Object} (RFC 3413 §6)` |
| Fathom.Snmp.Core | 1509 | Error | `NotificationLog.ReceiverNotOpened` | `Receiver '{Receiver}', written into the running config, could not be opened: {Reason}` |

### 16xx: the listener and its sockets

<!-- event-ids: 16xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.Core | 1600 | Warning | `ListenerLog.RequestUndecodable` | `A datagram from {Source} could not be decoded as a request and was dropped: {Reason}` |
| Fathom.Snmp.Core | 1601 | Error | `ListenerLog.RequestFailed` | `The agent failed handling a request from {Source} and it went unanswered` |
| Fathom.Snmp.Core | 1602 | Warning | `ListenerLog.NoEngineIdentity` | `Agent '{Agent}' serves v1 and v2c only: there are USM users, but no engine identity to serve them under. Set Fathom:Agents:{Agent}:EngineId to a stable hex identity, or Fathom:Agents:{Agent}:EngineIdFile to a path where one is minted and kept, to serve v3` |
| Fathom.Snmp.Core | 1603 | Warning | `ListenerLog.RequestRefused` | `An SNMPv3 request from {Source} was refused by USM: {Reason}` |
| Fathom.Snmp.Core | 1604 | Debug | `ListenerLog.RequestAnswered` | `{Operation} from {Source}: {Count} varbind(s), request-id {RequestId}; answered {Status}` |
| Fathom.Snmp.Core | 1605 | Debug | `ListenerLog.RequestDeclined` | `{Operation} from {Source} (request-id {RequestId}) was declined and not answered, as a request in a community the agent does not accept is` |
| Fathom.Snmp.Core | 1606 | Error | `ListenerLog.AgentNotBound` | `Agent '{Agent}', written into the running config, could not be bound: {Reason}` |
| Fathom.Snmp.Core | 1607 | Warning | `ListenerLog.CommunitiesClosed` | `Agent '{Agent}' serves v3 and names no community, so it answers no v1 or v2c request. Set Fathom:Agents:{Agent}:Community (or Communities) to answer a community as well` |
| Fathom.Snmp.Core | 1610 | Information | `SocketSetLog.Bound` | `listening on {EndPoint}: {Sockets} socket(s), one per address` |
| Fathom.Snmp.Core | 1611 | Information | `SocketSetLog.AddressesChanged` | `the host's addresses changed; {EndPoint} now has {Added} more socket(s) and {Removed} fewer` |
| Fathom.Snmp.Core | 1612 | Warning | `SocketSetLog.BindFailed` | `{EndPoint} could not be bound and is left out; the other addresses still serve` |
| Fathom.Snmp.Core | 1613 | Warning | `SocketSetLog.ReceiveFailed` | `Receiving on {Socket} failed; that datagram is lost, and the socket stays open` |
| Fathom.Snmp.Core | 1614 | Debug | `Log.Accepted` | `{Transport} connection from {Source} accepted as {SecurityName}` |
| Fathom.Snmp.Core | 1615 | Warning | `Log.Refused` | `{Transport} connection from {Source} refused: {Reason}` |
| Fathom.Snmp.Core | 1616 | Warning | `Log.Undecodable` | `A message from {Source} over {Transport} could not be decoded as TSM and was dropped: {Reason}` |
| Fathom.Snmp.Core | 1617 | Error | `Log.Failed` | `The agent failed handling a {Transport} request from {Source} and it went unanswered` |
| Fathom.Snmp.Core | 1618 | Debug | `Log.Closed` | `{Transport} connection from {Source} closed: {Reason}` |
| Fathom.Snmp.Dtls | 1619 | Debug | `Log.Accepted` | `DTLS session with {Source} accepted as {SecurityName}` |
| Fathom.Snmp.Dtls | 1620 | Warning | `Log.Refused` | `DTLS handshake from {Source} refused: {Reason}` |
| Fathom.Snmp.Dtls | 1621 | Debug | `Log.Closed` | `DTLS session with {Source} closed: {Reason}` |
| Fathom.Snmp.Core | 1622 | Warning | `Log.AcceptFailed` | `{Transport} listener could not accept a connection ({Error}: {Reason}); it backs off and goes on accepting` |
| Fathom.Snmp.Core | 1623 | Warning | `SnmpLogGate.Held` | `{Held} more like event {EventId} were not said in the {Window:0}s after the last one was; the counters count every one` |

### 18xx: AgentX

`Fathom.Snmp.AgentX` logs from its own block: the master under `Fathom.AgentX.Master` (1800–1849), each subagent
under `Fathom.AgentX.Subagent.<name>` (1850 on). A subagent that does not answer in time is 1809, and the third in a
row closes its session (1810); a region another session already holds at that priority is 1805 on the master and 1851
on the subagent.

<!-- event-ids: 18xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.AgentX | 1800 | Information | `AgentXLog.Listening` | `AgentX master for agent '{Agent}' listening on {Endpoint}` |
| Fathom.Snmp.AgentX | 1801 | Warning | `AgentXLog.ListeningBeyondHost` | `AgentX master listening on {Endpoint}, which other hosts can reach: AgentX authenticates no one (RFC 2741 §9), so anything that connects may register subtrees and answer for them. Listen on a Unix socket or loopback, or put the port behind a firewall` |
| Fathom.Snmp.AgentX | 1802 | Information | `AgentXLog.SessionOpened` | `AgentX session {Session} opened from {Remote}: '{Description}' ({ObjectId})` |
| Fathom.Snmp.AgentX | 1803 | Information | `AgentXLog.SessionClosed` | `AgentX session {Session} ('{Description}') closed ({Reason}); its {Registrations} registration(s) are withdrawn` |
| Fathom.Snmp.AgentX | 1804 | Information | `AgentXLog.Registered` | `AgentX session {Session} registered {Subtree} in context '{Context}' at priority {Priority}` |
| Fathom.Snmp.AgentX | 1805 | Warning | `AgentXLog.RegisterRefused` | `AgentX session {Session} was refused {Subtree} in context '{Context}' at priority {Priority}: {Error}` |
| Fathom.Snmp.AgentX | 1806 | Debug | `AgentXLog.Unregistered` | `AgentX session {Session} unregistered {Subtree} in context '{Context}'` |
| Fathom.Snmp.AgentX | 1807 | Warning | `AgentXLog.Unparsable` | `A {PduType} from {Remote} could not be parsed and was answered parseError: {Reason}` |
| Fathom.Snmp.AgentX | 1808 | Warning | `AgentXLog.Unframeable` | `The AgentX connection with {Remote} is closed: its stream cannot be framed past {Reason}` |
| Fathom.Snmp.AgentX | 1809 | Warning | `AgentXLog.TimedOut` | `AgentX session {Session} ('{Description}') did not answer a {PduType} within {Timeout}; that part of the request is answered genErr` |
| Fathom.Snmp.AgentX | 1810 | Warning | `AgentXLog.Unresponsive` | `AgentX session {Session} ('{Description}') missed {Count} requests in a row and is closed as unable to respond (RFC 2741 §7.2.5.1)` |
| Fathom.Snmp.AgentX | 1811 | Warning | `AgentXLog.NotifyRefused` | `A notification from AgentX session {Session} was refused: {Reason}` |
| Fathom.Snmp.AgentX | 1812 | Debug | `AgentXLog.Notified` | `AgentX session {Session} sent notification {TrapOid}` |
| Fathom.Snmp.AgentX | 1813 | Warning | `AgentXLog.ForwardFailed` | `A subagent's notification {TrapOid} could not be sent on to '{Target}'` |
| Fathom.Snmp.AgentX | 1814 | Error | `AgentXLog.AcceptFailed` | `The AgentX listener on {Endpoint} could not accept a connection; it backs off and goes on accepting` |
| Fathom.Snmp.AgentX | 1815 | Warning | `AgentXLog.UndoFailed` | `A SET committed in part could not be wholly undone ({Status}); the objects it reached may hold the values it wrote` |
| Fathom.Snmp.AgentX | 1816 | Warning | `AgentXLog.WrongDirection` | `AgentX session {Session} sent a {PduType}, which only a master sends; answered processingError` |
| Fathom.Snmp.AgentX | 1817 | Information | `AgentXLog.ClosedByManager` | `AgentX session {Session} ('{Description}') closed by a manager through agentxSessionAdminStatus` |
| Fathom.Snmp.AgentX | 1818 | Error | `AgentXLog.ProcessingFailed` | `Handling a {PduType} from AgentX session {Session} failed; answered processingError` |
| Fathom.Snmp.AgentX | 1819 | Warning | `AgentXLog.ConnectionRefused` | `The AgentX master refused {Remote}: {Reason}` |
| Fathom.Snmp.AgentX | 1820 | Information | `AgentXLog.Followed` | `AgentX follows the changed config: {Subject} {What}` |
| Fathom.Snmp.AgentX | 1821 | Warning | `AgentXLog.NotFollowed` | `AgentX could not follow the changed config for {Subject}, which stays as it was: {Reason}` |
| Fathom.Snmp.AgentX | 1850 | Information | `AgentXLog.SubagentOpened` | `Subagent '{Name}' opened session {Session} with the master at {Master} and registered {Registered} of {Subtrees} subtree(s)` |
| Fathom.Snmp.AgentX | 1851 | Warning | `AgentXLog.SubagentRefused` | `Subagent '{Name}': the master refused {Subtree} in context '{Context}' at priority {Priority}: {Error}` |
| Fathom.Snmp.AgentX | 1852 | Warning | `AgentXLog.SubagentDisconnected` | `Subagent '{Name}' is not connected to the master at {Master}; trying again in {Delay}` |
| Fathom.Snmp.AgentX | 1853 | Error | `AgentXLog.SubagentAnswerFailed` | `Subagent '{Name}': the agent failed answering a {PduType}; answered genErr` |
| Fathom.Snmp.AgentX | 1854 | Information | `AgentXLog.SubagentClosedByMaster` | `Subagent '{Name}': the master closed session {Session} ({Reason})` |
| Fathom.Snmp.AgentX | 1855 | Warning | `AgentXLog.SubagentNotifyRefused` | `Subagent '{Name}': the master refused a notification ({Error})` |
| Fathom.Snmp.AgentX | 1856 | Warning | `AgentXLog.SubagentOpenRefused` | `Subagent '{Name}' was refused by the master at {Master} ({Error}) and will try again` |

### 20xx: MIB import

<!-- event-ids: 20xx -->
| Assembly | Id | Level | Method | Message |
| --- | --- | --- | --- | --- |
| Fathom.Snmp.Core | 2000 | Debug | `MibLog.ModulesImported` | `Imported {ModuleCount} MIB module(s): {NodeCount} object(s) resolved` |
| Fathom.Snmp.Core | 2001 | Warning | `MibLog.DefinitionUnresolved` | `MIB object '{Name}' from module {Module} could not be resolved to an OID (unresolved anchor '{Anchor}'; {Count} definition(s) beneath it skipped)` |
| Fathom.Snmp.Core | 2002 | Information | `MibLog.DirectoryLoading` | `Loading MIB modules from directory {Directory}` |
| Fathom.Snmp.Core | 2003 | Warning | `MibLog.ModuleParseFailed` | `MIB module {Module} could not be parsed and was skipped; every other module still resolves` |
| Fathom.Snmp.Core | 2004 | Warning | `MibLog.ModuleFileUnreadable` | `MIB file {File} could not be read and was skipped` |
| Fathom.Snmp.Core | 2010 | Information | `MibAssemblyLog.Loaded` | `MIB assembly {Assembly} loaded from the {Scope} cache: {Modules}` |
| Fathom.Snmp.Core | 2011 | Information | `MibAssemblyLog.Stale` | `MIB assembly for {Source} in the {Scope} cache is stale and is not loaded: {Reason}` |
| Fathom.Snmp.Core | 2012 | Warning | `MibAssemblyLog.Refused` | `MIB assembly at {Path} was refused and is not loaded: {Reason}` |
| Fathom.Snmp.Core | 2013 | Information | `MibAssemblyLog.Compiled` | `{Source} compiled into the {Scope} cache: {Modules}` |
| Fathom.Snmp.Core | 2014 | Warning | `MibAssemblyLog.CompileFailed` | `{Source} did not compile and stays names only: {Reason}` |
| Fathom.Snmp.Core | 2015 | Information | `MibAssemblyLog.Superseded` | `MIB module {Module} from {Assembly} replaces the one {Replaced} provided` |
| Fathom.Snmp.Core | 2016 | Information | `MibAssemblyLog.Recomposed` | `MIB types composed again (generation {Generation}): {Modules} module(s)` |
| Fathom.Snmp.Core | 2017 | Error | `MibAssemblyLog.RecomposeFailed` | `MIB types could not be composed again; the set that worked stays in place` |

## Failures that are logged and thrown

These reach the caller as exceptions too; [Errors](errors.md) says what each type means. Every warning and error the
SDK logs is on this list or one of the two after it, and
`DesignConformanceTests.Every_warning_and_error_is_filed_on_the_diagnostics_page` fails on one that is not.

<!-- failures: logged and thrown -->
- **1002** a read through a node failed, after however many samples it had yielded: the exception that ended it reaches the caller unchanged. Said once a streak: the node's next failures are Debug (1042), and **1043** says when it answers again.
- **1102** the agent answered with an error-status: `SnmpErrorException` carries the status and its index.
- **1106** a v3 exchange failed USM: the reply did not authenticate, fell outside the time window, or came back unencrypted to an authPriv request, or the engine refused the user; `SnmpAuthenticationException` says which.
- **1300** a target did not answer within its timeout: said at Debug for each attempt, and once the retransmits are spent the caller gets `SnmpUnreachableException`. In a poll, that is a failed tick (1006).
- **1050** a datagram could not be sent from this host (no route to the target's network or host, an interface down): the caller gets `SnmpUnreachableException` with `Reason` `SendFailed` and the socket's own error inside, retransmitted and counted by the breaker as silence is.

## Failures that are logged, not thrown

<!-- failures: logged, not thrown -->
- **1006** a poll tick failed: the cadence continues and the objects are asked again next tick; `FathomPollStatus.Failures` counts it. Said once a streak: the next failed ticks are Debug (1040), and **1041** says when the node answers again.
- **1311** a target's circuit opened: each request to it fails at once, unsent, as `SnmpUnreachableException` with `Reason` `CircuitOpen`, until the break passes; **1312** says when it probes and **1313** when it closes.
- **1009** the config changed but the tree could not follow it: the tree is as it was.
- **1012** a service could not be resolved: its last known endpoints stand.
- **1014** the MIB corpus changed but could not be imported again: the corpus is as it was.
- **1021** a device could not be identified: it is composed as declared.
- **1024** a sink stopped on a failure: the plane continues without it.
- **1026** a changed config named a sink kind nobody registered, or a `Where` that does not parse: the sinks fed before stay as they were.
- **1027** the followed config changed to one that does not validate: the last good config stays live, and **1028** says when it validates again and the change is taken.
- **1030** a rule could not be judged against a sample (its `When` threw): the other rules continue, and it is still asked of every sample, its later failures unsaid.
- **1031** the plane's rules or its policies stopped on a failure: the plane and its other readers continue.
- **1035** a policy's hold on a target ended, but the tree could not be routed again: its polls stay as they were until the next change routes it.
- **1036** a pass of the identify cadence failed: the devices are as the last pass left them, and the next pass runs on the cadence.
- **1052** a secret store could not give every secret again: those it gave before stay in use and the health check is Degraded, and **1053** says when it gives them all. Said once a reason.
- **1056** a webhook did not take an alert, after about half a minute of trying: that alert is given up, and the next one is still sent.
- **1058** a changed `Exchange` could not be opened as sockets (a `Bind` this host does not have): the socket set in use stays in use, and **1057** says when a change is followed.
- **1109** a USM user's credential could not be read, from a file or the keyring: that user is skipped, so their requests are refused as an unknown user, and every other user still works.
- **1301**, **1302**, **1303** a reply that matched no request, came from the wrong source, or could not be read: dropped, and the request that was waiting times out on its own.
- **1304**, **1613** receiving on a socket failed, a client's (1304) or an agent's (1613): that datagram is lost, and the socket stays open and goes on receiving.
- **1501** an inform was never acknowledged: `SendAsync` returns `false`.
- **1502**, **1600** a datagram that could not be decoded: dropped; the loop lives on. Said once every ten seconds, as
  1506 and 1603 are.
- **1623** the agent or receiver held back more lines like one of those in the ten seconds after it said one: the
  count is said with the next one, and usmStats still counts every refusal.
- **1601** the agent failed handling a request: that request goes unanswered, and the listener goes on serving the rest.
- **1606** an agent written into a running config could not be bound (its port is taken, its `Serves` file is
  missing or unreadable): it does not serve, and every other agent goes on serving.
- **1509** a receiver written into a running config could not be opened (its port is taken, its address does
  not resolve): the others keep receiving, and the next change that fixes it opens it.
- **1308** a TLS session to an agent failed, opening or later: everything waiting on it fails as unreachable, and the
  next request opens another.
- **1615** a TLS client was refused in the handshake: no rule of the listener's certificate map names its certificate,
  or the handshake itself failed.
- **1622** a TLS or TCP listener could not accept a connection (out of descriptors, or reset before it was taken): it
  backs off for a moment and goes on accepting.
- **1616** a message over TLS or DTLS could not be decoded as TSM: dropped, and the session reads on.
- **1617** the agent failed handling a TLS or DTLS request: that request goes unanswered, and the session goes on.
- **1310** a DTLS session to an agent failed, opening or later: everything waiting on it fails as unreachable, and
  the next request opens another.
- **1620** a DTLS client was refused in the handshake: no rule of the listener's certificate map names its
  certificate, or the handshake itself failed. The listener serves its other clients.
- **1045** the notification receiver failed handling one datagram: that datagram is dropped, and the receiver goes on with the next.
- **1612** an address could not be bound: left out; the other addresses still serve.
- **1805**, **1851** an AgentX registration was refused (another session holds that region at that priority, or the
  range is malformed): the master answers the error and the subagent serves its other subtrees.
- **1807**, **1816**, **1818** an AgentX PDU could not be parsed, came the wrong way round, or could not be handled: it
  is answered `parseError` or `processingError`, and the session goes on.
- **1808** an AgentX connection sent a header that cannot be framed: the connection is closed, and its sessions with it.
- **1819** the AgentX master refused a peer one of its bounds: a connection past `MaxConnections` or one that opened no
  session within `OpenTimeout` is closed, and an Open past `MaxSessionsPerConnection` is answered `openFailed`.
- **1821** AgentX could not follow a changed config for one subagent or for the master (an address already in use, a subtree the MIB does not know, a master added to a running host): that part stays as it was, the rest of the change is taken, and **1820** says what was.
- **1809** a subagent did not answer in time: that part of the request is `genErr`.
- **1810** a subagent missed three requests in a row: its session is closed, and its regions go back to whoever is
  authoritative beneath them.
- **1811**, **1855** a notification without its `snmpTrapOID.0` preamble, refused by the master: the subagent's
  `SendAsync` returns `false`.
- **1813** a notification the master could not send on to a target: the next one is still sent.
- **1814** an AgentX listener could not accept a connection (the host is out of descriptors, say): it backs off and
  goes on accepting.
- **1815** a SET committed in part could not be wholly undone: the request is answered `undoFailed`.
- **1852**, **1856** a subagent cannot reach its master, or the master refused the session: it tries again, the wait
  doubling up to `MaxReconnectDelay`.
- **1853** a subagent's agent failed answering: that request is `genErr`, and the subagent goes on serving.
- **2017** the MIB types could not be composed again: the set that worked stays in place.

## The ones that mean "something is quietly degraded"

<!-- failures: quietly degraded -->
- **1038** a definition nothing names: a policy no level assigns, or a sink no watch feeds. It is in force nowhere and
  receives nothing; the composition says so each time the tree is composed, and goes on.
- **1039** one target name declared at more than one place in an environment: a lookup by that name refuses and lists
  the paths, so ask by path or give each its own name.
- **1047** a write of a config key over HTTP was refused: the key's section is not one `Api:WritableSections`
  names, or the config it would make is invalid. The event names the user and the key, never the value; the
  config stands as it was.
- **1029** a neighbour-discovery seed names no target in its environment: it explores nothing, and the event lists the
  targets the environment holds.
- **1032** a reader of the plane fell behind: it is losing its oldest samples, never a poll; **1033** says how many once
  it has caught up, and `fathom.plane.dropped` counts them all.
- **1110** a v3 engine's clock went backwards: it restarted without keeping `snmpEngineBoots`, or the Report is a replay.
  The engine is discovered again, once per exchange.
- **1302** replies from the wrong source: two agents on one host, or a spoofed reply.
- **1051** a v3 reply that failed USM authentication was discarded and the request went on waiting for one that
  authenticates: someone who can see the request's message-id is answering for the agent, or the agent holds another
  key for the user (RFC 3414 §3.2 step 6).
- **1305** retransmits: a target that answers, late.
- **1504** an inform could not be acknowledged: the sender will send it again.
- **1505** a notification was dropped: the receiver's buffer was full under its policy, and `DroppedCount` counts each
  one.
- **1506**, **1603** a v3 notification or request went no further than USM. The reason is the usmStats counter it
  raised or the security level it fell short of: a wrong passphrase, a skewed clock or a scan, which nothing else
  shows unless you poll usmStats. The notification is not delivered; the request reaches no agent.
- **1602** an agent has USM users but no engine identity, so it serves v1 and v2c only; the event names the key to
  set to serve v3.
- **1607** an agent serves v3 and names no community, so it answers no v1 or v2c request; the event names the key
  to set to answer a community as well.
- **1611** the host's addresses changed: a listener followed it.
- **1801** an AgentX master listens where other hosts can reach it: AgentX authenticates no one, so anything that
  connects may register subtrees and answer for them.
- **2001** a MIB object whose anchor no module defines is left out, with every definition beneath it: said once per
  missing anchor, with how many were left out. Every other name still resolves, but those will not.
- **2003**, **2004** a MIB module skipped: every other module still resolves, but a name from that one will not.
- **2012** a MIB assembly is not loaded, unless it is compiled again (**2013**): its signature does not verify under a
  key trusted here, or its DLL does not hash to what its manifest signed.
- **2014** a MIB did not compile: it stays names only, and nothing is typed from it.

## Metrics and traces beside the log

Each package that does work of its own has one activity source and one meter, both named after it. An exporter hears all
of them by one wildcard, `Fathom.Snmp.*`: pass it to OpenTelemetry's `AddSource` and `AddMeter`, or write
`FathomTelemetryNames.All`. Nothing is recorded until something listens.

| Package | Spans | Metrics |
| --- | --- | --- |
| `Fathom.Snmp.Environment` | `fathom.poll`, `fathom.identify`, `fathom.explore`, `fathom.reconcile` | `fathom.poll.duration`, `fathom.reconcile.duration`, `fathom.targets`, `fathom.plane.readers`, `fathom.plane.dropped`, `fathom.sink.samples`, `fathom.sink.failures` |
| `Fathom.Snmp.Hosting` | `fathom.discovery`, `fathom.config.reload` | `fathom.discovery.duration`, `fathom.config.reload.duration` |
| `Fathom.Snmp.Core` | `SNMP get`, `SNMP get_next`, `SNMP get_bulk`, `SNMP set`, `SNMP walk`, `SNMP discover`, `SNMP trap`, `SNMP inform`, `SNMP session_setup`, `fathom.mib.import` | `snmp.client.operation.duration`, `snmp.client.retransmits`, `snmp.client.active_requests`, `snmp.server.operation.duration`, `snmp.server.rejected`, `snmp.notification.sent`, `snmp.notification.received`, `snmp.notification.dropped`, `snmp.session.active`, `snmp.session.setup.duration`, `snmp.usm.stats`, `snmp.engine.boots`, `fathom.host.udp.undelivered`, `fathom.mib.import.duration` |
| `Fathom.Snmp.Mib.Runtime` | `fathom.mib.compile` (tagged `fathom.mib.source`, the file's name) | `fathom.mib.compile.duration` |
| `Fathom.Snmp.AgentX` | `AgentX get`, `AgentX get_next`, `AgentX get_bulk`, `AgentX test_set`, `AgentX commit_set`, `AgentX undo_set`, `AgentX cleanup_set`, `AgentX notify` | `fathom.agentx.dispatch.duration`, `fathom.agentx.dispatched`, `fathom.agentx.timeouts`, `fathom.agentx.sessions`, `fathom.agentx.registrations`, `fathom.agentx.notifications`, `fathom.agentx.opened` |

- **An operation is one client span**, whatever it took: a GET split to fit, or a walk of a hundred pages, is one, with the
  requests it sent counted in `snmp.requests` and an `snmp.retransmit` event for each sent again. `SNMP discover`, learning
  a v3 agent's engine, is a span of its own beneath the first operation that needed it. A walk's duration is the time spent
  waiting on the device, not the time your loop took between rows.
- **A request an agent answers is a server span**, named as the client's is and a trace of its own: SNMP carries no trace
  context, so the two sides cannot be joined. It names who asked (`client.address`, `client.port`); the metrics never do. An
  error-status is an answer, so its span carries `error.type` and is not in error.
- **What a listener does not take is counted** in `snmp.server.rejected`, and `error.type` says why: `undecodable`,
  `declined` (the agent stayed silent, as it does for a community it does not accept), `below_level`, `no_engine` (a v3
  message, and no users), or the usmStats counter that refused it (`usmStatsWrongDigests`).
- **A notification is a producer span where it is sent and a consumer span where it arrives**, tagged with its
  `snmp.trap.oid`. `SnmpNotification.ReceiveContext` is the arrival's, for the span that handles it to link to. An inform
  nobody acknowledged is sent with `error.type` `timeout`.
- **A TCP, TLS or DTLS session is a trace of its own**, `SNMP session_setup`, which every operation that uses the session
  links to. Its source is apart, `Experimental.Fathom.Snmp.Core` (`FathomTracing.SessionsSourceName`), because what it says
  may still change: add it by name to see it. The two `snmp.session.*` metrics are on the ordinary meter.
- **Beneath an AgentX master's server span is a client span per PDU it asked a subagent**, and a subagent answers each as
  a server span of its own. `fathom.agentx.opened` on a subagent that keeps reconnecting keeps rising.
- **Durations are in seconds and include failures.** `fathom.poll.duration` counts every tick and
  `snmp.client.operation.duration` every operation; a failed one carries `error.type`, so the failures are that histogram's
  count where the tag is present. There is no separate counter.
- **`error.type` is a short word where there is one**: `timeout`, `circuit_open`, `send_failed`, `overloaded`,
  `auth_failed`, or the agent's error-status (`noAccess`). Anything else is the exception's full type name. A failed span
  carries the same tag, and the exception's message as its status.
- **Metrics leave the device out.** A series per device is more than a large estate's exporter keeps: OpenTelemetry's .NET
  SDK folds a metric's series past 2,000 into one by default. Set [`Telemetry: { PerDevice: true }`](config-file.md#telemetry)
  to tag `fathom.poll.duration` with `fathom.node`, and `snmp.client.operation.duration` and `snmp.client.retransmits` with
  `server.address` and `server.port`. The spans, the log events and `FathomHost.Status` name the device either way.
- **Every poll tick is a trace of its own**, with each operation it asked for beneath it. It never joins the trace of the request
  or the reload that started the poll.

Every name, and every tag, is a constant of `FathomTelemetryNames` (`PollDuration`, `SpanPoll`, `TagNode`…), and AgentX's
of `SnmpAgentXTelemetryNames`, so a view or
an alert written in code names them. What SNMP defines is named `snmp.*`, what Fathom adds `fathom.*`, on metrics and spans
alike; `error.type`, `server.address`, `server.port` and `network.transport` are the semantic conventions' own. In process, `FathomHost.Status` is the same state
folded up the tree. See [Scale an environment](../how-to/scale-an-environment.md).

`fathom` sends all of it when `OTEL_EXPORTER_OTLP_ENDPOINT` names a collector:
[Use the CLI](../how-to/cli.md#send-telemetry-to-a-collector). The PowerShell module carries no exporter: a session holds one
version of an assembly, and every OpenTelemetry release has the same assembly version, so a second module's copy could not
be told from the module's own. An exporter the session loads itself hears the module by the same wildcard.

## Next

- [Errors](errors.md): what is thrown.
- [Troubleshoot](../how-to/troubleshoot.md).
