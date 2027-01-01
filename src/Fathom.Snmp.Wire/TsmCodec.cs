// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using Fathom.Asn;

namespace Fathom.Snmp;

/// <summary>
/// <b>The SNMPv3 message under the Transport Security Model</b> (RFC 5591): the RFC 3412 envelope with
/// <c>msgSecurityModel</c> 4 and an empty <c>msgSecurityParameters</c>, the scoped PDU always in the clear — the
/// transport (TLS, RFC 6353) authenticates and encrypts it, so nothing at the SNMP layer does.
/// </summary>
/// <remarks>
/// <para>
/// As an <see cref="ISnmpCodec"/> it lets the ordinary <c>SnmpChannel</c> speak v3 over a secure transport: the
/// message's request-id is also its <c>msgID</c>, which is what any v3 reply correlates by
/// (<see cref="BerSnmpCodec.TryPeekRequestId"/>), and every message goes out at <c>authPriv</c> with the
/// context the codec was made for. The static <see cref="Encode(V3Message)"/> and <see cref="Decode"/> are the
/// whole-message forms an agent answers with, where the context and the level come from the request.
/// </para>
/// <para>
/// A TSM manager has no USM discovery to learn the agent's engine from, so when no context engine is given the codec
/// starts at RFC 5343's <c>localEngineID</c> (<c>0x8000000006</c>), and the <c>SnmpChannel</c> it is given to discovers
/// the agent's own engine (RFC 5343 §3.1) before its first request: one GET of <c>snmpEngineID.0</c>, remembered by the
/// codec. net-snmp takes <c>localEngineID</c> only in that probe and drops any other request that names it (beta PROTO-002).
/// An agent that does not serve <c>snmpEngineID</c> keeps being addressed by <c>localEngineID</c>.
/// </para>
/// </remarks>
/// <param name="contextName">The context every message is in; the default context when empty.</param>
/// <param name="contextEngineId">The context engine; discovered (RFC 5343) when empty.</param>
public sealed class TsmCodec(string contextName = "", ReadOnlyMemory<byte> contextEngineId = default) : ISnmpCodec
{
    /// <summary>The Transport Security Model's <c>SnmpSecurityModel</c> value (RFC 5591 §6).</summary>
    public const int SecurityModel = 4;

    /// <summary>RFC 5343's <c>localEngineID</c>: "the engine that receives this message".</summary>
    public static ReadOnlyMemory<byte> LocalEngineId { get; } = new byte[] { 0x80, 0x00, 0x00, 0x00, 0x06 };

    private const byte Seq = AsnIdentifiers.Sequence;
    private readonly BerSnmpCodec _peek = new();
    private readonly ReadOnlyMemory<byte> _given = contextEngineId;
    private byte[]? _discovered;

    internal string ContextName => contextName;

    internal SnmpMessage ParseResponse(ReadOnlyMemory<byte> datagram, int expectedId)
    {
        V3Message reply = Decode(datagram);
        ScopedPdu scoped = reply.ScopedPdu!;
        if (reply.MessageId != expectedId || reply.SecurityLevel != SnmpSecurityLevel.AuthPriv
            || scoped.ContextName != contextName || !scoped.ContextEngineId.Span.SequenceEqual(ContextEngineId.Span))
            throw new SnmpProtocolException("TSM reply does not match the requested message, level or context");
        return new SnmpMessage { Version = SnmpVersion.V3, Community = string.Empty, Pdu = scoped.Pdu };
    }

    // A factory can share configuration but discovery belongs to one peer.
    internal TsmCodec ForPeer() => new(contextName, _given);

    /// <summary>The context engine the codec names: the one given, else the one discovered, else <see cref="LocalEngineId"/>.</summary>
    public ReadOnlyMemory<byte> ContextEngineId => !_given.IsEmpty ? _given : Volatile.Read(ref _discovered) ?? LocalEngineId;

    /// <summary>Whether a channel still has to discover the context engine before its first request (RFC 5343 §3.1).</summary>
    internal bool Discovering => _given.IsEmpty && Volatile.Read(ref _discovered) is null && !_settled;

    private volatile bool _settled;

    /// <summary>
    /// What the discovery found: the agent's engine, or <see langword="null"/> when it serves no <c>snmpEngineID</c> and is
    /// addressed by <see cref="LocalEngineId"/> from then on.
    /// </summary>
    internal void Discovered(byte[]? engine)
    {
        if (engine is { Length: > 0 }) Volatile.Write(ref _discovered, engine);
        _settled = true;
    }

    /// <inheritdoc/>
    public void Encode(SnmpMessage message, IBufferWriter<byte> writer)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(Encode(message, message.Pdu.RequestId));
    }

    internal byte[] Encode(SnmpMessage message, int messageId)
        => Encode(new V3Message
        {
            MessageId = messageId,
            Reportable = message.Pdu.Type is PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest
                or PduType.SetRequest or PduType.InformRequest,
            SecurityLevel = SnmpSecurityLevel.AuthPriv,
            ScopedPdu = new ScopedPdu { ContextEngineId = ContextEngineId, ContextName = contextName, Pdu = message.Pdu },
        });

    /// <inheritdoc/>
    public SnmpMessage Parse(ReadOnlyMemory<byte> datagram)
        => new() { Version = SnmpVersion.V3, Community = string.Empty, Pdu = Decode(datagram).ScopedPdu!.Pdu };

    /// <inheritdoc/>
    public bool TryPeekRequestId(ReadOnlyMemory<byte> datagram, out int requestId) => _peek.TryPeekRequestId(datagram, out requestId);

    /// <inheritdoc/>
    public bool TryPeekVersion(ReadOnlyMemory<byte> datagram, out SnmpVersion version) => _peek.TryPeekVersion(datagram, out version);

    /// <summary>
    /// Encode a whole TSM message: <c>msgFlags</c> from <see cref="V3Message.SecurityLevel"/> and
    /// <see cref="V3Message.Reportable"/>, an empty <c>msgSecurityParameters</c> (RFC 5591 §4.2), the scoped PDU in the clear.
    /// </summary>
    /// <param name="message">The message; its <see cref="V3Message.Security"/> is not used.</param>
    public static byte[] Encode(V3Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.ScopedPdu is not { } scoped)
            throw new ArgumentException("a v3 message needs a scoped PDU to encode", nameof(message));
        byte flags = (byte)(message.SecurityLevel switch
        {
            SnmpSecurityLevel.AuthPriv => 3,
            SnmpSecurityLevel.AuthNoPriv => 1,
            _ => 0,
        } | (message.Reportable ? 4 : 0));

        byte[] rent = ArrayPool<byte>.Shared.Rent(65535);
        var w = new BerWriter(rent);
        try
        {
            int message0 = w.Length;

            // Tail-first, as V3Codec writes: msgData, msgSecurityParameters, msgGlobalData, msgVersion.
            int scoped0 = w.Length;
            PduCodec.WritePdu(ref w, scoped.Pdu);
            w.WriteOctetString(SnmpText.AdminString.GetBytes(scoped.ContextName));
            w.WriteOctetString(scoped.ContextEngineId.Span);
            w.WriteHeader(Seq, w.Length - scoped0);

            w.WriteOctetString([]);                                            // RFC 5591 §4.2: zero-length

            int header0 = w.Length;
            w.WriteSignedInteger(SecurityModel);
            w.WriteOctetString([flags]);
            w.WriteSignedInteger(message.MaxSize);
            w.WriteSignedInteger(message.MessageId);
            w.WriteHeader(Seq, w.Length - header0);

            w.WriteSignedInteger(3);
            w.WriteHeader(Seq, w.Length - message0);
            return w.Encoded.ToArray();
        }
        finally
        {
            PooledScratch.Return(rent, w.Length);                              // the PDU travels in the clear here
        }
    }

    /// <summary>
    /// Decode a whole TSM message. A message under another security model is a <see cref="FormatException"/>
    /// (RFC 3412 §7.2 step 5, <c>snmpUnknownSecurityModels</c>); the level its flags ask for is
    /// <see cref="V3Message.SecurityLevel"/>, for the receiver to hold against the transport's (RFC 5591 §5.2).
    /// </summary>
    /// <param name="message">The encoded message.</param>
    public static V3Message Decode(ReadOnlyMemory<byte> message)
    {
        var reader = new BerReader(message.Span);
        BerReader msg = reader.ReadConstructed(Seq);
        PduCodec.RequireEnd(reader);
        if (PduCodec.ReadInteger(ref msg) != 3) throw new BerException("not an SNMPv3 message");

        BerReader header = msg.ReadConstructed(Seq);
        int messageId = V3Codec.Bounded(PduCodec.ReadInteger(ref header), "msgID");
        int maxSize = V3Codec.Bounded(PduCodec.ReadInteger(ref header), "msgMaxSize");
        if (maxSize < 484) throw new BerException("msgMaxSize is below 484 (RFC 3412 §6.3)");
        ReadOnlySpan<byte> flagsContent = PduCodec.ReadField(ref header);
        if (flagsContent.Length != 1) throw new BerException("msgFlags requires exactly one octet");
        byte flags = flagsContent[0];
        long securityModel = PduCodec.ReadInteger(ref header);
        PduCodec.RequireEnd(header);
        if (securityModel != SecurityModel)
            throw new FormatException($"msgSecurityModel {securityModel} is not TSM (4) (RFC 3412 §7.2 step 5)");
        bool auth = (flags & 1) != 0, priv = (flags & 2) != 0;
        if (priv && !auth) throw new FormatException("illegal msgFlags: privFlag without authFlag (RFC 3412 §7.2)");

        if (!PduCodec.ReadField(ref msg).IsEmpty) throw new BerException("TSM requires empty security parameters");
        BerReader scoped = msg.ReadConstructed(Seq);
        PduCodec.RequireEnd(msg);
        return new V3Message
        {
            MessageId = messageId,
            MaxSize = maxSize,
            Reportable = (flags & 4) != 0,
            SecurityLevel = priv ? SnmpSecurityLevel.AuthPriv : auth ? SnmpSecurityLevel.AuthNoPriv : SnmpSecurityLevel.NoAuthNoPriv,
            ScopedPdu = V3Codec.ReadScopedPdu(ref scoped),
        };
    }
}
