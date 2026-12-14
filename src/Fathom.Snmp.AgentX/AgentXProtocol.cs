// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>The PDU types of RFC 2741 §6.1 (<c>h.type</c>).</summary>
internal enum AgentXPduType : byte
{
    Open = 1,
    Close = 2,
    Register = 3,
    Unregister = 4,
    Get = 5,
    GetNext = 6,
    GetBulk = 7,
    TestSet = 8,
    CommitSet = 9,
    UndoSet = 10,
    CleanupSet = 11,
    Notify = 12,
    Ping = 13,
    IndexAllocate = 14,
    IndexDeallocate = 15,
    AddAgentCaps = 16,
    RemoveAgentCaps = 17,
    Response = 18,
}

/// <summary>The header flags of RFC 2741 §6.1 (<c>h.flags</c>); bits 5–7 are reserved.</summary>
[Flags]
internal enum AgentXFlags : byte
{
    None = 0,
    /// <summary>The Register names a fully qualified instance (§6.2.3).</summary>
    InstanceRegistration = 0x01,
    /// <summary>Allocate an index value never allocated before (§6.2.12).</summary>
    NewIndex = 0x02,
    /// <summary>Allocate any index value not now allocated (§6.2.12).</summary>
    AnyIndex = 0x04,
    /// <summary>A context octet string follows the header (§6.1.1).</summary>
    NonDefaultContext = 0x08,
    /// <summary>Every multi-octet integer in this PDU is big-endian; little-endian when clear (§6.1).</summary>
    NetworkByteOrder = 0x10,
}

/// <summary>
/// The AgentX-specific values of <c>res.error</c> (RFC 2741 §6.2.16). Values below 256 are SNMP's own error-status
/// (<see cref="SnmpErrorStatus"/>); 0 is both <c>noAgentXError</c> and <c>noError</c>.
/// </summary>
internal enum AgentXError : ushort
{
    NoAgentXError = 0,
    OpenFailed = 256,
    NotOpen = 257,
    IndexWrongType = 258,
    IndexAlreadyAllocated = 259,
    IndexNoneAvailable = 260,
    IndexNotAllocated = 261,
    UnsupportedContext = 262,
    DuplicateRegistration = 263,
    UnknownRegistration = 264,
    UnknownAgentCaps = 265,
    ParseError = 266,
    RequestDenied = 267,
    ProcessingError = 268,
}

/// <summary>Why a session closes (RFC 2741 §6.2.2, <c>c.reason</c>).</summary>
internal enum AgentXCloseReason : byte
{
    Other = 1,
    ParseError = 2,
    ProtocolError = 3,
    Timeouts = 4,
    Shutdown = 5,
    /// <summary>A manager closed it (<c>agentxSessionAdminStatus</c> set to <c>down</c>); the master's alone to send.</summary>
    ByManager = 6,
}

/// <summary>
/// The fixed 20-octet header (RFC 2741 §6.1), less its version (always 1) and payload length (the codec's to
/// measure). The byte order is a flag, so a header read with one order is written back with the same.
/// </summary>
/// <param name="Type">The PDU's type.</param>
/// <param name="Flags">Its flags.</param>
/// <param name="SessionId">The session, assigned by the master in its response to Open.</param>
/// <param name="TransactionId">The SNMP request this PDU is part of; the same on every PDU for that request.</param>
/// <param name="PacketId">The sender's number for this PDU, which its Response echoes.</param>
internal readonly record struct AgentXHeader(AgentXPduType Type, AgentXFlags Flags, uint SessionId, uint TransactionId, uint PacketId)
{
    /// <summary>The header's wire size.</summary>
    public const int Size = 20;

    /// <summary>The only version there is (RFC 2741 §6.1).</summary>
    public const byte Version = 1;

    /// <summary>Whether this PDU's integers are big-endian.</summary>
    public bool NetworkByteOrder => (Flags & AgentXFlags.NetworkByteOrder) != 0;

    /// <summary>The header of the Response to this PDU: its identifiers and byte order echoed (§7.2.2), its other flags cleared.</summary>
    public AgentXHeader Answer() => this with { Type = AgentXPduType.Response, Flags = Flags & AgentXFlags.NetworkByteOrder };
}

/// <summary>
/// A SearchRange (RFC 2741 §5.2): the objects from <paramref name="Start"/> (itself included when
/// <paramref name="Include"/>) up to, and not including, <paramref name="End"/>; an empty end is no bound.
/// </summary>
internal readonly record struct AgentXSearchRange(Oid Start, bool Include, Oid End)
{
    /// <summary>Whether the range has an end.</summary>
    public bool Bounded => End.Length > 0;

    /// <summary>Whether <paramref name="oid"/> lies before the end, which a subagent's answer must (§7.2.3.2).</summary>
    public bool Before(Oid oid) => !Bounded || oid < End;
}

/// <summary>
/// One AgentX PDU, as a closed family of records: what a PDU carries is its type's, so a handler matches on the
/// type and reads fields that exist, rather than consulting one record with every field optional.
/// </summary>
/// <param name="Header">The header.</param>
internal abstract record AgentXPdu(AgentXHeader Header)
{
    /// <summary>The non-default context (§6.1.1), or <see langword="null"/> for the default one.</summary>
    public string? Context { get; init; }

    /// <summary>The context's name as Fathom's request context spells it: the default one is empty.</summary>
    public string ContextName => Context ?? string.Empty;
}

/// <summary>agentx-Open-PDU (§6.2.1).</summary>
internal sealed record AgentXOpen(AgentXHeader Header, byte Timeout, Oid Id, string Description) : AgentXPdu(Header);

/// <summary>agentx-Close-PDU (§6.2.2).</summary>
internal sealed record AgentXClose(AgentXHeader Header, AgentXCloseReason Reason) : AgentXPdu(Header);

/// <summary>
/// agentx-Register-PDU (§6.2.3) and agentx-Unregister-PDU (§6.2.4), which differ only in the timeout an
/// Unregister does not carry.
/// </summary>
internal sealed record AgentXRegister(AgentXHeader Header, byte Timeout, byte Priority, byte RangeSubid, Oid Subtree, uint UpperBound) : AgentXPdu(Header);

/// <summary>agentx-Get-PDU and agentx-GetNext-PDU (§6.2.5, §6.2.6): a SearchRangeList, read by the header's type.</summary>
internal sealed record AgentXGet(AgentXHeader Header, IReadOnlyList<AgentXSearchRange> Ranges) : AgentXPdu(Header);

/// <summary>agentx-GetBulk-PDU (§6.2.7).</summary>
internal sealed record AgentXGetBulk(AgentXHeader Header, ushort NonRepeaters, ushort MaxRepetitions, IReadOnlyList<AgentXSearchRange> Ranges) : AgentXPdu(Header);

/// <summary>
/// The PDUs that carry a VarBindList and nothing else: TestSet (§6.2.8), Notify (§6.2.10), IndexAllocate and
/// IndexDeallocate (§6.2.12, §6.2.13).
/// </summary>
internal sealed record AgentXVarbinds(AgentXHeader Header, IReadOnlyList<Varbind> Varbinds) : AgentXPdu(Header);

/// <summary>agentx-AddAgentCaps-PDU (§6.2.14) and, with no description, agentx-RemoveAgentCaps-PDU (§6.2.15).</summary>
internal sealed record AgentXAgentCaps(AgentXHeader Header, Oid Id, string? Description) : AgentXPdu(Header);

/// <summary>The PDUs that are a header alone: CommitSet, UndoSet, CleanupSet (§6.2.9) and Ping (§6.2.11, its context aside).</summary>
internal sealed record AgentXBare(AgentXHeader Header) : AgentXPdu(Header);

/// <summary>agentx-Response-PDU (§6.2.16).</summary>
/// <param name="Header">The header, echoing the request's identifiers.</param>
/// <param name="SysUpTime">The master's sysUpTime.0 in its responses to administrative PDUs; otherwise ignored.</param>
/// <param name="Error">An SNMP error-status (below 256) or an <see cref="AgentXError"/>.</param>
/// <param name="Index">The 1-based position of the binding or range that failed; 0 when none did.</param>
/// <param name="Varbinds">The bindings the answered PDU calls for.</param>
internal sealed record AgentXResponse(AgentXHeader Header, uint SysUpTime, ushort Error, ushort Index, IReadOnlyList<Varbind> Varbinds) : AgentXPdu(Header)
{
    /// <summary>Whether it reports success.</summary>
    public bool Succeeded => Error == 0;

    /// <summary>The error as an SNMP response says it: an SNMP error-status as itself, an AgentX-specific one as <c>genErr</c> (§7.2.5.2).</summary>
    public SnmpErrorStatus Status => Error < 256 ? (SnmpErrorStatus)Error : SnmpErrorStatus.GenErr;

    /// <summary>The response a PDU gets when it failed: its bindings echoed, as §7.1 step 6 asks.</summary>
    public static AgentXResponse Failed(AgentXHeader request, uint sysUpTime, AgentXError error, int index = 0, IReadOnlyList<Varbind>? echoed = null)
        => new(request.Answer(), sysUpTime, (ushort)error, (ushort)index, echoed ?? []);

    /// <summary>The response a PDU gets when it succeeded.</summary>
    public static AgentXResponse Done(AgentXHeader request, uint sysUpTime, IReadOnlyList<Varbind>? varbinds = null)
        => new(request.Answer(), sysUpTime, 0, 0, varbinds ?? []);
}

/// <summary>
/// A PDU whose header was readable and whose payload was not: answered <c>parseError</c> (§7.1 step 2, §7.2.2),
/// since the header says who to answer.
/// </summary>
internal sealed record AgentXUnparsable(AgentXHeader Header, string Reason) : AgentXPdu(Header);
