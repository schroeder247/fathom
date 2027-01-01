// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net.Sockets;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What the bindings of a response may spend: the message the requester can receive, less everything in
/// it that is not a binding.</b> The agent side's half of <see cref="SnmpRequestBudget"/>, worked out where a
/// request arrives by the tier that will wrap the answer, and handed to the responder as
/// <see cref="SnmpRequestContext.MaxResponseSize"/> — RFC 3412's <c>maxSizeResponseScopedPDU</c>, which the
/// message-processing tier computes and the application receives.
/// </summary>
/// <remarks>
/// <para>
/// <b>The limit is on the message.</b> RFC 3416 §4.2.1 and §4.2.3 bound "the size of the message encapsulating
/// the Response-PDU" by "a local constraint or the maximum message size of the originator"; RFC 3412 §6.3's
/// <c>msgMaxSize</c> is the largest <i>message</i> its sender accepts, and RFC 3414 §3.2 takes the scoped
/// PDU's share from it with "provision ... for a message header that allows the same securityLevel as the
/// received Request". A responder counts bindings (<c>SnmpAnswerBuilder</c>, by
/// <see cref="Varbind.EncodedLength"/>), so the share it is given is the bindings': a responder that keeps
/// within it has kept its message within the requester's maximum.
/// </para>
/// <para>
/// <b>The envelope is encoded, not estimated</b>, as the asking side's is (<c>SnmpChannel</c>,
/// <c>V3SnmpChannel</c>): the empty response to this very request — its version and community or its USM
/// header, its own request-id, the error fields at RFC 3416 §4.2.5's "largest possible sizes" — through the
/// codec that will encode the answer. Added to that is only what no empty message shows: the octets by which
/// the lengths enclosing the bindings grow as bindings go in, and at v3 the digest, the salt and what
/// enciphering the scoped PDU puts around it. Each is taken at its largest, so the answer is "approximately
/// equal to but no greater than" the maximum (RFC 3416 §4.2.3) — under it by a handful of octets, never over.
/// </para>
/// <para>
/// <b>The local constraint is the socket's.</b> A datagram is sent whole or not at all, so one larger than
/// the kernel's send buffer for a UDP socket never leaves: macOS refuses past 9,216 octets
/// (<c>net.inet.udp.maxdgram</c>) with <see cref="SocketError.MessageSize"/>, whatever a requester's
/// <c>msgMaxSize</c> of 65,507 invited. An answer built to the requester's word alone would be one this host
/// could not send, and all its manager would see is a timeout; bounded by the smaller of the two — RFC 3411's
/// <c>snmpEngineMaxMessageSize</c> — it is a shorter answer that arrives.
/// </para>
/// </remarks>
internal static class SnmpResponseBudget
{
    // BER is one encoding whoever writes it, so the listener's own codec and this one agree on every length.
    private static readonly BerSnmpCodec Codec = new();

    /// <summary>
    /// The two octets a definite length can grow by between an empty body and the largest a datagram holds
    /// (X.690 §8.1.3: one octet to 127, three to 65,535).
    /// </summary>
    private const int LengthGrowth = 2;

    /// <summary>What the lengths enclosing the bindings of a v1/v2c response can grow by: the binding list's, the PDU's, the message's.</summary>
    private const int CommunityGrowth = 3 * LengthGrowth;

    /// <summary>
    /// What the lengths of a v3 response can grow by: those enclosing the bindings — the binding list, the PDU, the scoped PDU,
    /// the message — and, at one octet apiece (they hold under 256), the two around the USM parameters, which
    /// lengthen when a digest and a salt go into them.
    /// </summary>
    private const int UsmGrowth = 4 * LengthGrowth + 2;

    /// <summary>
    /// What privacy adds around a scoped PDU: eight octets of <c>msgPrivacyParameters</c> (the salt, RFC 3414
    /// §8.1.1.1 and RFC 3826 §3.1.2.1), the OCTET STRING the ciphertext travels in (a tag and up to three
    /// octets of length, RFC 3412 §6's <c>encryptedPDU</c>), and the seven octets CBC-DES can pad its last
    /// block by (AES-CFB pads nothing; allowed for alike, since seven octets are not worth a second rule).
    /// </summary>
    private const int Privacy = 8 + (1 + 3) + 7;

    /// <summary>
    /// The largest datagram this host sends over UDP: 65,507 octets where the kernel sets no smaller bound,
    /// its send buffer where it does, and never under the 484 octets no <c>msgMaxSize</c> may go below (RFC 3412 §6).
    /// Asked once, of a socket prepared as every socket the SDK opens is — <see cref="SnmpSockets.Datagram"/>
    /// leaves the send buffer the kernel's own, so one socket's answer is every socket's — because the tier
    /// that states the budget holds a request, not the socket its answer will leave by. Where the host will
    /// not say, UDP's own limit stands.
    /// </summary>
    private static readonly Lazy<int> Sendable = new(static () =>
    {
        try
        {
            using Socket socket = SnmpSockets.Datagram(SnmpSockets.Preferred, receiveBuffer: 0, exclusive: false);
            return Math.Clamp(socket.SendBufferSize, EngineEntry.MinMessageSize, SnmpRequestBudget.Datagram);
        }
        catch (SocketException)
        {
            return SnmpRequestBudget.Datagram;
        }
    });

    /// <summary>What the bindings of the response to a v1 or v2c <paramref name="request"/> may spend.</summary>
    /// <param name="request">The request, whose version, community and request-id the response carries back.</param>
    /// <param name="maxMessageSize">The largest message the requester accepts.</param>
    /// <param name="codec">The effective community codec, defaulting to BER.</param>
    public static int Bindings(SnmpMessage request, int maxMessageSize, ISnmpCodec? codec = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var empty = new ArrayBufferWriter<byte>();
        (codec ?? Codec).Encode(request with { Pdu = Empty(request.Pdu) }, empty);
        return Math.Min(maxMessageSize, Sendable.Value) - empty.WrittenCount - CommunityGrowth;
    }

    /// <summary>
    /// What the bindings of the response to a v3 <paramref name="request"/> may spend, at the security level
    /// the request arrived at — the level its response leaves at (RFC 3412 §7.1, RFC 3414 §3.1).
    /// </summary>
    /// <param name="request">The request as received: its msgID, its level, and the engine it names.</param>
    /// <param name="user">The user it authenticated as, whose protocols size the digest.</param>
    /// <param name="scoped">Its scoped PDU, whose context and request-id the response carries back.</param>
    /// <param name="maxMessageSize">The largest message the requester accepts: its <c>msgMaxSize</c>.</param>
    public static int Bindings(V3Message request, UsmUser user, ScopedPdu scoped, int maxMessageSize)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(scoped);

        // The header and the scoped PDU as the response will carry them, with the engine's clock at its
        // widest; encoded in the clear, since the digest and the cipher change the size by amounts their
        // protocols fix and no key is needed to know them.
        ReadOnlyMemory<byte> engineId = request.Security.EngineId;
        var empty = new V3Message
        {
            MessageId = request.MessageId,
            Reportable = false,
            Security = new UsmSecurityParameters { EngineId = engineId, EngineBoots = int.MaxValue, EngineTime = int.MaxValue, UserName = user.UserName },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = scoped.ContextEngineId.IsEmpty ? engineId : scoped.ContextEngineId,
                ContextName = scoped.ContextName,
                Pdu = Empty(scoped.Pdu),
            },
        };
        int envelope = V3Codec.Encode(empty, new UsmCredentials { UserName = user.UserName }, salt: default).Length;

        if (request.SecurityLevel != SnmpSecurityLevel.NoAuthNoPriv) envelope += UsmCrypto.AuthParametersLength(user.Auth);
        if (request.SecurityLevel == SnmpSecurityLevel.AuthPriv) envelope += Privacy;
        return Math.Min(maxMessageSize, Sendable.Value) - envelope - UsmGrowth;
    }

    // The context engine ID and name are variable length, including when answering over DTLS.
    internal static int TsmBindings(V3Message response, ScopedPdu scoped, int limit)
    {
        int envelope = TsmCodec.Encode(response with { ScopedPdu = scoped with { Pdu = Empty(scoped.Pdu) } }).Length;
        return limit - envelope - 4 * LengthGrowth;
    }

    // RFC 3416 §4.2.7. Processing stops before the notification is presented to the application.
    internal static SnmpMessage? InformResponse(SnmpMessage request, int budget)
    {
        if (request.Pdu.Type != PduType.InformRequest) return null;
        var echoed = new SnmpAnswerBuilder(budget);
        foreach (Varbind binding in request.Pdu.Varbinds)
            if (!echoed.TryAdd(binding)) return TooBig(request);
        return request with { Pdu = request.Pdu with { Type = PduType.Response, ErrorStatus = 0, ErrorIndex = 0 } };
    }

    internal static SnmpMessage TooBig(SnmpMessage message)
        => message with { Pdu = message.Pdu with { Type = PduType.Response, Status = SnmpErrorStatus.TooBig, ErrorIndex = 0, Varbinds = [] } };

    /// <summary>The response to <paramref name="request"/> before its first binding, its error-index as wide as one gets.</summary>
    private static Pdu Empty(Pdu request) => new()
    {
        Type = PduType.Response,
        RequestId = request.RequestId,
        ErrorIndex = int.MaxValue,
        Varbinds = [],
    };
}
