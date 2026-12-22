// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Every name the SDK's telemetry uses</b>, so a view, an alert or a dashboard written in code names them rather
/// than retyping them: the instruments and spans of <c>Fathom.Snmp.Core</c>, <c>Fathom.Snmp.Hosting</c>,
/// <c>Fathom.Snmp.Environment</c> and <c>Fathom.Snmp.Mib.Runtime</c>, each package's meter and source being named after it, and the tags on both. A
/// conformance test holds what the meters create to these.
/// </summary>
/// <remarks>
/// A tag is the same name on a metric and a span: <see cref="TagNode"/> is <c>fathom.node</c> on a poll's duration and
/// on its span alike. Fathom's own tags carry its namespace, as OpenTelemetry's naming guidance asks of a library's
/// attributes, so a backend that also holds another library's <c>target</c> keeps them apart; what the
/// protocol itself defines carries <c>snmp</c>, and the semantic conventions' own (<see cref="TagErrorType"/>,
/// <see cref="TagServerAddress"/>, <see cref="TagServerPort"/>, <see cref="TagNetworkTransport"/>) are theirs.
/// </remarks>
public static class FathomTelemetryNames
{
    /// <summary>Every source and every meter of the SDK, as an exporter's wildcard: <c>AddSource(FathomTelemetryNames.All)</c>, <c>AddMeter(FathomTelemetryNames.All)</c>.</summary>
    public const string All = "Fathom.Snmp.*";

    /// <summary>How long an operation on a target took, in seconds: a GET, a SET, a whole walk, by operation, version, transport, and error type when it failed (a histogram). Its count is the operations asked for.</summary>
    public const string ClientOperationDuration = "snmp.client.operation.duration";

    /// <summary>Requests sent again because a target did not answer (a counter).</summary>
    public const string ClientRetransmits = "snmp.client.retransmits";

    /// <summary>How long an agent here took to answer a request, in seconds, by operation, version, transport, and error type when it answered an error-status or failed (a histogram). Its count is the requests answered.</summary>
    public const string ServerOperationDuration = "snmp.server.operation.duration";

    /// <summary>Messages a listener or a receiver here did not take, by transport and why: <c>undecodable</c>, <c>declined</c> (a community the agent does not accept), <c>below_level</c>, <c>no_engine</c>, or the usmStats counter (a counter).</summary>
    public const string ServerRejected = "snmp.server.rejected";

    /// <summary>Notifications sent, by kind, version, transport, and error type when one was not sent or an inform not acknowledged (a counter).</summary>
    public const string NotificationSent = "snmp.notification.sent";

    /// <summary>Notifications received, by kind, version and transport (a counter).</summary>
    public const string NotificationReceived = "snmp.notification.received";

    /// <summary>Notifications received and then lost to a full buffer, under a policy that drops (a counter).</summary>
    public const string NotificationDropped = "snmp.notification.dropped";

    /// <summary>TCP, TLS and DTLS sessions open now, by transport and role (an up-down counter).</summary>
    public const string SessionActive = "snmp.session.active";

    /// <summary>How long setting a session up took, in seconds, by transport, role, and error type when it failed (a histogram).</summary>
    public const string SessionSetupDuration = "snmp.session.setup.duration";

    /// <summary>Requests waiting for their answer, or for a permit to be sent (an up-down counter).</summary>
    public const string ClientActiveRequests = "snmp.client.active_requests";

    /// <summary>How long a poll tick's read took, in seconds, by error type when it failed (a histogram): its count is the ticks taken.</summary>
    public const string PollDuration = "fathom.poll.duration";

    /// <summary>How long composing the tree again took, in seconds, by error type when it was refused (a histogram).</summary>
    public const string ReconcileDuration = "fathom.reconcile.duration";

    /// <summary>Samples handed to a sink, by sink (a counter).</summary>
    public const string SinkSamples = "fathom.sink.samples";

    /// <summary>Sinks that ended in failure, by sink and error type (a counter).</summary>
    public const string SinkFailures = "fathom.sink.failures";

    /// <summary>How long resolving a discovered name took, in seconds, by error type when it failed (a histogram).</summary>
    public const string DiscoveryDuration = "fathom.discovery.duration";

    /// <summary>How long taking a changed configuration took, in seconds, by error type when it was refused (a histogram).</summary>
    public const string ConfigurationReloadDuration = "fathom.configuration.reload.duration";

    /// <summary>How long reading and resolving a set of MIB modules took, in seconds (a histogram).</summary>
    public const string MibImportDuration = "fathom.mib.import.duration";

    /// <summary>How long compiling a MIB file into an assembly of its types took, in seconds, by error type when it failed (a histogram).</summary>
    public const string MibCompileDuration = "fathom.mib.compile.duration";

    /// <summary>UDP datagrams the host received and could not deliver (a gauge).</summary>
    public const string HostUdpUndelivered = "fathom.host.udp.undelivered";

    /// <summary>The usmStats counters (RFC 3414 §5), by agent and counter.</summary>
    public const string UsmStats = "snmp.usm.stats";

    /// <summary>snmpEngineBoots as an engine last persisted it, by agent.</summary>
    public const string EngineBoots = "snmp.engine.boots";

    /// <summary>Readers attached to the data plane (an up-down counter).</summary>
    public const string PlaneReaders = "fathom.plane.readers";

    /// <summary>Samples the data plane's readers dropped because they fell behind (a counter).</summary>
    public const string PlaneDropped = "fathom.plane.dropped";

    /// <summary>Targets the environment holds (an up-down counter).</summary>
    public const string Targets = "fathom.targets";

    /// <summary>A poll tick: a trace of its own, whatever was running when the poll was started.</summary>
    public const string SpanPoll = "fathom.poll";

    /// <summary>Asking every device what it is.</summary>
    public const string SpanIdentify = "fathom.identify";

    /// <summary>Following the neighbour sources out from their seeds.</summary>
    public const string SpanExplore = "fathom.explore";

    /// <summary>Composing the tree again, from a changed configuration or something learned.</summary>
    public const string SpanReconcile = "fathom.reconcile";

    /// <summary>Resolving one discovered name.</summary>
    public const string SpanDiscovery = "fathom.discovery";

    /// <summary>Taking, or refusing, a changed configuration.</summary>
    public const string SpanConfigurationReload = "fathom.configuration.reload";

    /// <summary>Reading and resolving a set of MIB modules.</summary>
    public const string SpanMibImport = "fathom.mib.import";

    /// <summary>Compiling one MIB file into an assembly of its types: parsed, generated, compiled, audited and signed.</summary>
    public const string SpanMibCompile = "fathom.mib.compile";

    /// <summary>A GET, however many requests it was split into (a client span, as the next five are).</summary>
    public const string SpanGet = "SNMP get";

    /// <summary>A GETNEXT.</summary>
    public const string SpanGetNext = "SNMP get_next";

    /// <summary>A GETBULK.</summary>
    public const string SpanGetBulk = "SNMP get_bulk";

    /// <summary>A SET.</summary>
    public const string SpanSet = "SNMP set";

    /// <summary>A whole walk, every round trip of it.</summary>
    public const string SpanWalk = "SNMP walk";

    /// <summary>Learning a v3 agent's engine (RFC 3414 §4), beneath the operation that needed it.</summary>
    public const string SpanDiscover = "SNMP discover";

    /// <summary>A trap: sent (a producer span) or received (a consumer span, a trace of its own).</summary>
    public const string SpanTrap = "SNMP trap";

    /// <summary>An inform: sent and waited on (a producer span), or received (a consumer span).</summary>
    public const string SpanInform = "SNMP inform";

    /// <summary>A TCP, TLS or DTLS session being set up, on <see cref="FathomTracing.SessionsSourceName"/>: a trace of its own that the operations using the session link to.</summary>
    public const string SpanSessionSetup = "SNMP session_setup";

    /// <summary>The event on an operation's span when its request was sent again.</summary>
    public const string EventRetransmit = "snmp.retransmit";

    /// <summary>The node that polled: always on its span, and on the metric when the configuration's <c>Telemetry:PerDevice</c> asks for it.</summary>
    public const string TagNode = "fathom.node";

    /// <summary>The tick's number, on its span.</summary>
    public const string TagTick = "fathom.tick";

    /// <summary>The sink a sample was handed to, by its name in the configuration.</summary>
    public const string TagSink = "fathom.sink";

    /// <summary>The name discovery resolved, on its span.</summary>
    public const string TagService = "fathom.service";

    /// <summary>How many devices the tree asked, or holds, on a span.</summary>
    public const string TagTargets = "fathom.targets";

    /// <summary>How many devices said what they are, on an identification's span.</summary>
    public const string TagIdentified = "fathom.identified";

    /// <summary>The file a compile read, by its name without its folder, on its span.</summary>
    public const string TagMibSource = "fathom.mib.source";

    /// <summary>How many modules an import read or a compile typed, on its span.</summary>
    public const string TagMibModules = "fathom.mib.modules";

    /// <summary>How many objects an import resolved, on its span.</summary>
    public const string TagMibObjects = "fathom.mib.objects";

    /// <summary>How many errors an import reported, on its span: a module skipped is a diagnostic, not a failed import.</summary>
    public const string TagMibErrors = "fathom.mib.errors";

    /// <summary>The target an operation asked, by its name, on its span.</summary>
    public const string TagTarget = "fathom.target";

    /// <summary>The operation, on its duration: <c>get</c>, <c>get_next</c>, <c>get_bulk</c>, <c>set</c>, <c>walk</c> or <c>discover</c>, as its span is named, and <c>trap</c> or <c>inform</c> for a notification.</summary>
    public const string TagOperation = "snmp.operation";

    /// <summary>The SNMP version spoken: <c>1</c>, <c>2c</c> or <c>3</c>.</summary>
    public const string TagVersion = "snmp.version";

    /// <summary>How many requests an operation took, on its span, retransmits aside.</summary>
    public const string TagRequests = "snmp.requests";

    /// <summary>Which retransmit it was, from 1, on its event.</summary>
    public const string TagAttempt = "snmp.retransmit.attempt";

    /// <summary>A notification's identity (<c>snmpTrapOID.0</c>), on its span.</summary>
    public const string TagTrapOid = "snmp.trap.oid";

    /// <summary>What a session is: <c>tcp</c>, <c>tls</c> or <c>dtls</c>.</summary>
    public const string TagSessionTransport = "snmp.session.transport";

    /// <summary>Which end of a session this is: <c>client</c>, which opened it, or <c>server</c>.</summary>
    public const string TagSessionRole = "snmp.session.role";

    /// <summary>Who asked an agent, or sent a notification (the semantic conventions' <c>client.address</c>): on a span only, since who asks is not this side's to bound.</summary>
    public const string TagClientAddress = "client.address";

    /// <summary>The port it was asked from (<c>client.port</c>), on a span only.</summary>
    public const string TagClientPort = "client.port";

    /// <summary>What carried it (the semantic conventions' <c>network.transport</c>): <c>udp</c> or <c>tcp</c>.</summary>
    public const string TagNetworkTransport = "network.transport";

    /// <summary>The agent a usmStats counter or an engine's boots belong to.</summary>
    public const string TagAgent = "fathom.agent";

    /// <summary>Which usmStats counter (RFC 3414 §5): <c>usmStatsWrongDigests</c>….</summary>
    public const string TagUsmCounter = "snmp.usm.counter";

    /// <summary>What the failure is called (the semantic conventions' <c>error.type</c>): <see cref="FathomErrorType.Of"/>.</summary>
    public const string TagErrorType = "error.type";

    /// <summary>The agent's address (the semantic conventions' <c>server.address</c>): always on a span, and on a metric when the configuration's <c>Telemetry:PerDevice</c> asks for it, as the port is.</summary>
    public const string TagServerAddress = "server.address";

    /// <summary>The agent's port (the semantic conventions' <c>server.port</c>).</summary>
    public const string TagServerPort = "server.port";
}
