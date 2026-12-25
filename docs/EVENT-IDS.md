# Event ids

Generated from every `[LoggerMessage]` in Fathom.Snmp.AgentX, Fathom.Snmp.Analysis, Fathom.Snmp.Core, Fathom.Snmp.Dtls, Fathom.Snmp.Hosting, Fathom.Snmp.Wire: the projects under `src/` that declare one. `DesignConformanceTests.The_event_id_catalogue_is_generated_from_the_attributes` renders this table from the attributes and diffs it against this file, so the catalogue cannot rot (general VIII.1). Blocks are an id's hundreds (10xx, 11xx, 13xx, 14xx, 15xx, 16xx, 18xx, 20xx). The diagnostics page (`docfx/articles/reference/diagnostics.md`) shows these rows block by block and says what each block is for; `DesignConformanceTests.The_diagnostics_page_shows_the_catalogue_block_by_block` diffs its tables the same way.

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
| Fathom.Snmp.Analysis | 1400 | None | `FathomSpikeSink.Spike` | `spike: {Series} = {Value} {Unit} (score {Score:0.##}, p = {PValue:0.####}) at {At}` |
| Fathom.Snmp.Core | 1501 | Warning | `V3Log.InformUnacknowledged` | `Inform to {EndPoint} was never acknowledged after {Attempts} attempt(s); the manager may not have it` |
| Fathom.Snmp.Core | 1502 | Warning | `NotificationLog.NotificationUndecodable` | `A datagram from {Source} could not be decoded as a notification and was dropped: {Reason}` |
| Fathom.Snmp.Core | 1503 | Debug | `NotificationLog.InformAcknowledged` | `An inform from {Source} (request-id {RequestId}) was acknowledged` |
| Fathom.Snmp.Core | 1504 | Warning | `NotificationLog.InformNotAcknowledged` | `An inform from {Source} could not be acknowledged; the sender will send it again` |
| Fathom.Snmp.Core | 1505 | Warning | `NotificationLog.NotificationDropped` | `A notification {TrapOid} from {Source} was dropped: the buffer was full under {Policy}` |
| Fathom.Snmp.Core | 1506 | Warning | `NotificationLog.NotificationRefused` | `An SNMPv3 message from {Source} was refused by USM and not delivered: {Reason}` |
| Fathom.Snmp.Core | 1507 | Information | `Log.Withheld` | `Notification {TrapOid} withheld from {Target}: {Reason} (RFC 3413 §3.3)` |
| Fathom.Snmp.Core | 1508 | Information | `Log.Filtered` | `Notification {TrapOid} not sent to {Target}: filter profile {Profile} does not hold {Object} (RFC 3413 §6)` |
| Fathom.Snmp.Core | 1509 | Error | `NotificationLog.ReceiverNotOpened` | `Receiver '{Receiver}', written into the running config, could not be opened: {Reason}` |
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
