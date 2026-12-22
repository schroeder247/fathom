// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// What a v3 exchange has to say for itself. Source-generated, and deliberately naming only endpoints,
/// counters and PDU types — never a passphrase, a localized key or an engine's secret state.
/// </summary>
internal static partial class V3Log
{
    [LoggerMessage(EventId = 1100, Level = LogLevel.Debug, Message = "{Operation} to {EndPoint}: {Count} varbind(s), request-id {RequestId}")]
    public static partial void OperationStarted(this ILogger logger, PduType operation, IPEndPoint endPoint, int count, int requestId);

    [LoggerMessage(EventId = 1101, Level = LogLevel.Debug, Message = "{Operation} from {EndPoint} completed: {Count} varbind(s), request-id {RequestId}")]
    public static partial void OperationCompleted(this ILogger logger, PduType operation, IPEndPoint endPoint, int count, int requestId);

    [LoggerMessage(EventId = 1102, Level = LogLevel.Warning, Message = "{Operation} to {EndPoint} returned error-status {ErrorStatus} at index {ErrorIndex} (request-id {RequestId})")]
    public static partial void OperationError(this ILogger logger, PduType operation, IPEndPoint endPoint, SnmpErrorStatus errorStatus, int errorIndex, int requestId);

    [LoggerMessage(EventId = 1107, Level = LogLevel.Information, Message = "{Operation} to {EndPoint} answered tooBig for {Count} varbind(s) (max-repetitions {MaxRepetitions}); asking again for less")]
    public static partial void OperationSplit(this ILogger logger, PduType operation, IPEndPoint endPoint, int count, int maxRepetitions);

    [LoggerMessage(EventId = 1104, Level = LogLevel.Debug, Message = "USM engine discovered at {EndPoint}: engineId {EngineId}, boots {Boots}, time {Time}")]
    public static partial void V3Discovered(this ILogger logger, IPEndPoint endPoint, string engineId, int boots, int time);

    [LoggerMessage(EventId = 1111, Level = LogLevel.Debug, Message = "Context engine discovered at {EndPoint} (RFC 5343): {EngineId}")]
    public static partial void ContextEngineDiscovered(this ILogger logger, IPEndPoint endPoint, string engineId);

    [LoggerMessage(EventId = 1105, Level = LogLevel.Debug, Message = "USM time-sync (Report) with {EndPoint}; rediscovering engine boots/time")]
    public static partial void V3TimeResync(this ILogger logger, IPEndPoint endPoint);

    [LoggerMessage(EventId = 1106, Level = LogLevel.Warning, Message = "USM authentication failed for reply from {EndPoint}")]
    public static partial void V3AuthFailed(this ILogger logger, IPEndPoint endPoint);

    [LoggerMessage(EventId = 1103, Level = LogLevel.Debug, Message = "{Operation} to {EndPoint} timed out; retransmitting ({Attempt} of {Retries}), message-id {MessageId}")]
    public static partial void Retransmitting(this ILogger logger, PduType operation, IPEndPoint endPoint, int attempt, int retries, int messageId);

    [LoggerMessage(EventId = 1110, Level = LogLevel.Warning, Message = "USM engine at {EndPoint} reports boots {Boots}, time {Time}, behind the boots {KnownBoots}, time {KnownTime} already seen: it restarted without keeping snmpEngineBoots, or the Report is a replay; discovering it again")]
    public static partial void V3ClockWentBackwards(this ILogger logger, IPEndPoint endPoint, int boots, int time, int knownBoots, int knownTime);

    [LoggerMessage(EventId = 1108, Level = LogLevel.Trace, Message = "{EndPoint}: {Oid} = {Value}")]
    public static partial void VarbindReceived(this ILogger logger, IPEndPoint endPoint, string oid, SnmpValue value);

    [LoggerMessage(EventId = 1501, Level = LogLevel.Warning, Message = "Inform to {EndPoint} was never acknowledged after {Attempts} attempt(s); the manager may not have it")]
    public static partial void InformUnacknowledged(this ILogger logger, IPEndPoint endPoint, int attempts);
}
