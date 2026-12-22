// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What a failure is called on a metric and a span</b>: the value of the semantic conventions' <c>error.type</c>.
/// A failure SNMP or the SDK has a word for is that word, the agent's error-status by its RFC 3416 name; any other is
/// its exception's full type name, as the conventions ask. Never the message, which names devices and has no bound.
/// </summary>
public static class FathomErrorType
{
    /// <summary>The target did not answer, or its deadline passed first.</summary>
    public const string Timeout = "timeout";

    /// <summary>The target's circuit breaker is open: nothing was sent.</summary>
    public const string CircuitOpen = "circuit_open";

    /// <summary>This host could not send the request.</summary>
    public const string SendFailed = "send_failed";

    /// <summary>An in-flight or rate bound refused the request: nothing was sent.</summary>
    public const string Overloaded = "overloaded";

    /// <summary>A v3 agent refused the credentials, or its answer did not authenticate.</summary>
    public const string AuthFailed = "auth_failed";

    /// <summary>The word for a failure.</summary>
    /// <param name="failure">What went wrong.</param>
    public static string Of(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure switch
        {
            SnmpUnreachableException { Reason: SnmpUnreachableReason.CircuitOpen } => CircuitOpen,
            SnmpUnreachableException { Reason: SnmpUnreachableReason.SendFailed } => SendFailed,
            SnmpUnreachableException or TimeoutException => Timeout,
            SnmpOverloadedException => Overloaded,
            SnmpAuthenticationException => AuthFailed,
            SnmpErrorException { ErrorStatus: not SnmpErrorStatus.NoError } refused => refused.ErrorStatus.RfcName,
            _ => failure.GetType().FullName ?? failure.GetType().Name,
        };
    }
}
