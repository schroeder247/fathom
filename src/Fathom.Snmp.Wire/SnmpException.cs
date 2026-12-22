// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom.Snmp;

/// <summary>
/// The base of Fathom's protocol exceptions — one type to catch for "the SNMP exchange itself failed"
/// (<see cref="SnmpUnreachableException"/> for a target that could not be reached or did not answer,
/// <see cref="SnmpErrorException"/> for an agent-reported error-status, <see cref="SnmpProtocolException"/> for
/// an answer that is not the protocol's, <c>SnmpAuthenticationException</c> for a v3 security failure).
/// Everything a peer or the network can cause leaves as one of these — a timeout, an unroutable network and
/// an undecodable reply included — so the whole "expected target failure" filter is <c>catch (SnmpException)</c>.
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

    /// <summary>
    /// The name of the device the failed exchange was with, as its target says it (or its address when it has no
    /// name); <see langword="null"/> for a failure that is not about one device. Set where the channel meets the
    /// wire, so <c>catch (SnmpException failed)</c> can say which device without knowing which kind of failure it is.
    /// </summary>
    public string? Target { get; internal set; }

    /// <summary>
    /// Whether asking again later may well succeed with nothing changed: a device that did not answer, a limit that
    /// was full. <see langword="false"/> for what stays wrong until someone changes something: credentials, an
    /// object the device does not have, an error-status the agent returned.
    /// </summary>
    public virtual bool IsTransient => false;
}

/// <summary>
/// Why a target could not be reached — what <see cref="SnmpUnreachableException.Reason"/> says, so code
/// branches on a value rather than on which of the exception's other members happen to be set.
/// </summary>
public enum SnmpUnreachableReason
{
    /// <summary>
    /// The request was sent and nothing came back within the timeout, every retransmit included — the one
    /// failure signal RFC 3413 §3 gives a manager, and what an exception built with no other word means.
    /// </summary>
    NoAnswer,

    /// <summary>The target's circuit breaker is open: it has been failing, and nothing was sent.</summary>
    CircuitOpen,

    /// <summary>The target's deadline passed before an answer came, retransmits included.</summary>
    DeadlineExceeded,

    /// <summary>
    /// This host could not send the request: no route to the target's network or host, or the interface is
    /// down. The socket's own refusal is the inner exception.
    /// </summary>
    SendFailed,
}

/// <summary>
/// Thrown when a target cannot be reached: it did not answer within its timeout and retransmits, its circuit
/// breaker is open, its deadline passed, or this host could not send to it at all. Four causes and one type,
/// because they mean the same thing to a caller — this target is not answering — and
/// <see cref="Reason"/> tells them apart for the caller that needs to.
/// </summary>
/// <remarks>
/// Translated at the seam where each happens, because the raw forms are outside every filter the SDK and the
/// shell apply: a <see cref="TimeoutException"/> from the wait, Polly's <c>BrokenCircuitException</c> and
/// <c>TimeoutRejectedException</c>, a <c>SocketException</c> from the send. The raw exception is the inner
/// one for anyone who wants to look, and <see cref="EndPoint"/> names the target on every one of them.
/// </remarks>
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
        : this(SnmpUnreachableReason.CircuitOpen, endPoint, null, innerException)
    {
    }

    /// <summary>Create an unreachable-target failure that names the target and says why.</summary>
    /// <param name="reason">Why the target could not be reached.</param>
    /// <param name="endPoint">The target.</param>
    /// <param name="message">The message; one that states the reason and names the target when <see langword="null"/>.</param>
    /// <param name="innerException">The raw failure this translates, when there is one.</param>
    public SnmpUnreachableException(SnmpUnreachableReason reason, System.Net.IPEndPoint endPoint, string? message = null, Exception? innerException = null)
        : base(message ?? Describe(reason, endPoint ?? throw new ArgumentNullException(nameof(endPoint))), innerException)
    {
        Reason = reason;
        EndPoint = endPoint;
    }

    /// <summary>Why the target could not be reached; <see cref="SnmpUnreachableReason.NoAnswer"/> when the exception was built with no other word.</summary>
    public SnmpUnreachableReason Reason { get; }

    /// <inheritdoc/>
    public override bool IsTransient => true;

    /// <summary>The target that could not be reached; <see langword="null"/> only for an exception built without one.</summary>
    public System.Net.IPEndPoint? EndPoint { get; }

    private static string Describe(SnmpUnreachableReason reason, System.Net.IPEndPoint endPoint) => reason switch
    {
        SnmpUnreachableReason.CircuitOpen => $"the circuit for {endPoint} is open — not sending",
        SnmpUnreachableReason.DeadlineExceeded => $"'{endPoint}' did not answer within its deadline, retransmits included",
        SnmpUnreachableReason.SendFailed => $"'{endPoint}' could not be sent to from this host",
        _ => $"'{endPoint}' did not answer",
    };
}

/// <summary>
/// Thrown when a request would leave under an id another request to the same target is already waiting on.
/// A reply is matched to its question by its id and where it came from and by nothing else, so the second
/// could not be told from the first; nothing was sent.
/// </summary>
/// <remarks>
/// Ids are random draws (<see cref="RandomRequestIds"/>), and two alike in flight to one target is a
/// coincidence, not a fault of either caller. The SDK's channels never let this out — they draw another id
/// and ask again — so it reaches only a caller that hands an exchange ids of its own, which does the same.
/// </remarks>
public sealed class SnmpRequestIdInUseException : SnmpException
{
    /// <summary>Initializes the exception.</summary>
    public SnmpRequestIdInUseException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    public SnmpRequestIdInUseException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpRequestIdInUseException(string? message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>Create the refusal, naming the id and the target it is in flight to.</summary>
    /// <param name="requestId">The id that is taken.</param>
    /// <param name="endPoint">The target a request under it is already waiting on.</param>
    public SnmpRequestIdInUseException(int requestId, System.Net.IPEndPoint endPoint)
        : base($"a request with id {requestId} is already in flight to {endPoint}; draw another id")
    {
        RequestId = requestId;
        EndPoint = endPoint;
    }

    /// <summary>The id that is taken.</summary>
    public int RequestId { get; }

    /// <inheritdoc/>
    public override bool IsTransient => true;

    /// <summary>The target a request under that id is already waiting on, when known.</summary>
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

    /// <inheritdoc/>
    public override bool IsTransient => true;

    /// <summary>The <see cref="Limit"/> value for the process-wide in-flight bound (<c>Exchange: InFlight:</c>).</summary>
    public const string InFlightLimit = "inFlight";

    /// <summary>The <see cref="Limit"/> value for a target's own bound (<c>InFlight:</c> on the target or a level above it).</summary>
    public const string PerTargetLimit = "perTarget";

    // The message names the key that raises it, because "overloaded" without the knob is a dead end for
    // whoever is reading the log at the time.
    private static string Describe(string limit, System.Net.IPEndPoint? endPoint) => limit switch
    {
        PerTargetLimit => $"too many SNMP exchanges already outstanding to {endPoint?.ToString() ?? "this target"}"
            + "; raise InFlight on the target or a level above it, or slow the caller",
        _ => "too many SNMP exchanges already outstanding in this process"
            + "; raise Exchange:InFlight or Exchange:Queue, or slow the caller",
    };
}

/// <summary>
/// <b>An SNMP error-status</b> — what an agent's Response says went wrong, by the names RFC 3416 §3 gives them
/// (0–5 are RFC 1157's own). An enum, so a caller compares and switches on a name, and a log or a message shows
/// <c>AuthorizationError</c> rather than <c>16</c>. A peer may send a number outside the set; it is kept as that
/// number, which an enum holds.
/// </summary>
public enum SnmpErrorStatus
{
    /// <summary>noError(0).</summary>
    NoError = 0,
    /// <summary>tooBig(1) — the response does not fit the requester's budget.</summary>
    TooBig = 1,
    /// <summary>noSuchName(2) — v1's single answer for "not there, or not yours".</summary>
    NoSuchName = 2,
    /// <summary>badValue(3) — v1's single answer for a value the object cannot take.</summary>
    BadValue = 3,
    /// <summary>readOnly(4) — reserved by RFC 1157; agents use noSuchName in practice.</summary>
    ReadOnly = 4,
    /// <summary>genErr(5) — the catch-all.</summary>
    GenErr = 5,
    /// <summary>noAccess(6) — access control refused this binding. Not in v1's set.</summary>
    NoAccess = 6,
    /// <summary>wrongType(7) — the value's syntax is not the object's.</summary>
    WrongType = 7,
    /// <summary>wrongLength(8) — the value's length is not one the object takes.</summary>
    WrongLength = 8,
    /// <summary>wrongEncoding(9) — the value's ASN.1 encoding is inconsistent with its tag.</summary>
    WrongEncoding = 9,
    /// <summary>wrongValue(10) — the object can never take this value.</summary>
    WrongValue = 10,
    /// <summary>noCreation(11) — the instance does not exist and cannot be created.</summary>
    NoCreation = 11,
    /// <summary>inconsistentValue(12) — the object cannot take this value now.</summary>
    InconsistentValue = 12,
    /// <summary>resourceUnavailable(13) — the agent lacks what the write needs.</summary>
    ResourceUnavailable = 13,
    /// <summary>commitFailed(14) — the write failed and every binding was undone.</summary>
    CommitFailed = 14,
    /// <summary>undoFailed(15) — the write failed and could not be undone everywhere.</summary>
    UndoFailed = 15,
    /// <summary>
    /// authorizationError(16) — RFC 3416 §4.2.5.1: refused at the configuration level, the principal holding no
    /// view of this kind at all. RFC 3413 §3.2(5) pairs it with error-index 0, because no single binding is at fault.
    /// </summary>
    AuthorizationError = 16,
    /// <summary>notWritable(17) — the object exists and is not writable.</summary>
    NotWritable = 17,
    /// <summary>inconsistentName(18) — the instance cannot be created by this name now.</summary>
    InconsistentName = 18,
}

/// <summary>
/// RFC 3584 §4.3 — translating an SNMPv2 error-status into the SNMPv1 set, for a bilingual agent answering a
/// v1 manager, as members of <see cref="SnmpErrorStatus"/> itself (C# 14 extension members).
/// <para>
/// RFC 1157 defines exactly six statuses (0–5). Everything above <c>genErr(5)</c> arrived with RFC 3416, so
/// answering a v1 request with <c>wrongType(7)</c>, <c>noAccess(6)</c> or <c>commitFailed(14)</c> sends a
/// number the manager's enumeration does not contain — it will render as garbage, or be dropped. RFC 3584
/// exists because an agent that speaks both must say the v1 thing to a v1 caller, and this is that table.
/// </para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks compile to nested marker types; there is no nested type in the source")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1708:Identifiers should differ by more than case", Justification = "the compiler's names for two extension blocks over one type; not identifiers anyone writes")]
public static class SnmpErrorStatusTranslation
{
    extension(SnmpErrorStatus)
    {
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
            int legal = (int)((SnmpErrorStatus)pdu.ErrorStatus).ToVersion1();
            return legal == pdu.ErrorStatus ? pdu : pdu with { ErrorStatus = legal };
        }
    }

    extension(SnmpErrorStatus status)
    {
        /// <summary>
        /// The SNMPv1 equivalent of an SNMPv2 error-status, per RFC 3584 §4.3. Statuses 0–5 already exist in v1
        /// and pass through; the rest fold into <see cref="SnmpErrorStatus.NoSuchName"/> (access and existence
        /// failures), <see cref="SnmpErrorStatus.BadValue"/> (value failures), or <see cref="SnmpErrorStatus.GenErr"/>
        /// (resource and commit failures).
        /// </summary>
        /// <returns>The status to put on a v1 response.</returns>
        public SnmpErrorStatus ToVersion1() => status switch
        {
            <= SnmpErrorStatus.GenErr => status,                                                  // 0–5 are RFC 1157's own set
            SnmpErrorStatus.NoAccess or SnmpErrorStatus.NoCreation or SnmpErrorStatus.AuthorizationError
                or SnmpErrorStatus.NotWritable or SnmpErrorStatus.InconsistentName => SnmpErrorStatus.NoSuchName,
            SnmpErrorStatus.WrongType or SnmpErrorStatus.WrongLength or SnmpErrorStatus.WrongEncoding
                or SnmpErrorStatus.WrongValue or SnmpErrorStatus.InconsistentValue => SnmpErrorStatus.BadValue,
            _ => SnmpErrorStatus.GenErr,                                                          // resourceUnavailable, commitFailed, undoFailed
        };

        /// <summary>The status as RFC 3416 spells it (<c>authorizationError</c>), or its number when it is not one of the nineteen.</summary>
        public string RfcName => Enum.IsDefined(status) && status.ToString() is { } name
            ? string.Concat(char.ToLowerInvariant(name[0]).ToString(), name.AsSpan(1))
            : ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Thrown when a peer's answer does not conform to the protocol: a datagram that cannot be decoded as an SNMP
/// message where a reply was expected (the decoder's own error is the inner exception), a reply that is not a
/// Response, a walk whose OIDs do not increase — and, most usefully, a GET or SET response whose variable
/// bindings do not correspond to the request's (RFC 3416 §4.2.1 / §4.2.5).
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
/// Thrown when a value was asked for and the agent answered that it holds none: an exception value
/// (<c>noSuchObject</c>, <c>noSuchInstance</c> or <c>endOfMibView</c>, RFC 3416 §4.2.1) where a value was read as a
/// type. Not a failure of the exchange -- the agent answered, and absence is its answer -- so a reader that expects
/// it asks <c>TryGet</c>, which says it found nothing; and never a value, because 0 for a counter the device does not
/// have is the silent wrong answer.
/// </summary>
public sealed class SnmpNoSuchObjectException : SnmpException
{
    /// <summary>Initializes the exception.</summary>
    public SnmpNoSuchObjectException()
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    public SnmpNoSuchObjectException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpNoSuchObjectException(string? message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>Initializes the exception for the object that was asked for and what the agent answered.</summary>
    /// <param name="name">The object as the caller named it, for the message.</param>
    /// <param name="instance">The object's OID, when the reader knows it.</param>
    /// <param name="kind">Which exception value the agent answered.</param>
    public SnmpNoSuchObjectException(string name, Oid? instance, SmiType kind)
        : base($"{name} is {Name(kind)}: the agent holds no value there to read")
    {
        Object = instance;
        Kind = kind;
    }

    /// <summary>The object that has no value, when the reader knew its OID.</summary>
    public Oid? Object { get; }

    /// <summary>What the agent answered: <see cref="SmiType.NoSuchObject"/>, <see cref="SmiType.NoSuchInstance"/> or <see cref="SmiType.EndOfMibView"/>.</summary>
    public SmiType Kind { get; }

    private static string Name(SmiType kind) => kind switch
    {
        SmiType.NoSuchObject => "noSuchObject",
        SmiType.NoSuchInstance => "noSuchInstance",
        SmiType.EndOfMibView => "endOfMibView",
        _ => kind.ToString(),
    };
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
    public SnmpErrorException(SnmpErrorStatus errorStatus, int errorIndex)
        : base($"agent returned error-status {(int)errorStatus} ({errorStatus.RfcName}) at index {errorIndex}")
    {
        ErrorStatus = errorStatus;
        ErrorIndex = errorIndex;
    }

    /// <summary>Create an SNMP error from an agent's error-status and index, naming the object the index points at.</summary>
    /// <param name="errorStatus">The error-status.</param>
    /// <param name="errorIndex">The 1-based index of the offending varbind in the request that was sent, or 0.</param>
    /// <param name="request">The varbinds of the request the agent refused: the one PDU the index counts in.</param>
    public SnmpErrorException(SnmpErrorStatus errorStatus, int errorIndex, IReadOnlyList<Varbind> request)
        : this(errorStatus, errorIndex, At(errorIndex, request))
    {
    }

    private SnmpErrorException(SnmpErrorStatus errorStatus, int errorIndex, Oid? @object)
        : base(@object is { } named
            ? $"agent returned error-status {(int)errorStatus} ({errorStatus.RfcName}) at index {errorIndex} ({named})"
            : $"agent returned error-status {(int)errorStatus} ({errorStatus.RfcName}) at index {errorIndex}")
    {
        ErrorStatus = errorStatus;
        ErrorIndex = errorIndex;
        Object = @object;
    }

    private static Oid? At(int errorIndex, IReadOnlyList<Varbind> request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return errorIndex >= 1 && errorIndex <= request.Count ? request[errorIndex - 1].Oid : null;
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

    /// <summary>The SNMP error-status (RFC 3416), by name.</summary>
    public SnmpErrorStatus ErrorStatus { get; }
    /// <summary>The 1-based index of the offending varbind, or 0.</summary>
    public int ErrorIndex { get; }

    /// <summary>
    /// The object the agent's index points at, resolved against the request that was actually sent (a wide read is
    /// split into several PDUs, so the index alone counts in a request the caller never saw); <see langword="null"/>
    /// when the agent named none.
    /// </summary>
    public Oid? Object { get; }

}
