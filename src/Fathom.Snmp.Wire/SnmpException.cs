// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom.Snmp;

/// <summary>
/// The base of Fathom's protocol exceptions — one type to catch for "the SNMP exchange itself failed"
/// (<c>SnmpErrorException</c> for an agent-reported error-status, <c>SnmpAuthenticationException</c>
/// for a v3 security failure, <see cref="SnmpUnreachableException"/> for a target whose circuit is open).
/// Timeouts deliberately stay <see cref="TimeoutException"/> for BCL affinity, so the full "expected target
/// failure" filter is <c>ex is TimeoutException or SnmpException</c>.
/// </summary>
public abstract class SnmpException : Exception
{
    /// <summary>Initializes the exception.</summary>
    protected SnmpException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    protected SnmpException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    protected SnmpException(string? message, Exception? innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when a target's circuit breaker is open: the SDK declined to send, because this endpoint has been
/// failing. It is not a <see cref="TimeoutException"/> — nothing waited, and nothing was sent — but it means
/// the same thing to a caller, so it belongs in the <see cref="SnmpException"/> hierarchy every "this target
/// is not answering" filter already catches. Polly's own <c>BrokenCircuitException</c> is the inner exception
/// for anyone who wants to look.
/// </summary>
public sealed class SnmpUnreachableException : SnmpException
{
    /// <summary>Initializes the exception.</summary>
    public SnmpUnreachableException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    public SnmpUnreachableException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpUnreachableException(string? message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>Create an unreachable-target failure naming the endpoint whose circuit is open.</summary>
    /// <param name="endPoint">The endpoint the SDK declined to send to.</param>
    /// <param name="innerException">The circuit-breaker exception that caused it.</param>
    public SnmpUnreachableException(System.Net.IPEndPoint endPoint, Exception? innerException)
        : base($"the circuit for {endPoint} is open — not sending", innerException)
        => EndPoint = endPoint;

    /// <summary>The endpoint whose circuit is open, when known.</summary>
    public System.Net.IPEndPoint? EndPoint { get; }
}

/// <summary>
/// Thrown when an in-flight bound refused the request: the SDK declined to send, because this process (or
/// this target's share of it) already has as much outstanding as it is allowed. Nothing was sent and nothing
/// waited past the queue, so it is not a <see cref="TimeoutException"/> — but it means the same thing to a
/// caller, which is why it belongs in the <see cref="SnmpException"/> hierarchy.
/// <para>
/// <b>The hierarchy is the whole point of the type.</b> The limiter is
/// <c>System.Threading.RateLimiting</c>'s, and its own <c>RateLimiterRejectedException</c> is neither a
/// <see cref="TimeoutException"/> nor an <see cref="SnmpException"/> — so raw, it would escape all eleven
/// "this target is not answering" filters across <c>Fathom.Mib</c>, <c>Fathom.Snmp.Cli</c> and
/// <c>Fathom.Snmp.PowerShell</c> and take a whole wide read down with it. That is the precise failure the bound
/// exists to prevent, re-introduced by adding the bound, and invisible until an environment is large enough to
/// reach it. It is the same trap <see cref="SnmpUnreachableException"/> exists for, and the same answer:
/// translate at the seam, into Fathom's own vocabulary. Being an <see cref="SnmpException"/> also makes
/// <c>FathomMetrics.ClassifyError</c> classify it as <c>overloaded</c> with no further wiring.
/// </para>
/// </summary>
public sealed class SnmpOverloadedException : SnmpException
{
    /// <summary>Initializes the exception.</summary>
    public SnmpOverloadedException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    public SnmpOverloadedException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpOverloadedException(string? message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>Create an overload failure naming the limit that refused and the endpoint it refused for.</summary>
    /// <param name="limit">Which bound refused — <see cref="InFlightLimit"/> or <see cref="PerTargetLimit"/>.</param>
    /// <param name="endPoint">The endpoint the request was for, when it is known.</param>
    /// <param name="retryAfter">How long the limiter suggests waiting, when it says.</param>
    public SnmpOverloadedException(string limit, System.Net.IPEndPoint? endPoint, TimeSpan? retryAfter = null)
        : base(Describe(limit, endPoint))
    {
        Limit = limit;
        EndPoint = endPoint;
        RetryAfter = retryAfter;
    }

    /// <summary>Which bound refused the request — <see cref="InFlightLimit"/> or <see cref="PerTargetLimit"/>.</summary>
    public string? Limit { get; }

    /// <summary>The endpoint the refused request was for, when known.</summary>
    public System.Net.IPEndPoint? EndPoint { get; }

    /// <summary>How long the limiter suggested waiting, when it said — the lease's <c>RetryAfter</c> metadata.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>The <see cref="Limit"/> value for the process-wide in-flight bound (<c>transport: limits: inFlight:</c>).</summary>
    public const string InFlightLimit = "inFlight";

    /// <summary>The <see cref="Limit"/> value for a target's own bound (<c>transport: limits: perTarget:</c>).</summary>
    public const string PerTargetLimit = "perTarget";

    // The message names the key that raises it, because "overloaded" without the knob is a dead end for
    // whoever is reading the log at the time.
    private static string Describe(string limit, System.Net.IPEndPoint? endPoint) => limit switch
    {
        PerTargetLimit => $"too many SNMP exchanges already outstanding to {endPoint?.ToString() ?? "this target"}"
            + " — raise transport.limits.perTarget, or slow the caller",
        _ => "too many SNMP exchanges already outstanding in this process"
            + " — raise transport.limits.inFlight, or slow the caller",
    };
}

/// <summary>
/// RFC 3584 §4.3 — translating an SNMPv2 error-status into the SNMPv1 set, for a bilingual agent answering a
/// v1 manager.
/// <para>
/// RFC 1157 defines exactly six statuses (0–5). Everything above <c>genErr(5)</c> arrived with RFC 3416, so
/// answering a v1 request with <c>wrongType(7)</c>, <c>noAccess(6)</c> or <c>commitFailed(14)</c> sends a
/// number the manager's enumeration does not contain — it will render as garbage, or be dropped. RFC 3584
/// exists because an agent that speaks both must say the v1 thing to a v1 caller, and this is that table.
/// </para>
/// </summary>
public static class SnmpErrorStatus
{
    /// <summary>noError.</summary>
    public const int NoError = 0;
    /// <summary>tooBig — the response does not fit the requester's budget.</summary>
    public const int TooBig = 1;
    /// <summary>noSuchName — v1's single answer for "not there, or not yours".</summary>
    public const int NoSuchName = 2;
    /// <summary>badValue — v1's single answer for a value the object cannot take.</summary>
    public const int BadValue = 3;
    /// <summary>readOnly — reserved by RFC 1157; agents use noSuchName in practice.</summary>
    public const int ReadOnly = 4;
    /// <summary>genErr — the catch-all.</summary>
    public const int GenErr = 5;
    /// <summary>noAccess — RFC 3416; access control refused this binding. Not in v1's set.</summary>
    public const int NoAccess = 6;

    /// <summary>
    /// <c>authorizationError(16)</c> — RFC 3416 §4.2.5.1. The request was refused at the *configuration*
    /// level: the principal holds no view of this kind at all, as opposed to holding one that excludes the
    /// object. RFC 3413 §3.2(5) pairs it with error-index <b>0</b>, because no single binding is at fault.
    /// </summary>
    public const int AuthorizationError = 16;

    /// <summary>
    /// The error-status this PDU may legally carry at <paramref name="version"/> — the identity for v2c and
    /// v3, and the RFC 3584 §4.3 translation for v1.
    /// <para>
    /// Applied by the codec, on the way to the wire, so that <b>no agent implementation can emit a status
    /// its peer cannot name</b> — not this SDK's agents, not a decorator above them, not one a consumer
    /// writes. An agent decides in RFC 3416's vocabulary because that is the vocabulary it validates in;
    /// making each of them also remember the v1 dialect is how one of them eventually does not.
    /// </para>
    /// </summary>
    /// <param name="version">The version the message will be sent at.</param>
    /// <param name="pdu">The PDU as the agent produced it.</param>
    /// <returns>The same PDU, or one whose error-status has been translated.</returns>
    public static Pdu ForVersion(SnmpVersion version, Pdu pdu)
    {
        ArgumentNullException.ThrowIfNull(pdu);
        if (version != SnmpVersion.V1) return pdu;
        // The slot is only an error-status where the PDU type says it is: in a GETBULK it carries
        // non-repeaters (RFC 3416 §4.2.3), and translating that would corrupt the count. GETBULK inside a
        // v1 message is already illegal (RFC 3584 §4.1.1) — the channel refuses to build one — but a codec
        // handed one anyway must encode it faithfully or not at all, never quietly rewrite a field.
        if (pdu.Type is PduType.GetBulkRequest) return pdu;
        int legal = ToVersion1(pdu.ErrorStatus);
        return legal == pdu.ErrorStatus ? pdu : pdu with { ErrorStatus = legal };
    }

    /// <summary>
    /// The SNMPv1 equivalent of an SNMPv2 error-status, per RFC 3584 §4.3. Statuses 0–5 already exist in v1
    /// and pass through; the rest fold into <see cref="NoSuchName"/> (access and existence failures),
    /// <see cref="BadValue"/> (value failures), or <see cref="GenErr"/> (resource and commit failures).
    /// </summary>
    /// <param name="errorStatus">An RFC 3416 error-status.</param>
    /// <returns>The status to put on a v1 response.</returns>
    public static int ToVersion1(int errorStatus) => errorStatus switch
    {
        <= GenErr => errorStatus,                                    // 0–5 are RFC 1157's own set
        6 or 11 or 16 or 17 or 18 => NoSuchName,                     // noAccess, noCreation, authorizationError,
                                                                     // notWritable, inconsistentName
        7 or 8 or 9 or 10 or 12 => BadValue,                         // wrongType, wrongLength, wrongEncoding,
                                                                     // wrongValue, inconsistentValue
        _ => GenErr,                                                 // resourceUnavailable, commitFailed, undoFailed
    };
}

/// <summary>
/// Thrown when a peer's answer does not conform to the protocol — most usefully, a GET or SET response whose
/// variable bindings do not correspond to the request's (RFC 3416 §4.2.1 / §4.2.5).
/// <para>
/// This is the failure that must not be silent. A non-corresponding response is not an error anywhere else:
/// the caller indexes <c>result[0]</c> believing it is the first object it asked for and gets whatever the
/// peer sent. Under v1/v2c an on-path attacker can substitute freely, and a broken agent that omits the
/// objects it does not implement — rather than answering with an exception value — produces the same silent
/// misread. Refusing the answer degrades toward "no answer", never toward "a wrong answer".
/// </para>
/// </summary>
public sealed class SnmpProtocolException : SnmpException
{
    /// <summary>Initializes the exception.</summary>
    public SnmpProtocolException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    public SnmpProtocolException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpProtocolException(string? message, Exception? innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when a message is larger than the path will carry: this host refused to send it as one datagram
/// (the socket's <c>SocketError.MessageSize</c>). Nothing was sent, so nothing was waited for, and the target
/// is not at fault.
/// <para>
/// It is the local twin of the agent's <c>tooBig</c>, and a GET treats it the same way — it asks again for
/// less. What reaches a caller is the request that cannot be made smaller: one binding, or a SET, which RFC
/// 3416 §4.2.5 makes all or nothing. Translated at the socket because a raw <c>SocketException</c> is outside
/// every "this exchange failed" filter in the SDK and in the shell, so one oversized read ended a whole run.
/// </para>
/// </summary>
public sealed class SnmpMessageSizeException : SnmpException
{
    /// <summary>Initializes the exception.</summary>
    public SnmpMessageSizeException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    public SnmpMessageSizeException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpMessageSizeException(string? message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>Create a size failure naming the message's size and where it was going.</summary>
    /// <param name="size">The encoded message, in bytes.</param>
    /// <param name="endPoint">Where it was to be sent.</param>
    /// <param name="innerException">The socket's own refusal.</param>
    public SnmpMessageSizeException(int size, System.Net.EndPoint endPoint, Exception? innerException)
        : base($"a {size}-byte message to {endPoint} is larger than this host will send in one datagram", innerException)
    {
        Size = size;
        EndPoint = endPoint;
    }

    /// <summary>The encoded message that could not be sent, in bytes; 0 when not known.</summary>
    public int Size { get; }

    /// <summary>Where it was to be sent, when known.</summary>
    public System.Net.EndPoint? EndPoint { get; }
}

/// <summary>Thrown when an agent returns a Response PDU with a non-zero error-status.</summary>
public sealed class SnmpErrorException : SnmpException
{
    /// <summary>Create an SNMP error from an agent's error-status and index.</summary>
    public SnmpErrorException(int errorStatus, int errorIndex)
        : base($"agent returned error-status {errorStatus} ({DescribeStatus(errorStatus)}) at index {errorIndex}")
    {
        ErrorStatus = errorStatus;
        ErrorIndex = errorIndex;
    }

    /// <summary>Initializes the exception.</summary>
    public SnmpErrorException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    public SnmpErrorException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpErrorException(string? message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>The SNMP error-status code (RFC 3416).</summary>
    public int ErrorStatus { get; }
    /// <summary>The 1-based index of the offending varbind, or 0.</summary>
    public int ErrorIndex { get; }

    private static string DescribeStatus(int status) => status switch
    {
        1 => "tooBig",
        2 => "noSuchName",
        3 => "badValue",
        4 => "readOnly",
        5 => "genErr",
        6 => "noAccess",
        7 => "wrongType",
        8 => "wrongLength",
        9 => "wrongEncoding",
        10 => "wrongValue",
        11 => "noCreation",
        12 => "inconsistentValue",
        13 => "resourceUnavailable",
        14 => "commitFailed",
        15 => "undoFailed",
        16 => "authorizationError",
        17 => "notWritable",
        18 => "inconsistentName",
        _ => "unknown",
    };
}
