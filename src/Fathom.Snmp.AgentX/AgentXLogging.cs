// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// AgentX's events, the 18xx block: 1800–1849 the master (its listeners, the sessions and what they register, the
/// requests it dispatches to them), 1850 on the subagent.
/// </summary>
internal static partial class AgentXLog
{
    /// <summary>The category the master logs under.</summary>
    public const string MasterCategory = "Fathom.AgentX.Master";

    /// <summary>The category a subagent logs under, by its name.</summary>
    public static string SubagentCategory(string name) => $"Fathom.AgentX.Subagent.{name}";

    [LoggerMessage(EventId = 1800, Level = LogLevel.Information, Message = "AgentX master for agent '{Agent}' listening on {Endpoint}")]
    public static partial void Listening(this ILogger logger, string agent, string endpoint);

    [LoggerMessage(EventId = 1801, Level = LogLevel.Warning,
        Message = "AgentX master listening on {Endpoint}, which other hosts can reach: AgentX authenticates no one (RFC 2741 §9), so anything that connects may register subtrees and answer for them. Listen on a Unix socket or loopback, or put the port behind a firewall")]
    public static partial void ListeningBeyondHost(this ILogger logger, string endpoint);

    [LoggerMessage(EventId = 1802, Level = LogLevel.Information, Message = "AgentX session {Session} opened from {Remote}: '{Description}' ({ObjectId})")]
    public static partial void SessionOpened(this ILogger logger, uint session, string remote, string description, string objectId);

    [LoggerMessage(EventId = 1803, Level = LogLevel.Information, Message = "AgentX session {Session} ('{Description}') closed ({Reason}); its {Registrations} registration(s) are withdrawn")]
    public static partial void SessionClosed(this ILogger logger, uint session, string description, string reason, int registrations);

    [LoggerMessage(EventId = 1804, Level = LogLevel.Information, Message = "AgentX session {Session} registered {Subtree} in context '{Context}' at priority {Priority}")]
    public static partial void Registered(this ILogger logger, uint session, string subtree, string context, int priority);

    [LoggerMessage(EventId = 1805, Level = LogLevel.Warning, Message = "AgentX session {Session} was refused {Subtree} in context '{Context}' at priority {Priority}: {Error}")]
    public static partial void RegisterRefused(this ILogger logger, uint session, string subtree, string context, int priority, string error);

    [LoggerMessage(EventId = 1806, Level = LogLevel.Debug, Message = "AgentX session {Session} unregistered {Subtree} in context '{Context}'")]
    public static partial void Unregistered(this ILogger logger, uint session, string subtree, string context);

    [LoggerMessage(EventId = 1807, Level = LogLevel.Warning, Message = "A {PduType} from {Remote} could not be parsed and was answered parseError: {Reason}")]
    public static partial void Unparsable(this ILogger logger, AgentXPduType pduType, string remote, string reason);

    [LoggerMessage(EventId = 1808, Level = LogLevel.Warning, Message = "The AgentX connection with {Remote} is closed: its stream cannot be framed past {Reason}")]
    public static partial void Unframeable(this ILogger logger, string remote, string reason);

    [LoggerMessage(EventId = 1809, Level = LogLevel.Warning, Message = "AgentX session {Session} ('{Description}') did not answer a {PduType} within {Timeout}; that part of the request is answered genErr")]
    public static partial void TimedOut(this ILogger logger, uint session, string description, AgentXPduType pduType, TimeSpan timeout);

    [LoggerMessage(EventId = 1810, Level = LogLevel.Warning, Message = "AgentX session {Session} ('{Description}') missed {Count} requests in a row and is closed as unable to respond (RFC 2741 §7.2.5.1)")]
    public static partial void Unresponsive(this ILogger logger, uint session, string description, int count);

    [LoggerMessage(EventId = 1811, Level = LogLevel.Warning, Message = "A notification from AgentX session {Session} was refused: {Reason}")]
    public static partial void NotifyRefused(this ILogger logger, uint session, string reason);

    [LoggerMessage(EventId = 1812, Level = LogLevel.Debug, Message = "AgentX session {Session} sent notification {TrapOid}")]
    public static partial void Notified(this ILogger logger, uint session, string trapOid);

    [LoggerMessage(EventId = 1813, Level = LogLevel.Warning, Message = "A subagent's notification {TrapOid} could not be sent on to '{Target}'")]
    public static partial void ForwardFailed(this ILogger logger, Exception failure, string trapOid, string target);

    [LoggerMessage(EventId = 1814, Level = LogLevel.Error, Message = "The AgentX listener on {Endpoint} could not accept a connection; it backs off and goes on accepting")]
    public static partial void AcceptFailed(this ILogger logger, Exception failure, string endpoint);

    [LoggerMessage(EventId = 1815, Level = LogLevel.Warning, Message = "A SET committed in part could not be wholly undone ({Status}); the objects it reached may hold the values it wrote")]
    public static partial void UndoFailed(this ILogger logger, string status);

    [LoggerMessage(EventId = 1816, Level = LogLevel.Warning, Message = "AgentX session {Session} sent a {PduType}, which only a master sends; answered processingError")]
    public static partial void WrongDirection(this ILogger logger, uint session, AgentXPduType pduType);

    [LoggerMessage(EventId = 1817, Level = LogLevel.Information, Message = "AgentX session {Session} ('{Description}') closed by a manager through agentxSessionAdminStatus")]
    public static partial void ClosedByManager(this ILogger logger, uint session, string description);

    [LoggerMessage(EventId = 1818, Level = LogLevel.Error, Message = "Handling a {PduType} from AgentX session {Session} failed; answered processingError")]
    public static partial void ProcessingFailed(this ILogger logger, Exception failure, AgentXPduType pduType, uint session);

    [LoggerMessage(EventId = 1819, Level = LogLevel.Warning, Message = "The AgentX master refused {Remote}: {Reason}")]
    public static partial void ConnectionRefused(this ILogger logger, string remote, string reason);

    [LoggerMessage(EventId = 1820, Level = LogLevel.Information, Message = "AgentX follows the changed config: {Subject} {What}")]
    public static partial void Followed(this ILogger logger, string subject, string what);

    [LoggerMessage(EventId = 1821, Level = LogLevel.Warning, Message = "AgentX could not follow the changed config for {Subject}, which stays as it was: {Reason}")]
    public static partial void NotFollowed(this ILogger logger, Exception? failure, string subject, string reason);

    [LoggerMessage(EventId = 1850, Level = LogLevel.Information, Message = "Subagent '{Name}' opened session {Session} with the master at {Master} and registered {Registered} of {Subtrees} subtree(s)")]
    public static partial void SubagentOpened(this ILogger logger, string name, uint session, string master, int registered, int subtrees);

    [LoggerMessage(EventId = 1851, Level = LogLevel.Warning, Message = "Subagent '{Name}': the master refused {Subtree} in context '{Context}' at priority {Priority}: {Error}")]
    public static partial void SubagentRefused(this ILogger logger, string name, string subtree, string context, int priority, string error);

    [LoggerMessage(EventId = 1852, Level = LogLevel.Warning, Message = "Subagent '{Name}' is not connected to the master at {Master}; trying again in {Delay}")]
    public static partial void SubagentDisconnected(this ILogger logger, Exception? failure, string name, string master, TimeSpan delay);

    [LoggerMessage(EventId = 1853, Level = LogLevel.Error, Message = "Subagent '{Name}': the agent failed answering a {PduType}; answered genErr")]
    public static partial void SubagentAnswerFailed(this ILogger logger, Exception failure, string name, AgentXPduType pduType);

    [LoggerMessage(EventId = 1854, Level = LogLevel.Information, Message = "Subagent '{Name}': the master closed session {Session} ({Reason})")]
    public static partial void SubagentClosedByMaster(this ILogger logger, string name, uint session, string reason);

    [LoggerMessage(EventId = 1855, Level = LogLevel.Warning, Message = "Subagent '{Name}': the master refused a notification ({Error})")]
    public static partial void SubagentNotifyRefused(this ILogger logger, string name, string error);

    [LoggerMessage(EventId = 1856, Level = LogLevel.Warning, Message = "Subagent '{Name}' was refused by the master at {Master} ({Error}) and will try again")]
    public static partial void SubagentOpenRefused(this ILogger logger, string name, string master, string error);
}
