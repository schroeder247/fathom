// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Text;
using Fathom.Asn;

namespace Fathom.Snmp;

/// <summary>A USM user's localized credentials (keys already localized to the authoritative engine).</summary>
public sealed record UsmCredentials
{
    /// <summary>The USM user name.</summary>
    public string UserName { get; init; } = string.Empty;
    /// <summary>Authentication protocol (None = noAuth).</summary>
    public AuthProtocol Auth { get; init; } = AuthProtocol.None;
    /// <summary>The localized authentication key.</summary>
    public ReadOnlyMemory<byte> AuthKey { get; init; }
    /// <summary>Privacy protocol (None = noPriv; requires Auth).</summary>
    public PrivProtocol Priv { get; init; } = PrivProtocol.None;
    /// <summary>The localized privacy key.</summary>
    public ReadOnlyMemory<byte> PrivKey { get; init; }
}

/// <summary>The USM security parameters carried (opaquely) in a v3 message.</summary>
public sealed record UsmSecurityParameters
{
    /// <summary>Authoritative engine ID.</summary>
    public ReadOnlyMemory<byte> EngineId { get; init; }
    /// <summary>Authoritative engine boot counter.</summary>
    public int EngineBoots { get; init; }
    /// <summary>Authoritative engine time (seconds since last boot).</summary>
    public int EngineTime { get; init; }
    /// <summary>User name.</summary>
    public string UserName { get; init; } = string.Empty;
    /// <summary>
    /// <b>msgAuthenticationParameters — an output of decoding, never an input to encoding.</b> The digest
    /// this carries was computed by the sender over the whole message; on encode the codec computes its own
    /// and this value is not consulted.
    /// </summary>
    /// <remarks>
    /// The setter is <see langword="internal"/> so that is true by construction. A caller-supplied MAC is
    /// meaningless — it cannot have been computed over a message that does not exist yet — and the previous
    /// <c>public init</c> invited exactly that: the doc said "filled by the codec on encode", a caller could
    /// still set twelve bytes, and the wire carried none of them (G7). Honouring it would have been worse
    /// than ignoring it, because the field is the authentication.
    /// </remarks>
    public ReadOnlyMemory<byte> AuthParameters { get; internal init; }

    /// <summary>
    /// msgPrivacyParameters (the privacy salt) — like <see cref="AuthParameters"/>, a decode output: the
    /// salt an encoder uses comes from its <c>ISaltSource</c>, not from a caller.
    /// </summary>
    public ReadOnlyMemory<byte> PrivParameters { get; internal init; }
}

/// <summary>A scoped PDU — the context plus the operation.</summary>
public sealed record ScopedPdu
{
    /// <summary>The context engine ID (defaults to the authoritative engine ID).</summary>
    public ReadOnlyMemory<byte> ContextEngineId { get; init; }
    /// <summary>The context name.</summary>
    public string ContextName { get; init; } = string.Empty;
    /// <summary>The PDU.</summary>
    public required Pdu Pdu { get; init; }
}

/// <summary>A parsed/assembled SNMPv3 message.</summary>
public sealed record V3Message
{
    /// <summary>msgID (correlates the response; distinct from the PDU request-id).</summary>
    public int MessageId { get; init; }
    /// <summary>msgMaxSize the sender can accept.</summary>
    public int MaxSize { get; init; } = 65507;
    /// <summary>Whether a Report PDU may be returned (the reportable flag).</summary>
    public bool Reportable { get; init; } = true;
    /// <summary>The USM security parameters.</summary>
    public UsmSecurityParameters Security { get; init; } = new();
    /// <summary>
    /// The securityLevel the msgFlags carry (RFC 3412 §6.4: authFlag, privFlag). A fact about a message as
    /// <b>received</b> — <see cref="V3Codec.Decode(ReadOnlyMemory{byte}, Func{ReadOnlyMemory{byte}, string, UsmCredentials?}, out bool, out bool)"/>
    /// reads it from the wire; on encode the credentials decide the flags, and this is not consulted.
    /// </summary>
    public SnmpSecurityLevel SecurityLevel { get; init; }
    /// <summary>
    /// The scoped PDU, or <see langword="null"/> when the payload could not be recovered: the message was
    /// encrypted but did not authenticate, no privacy key is held for its user, or the decryption did not
    /// yield a scoped PDU. RFC 3414 §3.2 orders the steps — authenticate (6), then decrypt (8) — so an
    /// unauthenticated ciphertext is never opened, and the engine decides what an absent payload means
    /// (a Report, or silence). Required on encode.
    /// </summary>
    public required ScopedPdu? ScopedPdu { get; init; }
}

/// <summary>
/// The SNMPv3 message codec (RFC 3412 envelope + RFC 3414 USM). Owns the security wiring: it serializes
/// with a zeroed msgAuthenticationParameters placeholder, computes the HMAC over the whole message, and
/// splices it back in place; on the priv path it encrypts the scopedPDU and carries the salt. The PDU
/// body itself is the shared <see cref="PduCodec"/>, so v3 and v1/v2c encode a PDU identically. It holds no
/// state — every input is on the parameter list — so it is a static class, like <c>JsonSerializer</c>,
/// rather than a service to construct and inject.
/// </summary>
public static class V3Codec
{
    // msgUserName and contextName are SnmpAdminStrings; SnmpText.AdminString is that rule, shared with the
    // community field, which RFC 3584 §2.1 makes the same security name.
    private static Encoding AdminString => SnmpText.AdminString;

    private const byte OctetString = AsnIdentifiers.OctetString;
    private const byte Seq = AsnIdentifiers.Sequence;
    private const int UsmSecurityModel = 3;

    /// <summary>
    /// Encode a v3 message for <paramref name="credentials"/>. When privacy is enabled, <paramref name="salt"/>
    /// (8 bytes) is the privacy salt; it is ignored for noPriv.
    /// </summary>
    public static byte[] Encode(V3Message message, UsmCredentials credentials, ReadOnlySpan<byte> salt)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(credentials);
        if (message.ScopedPdu is not { } scopedPdu)
            throw new ArgumentException("a v3 message needs a scoped PDU to encode", nameof(message));
        bool auth = credentials.Auth != AuthProtocol.None;
        bool priv = auth && credentials.Priv != PrivProtocol.None;

        // Privacy needs the scoped PDU as bytes to encrypt; noPriv writes it straight into the envelope
        // below, so it is encoded here only when it is about to be enciphered.
        byte[]? cipher = null;
        byte[] privParams = Array.Empty<byte>();
        if (priv)
        {
            byte[] salt8 = salt.ToArray();
            byte[] scopedPduBytes = EncodeScopedPdu(scopedPdu, message.Security.EngineId);
            cipher = credentials.Priv switch
            {
                PrivProtocol.Aes128 or PrivProtocol.Aes192 or PrivProtocol.Aes256
                    or PrivProtocol.Aes192Reeder or PrivProtocol.Aes256Reeder
                    => UsmCrypto.EncryptAes(credentials.Priv, credentials.PrivKey.Span, message.Security.EngineBoots, message.Security.EngineTime, salt8, scopedPduBytes),
                PrivProtocol.Des => UsmCrypto.EncryptDes(credentials.PrivKey.Span, salt8, scopedPduBytes),
                _ => throw new ArgumentOutOfRangeException(nameof(credentials)),
            };
            privParams = salt8;
        }

        int authLen = auth ? UsmCrypto.AuthParametersLength(credentials.Auth) : 0;
        byte flags = (byte)((auth ? 1 : 0) | (priv ? 2 : 0) | (message.Reportable ? 4 : 0));

        // ONE pass, tail-first, into one pooled scratch — the same BerWriter design the v1/v2c codec uses,
        // which this path had abandoned for a tree of Concat/Wrap/Octet/Integer arrays (about twenty
        // allocations per message, four of them whole-envelope copies). Written last-field-first, so read
        // this block bottom-up to see the wire order: msgVersion, msgGlobalData, msgSecurityParameters, msgData.
        byte[] rent = ArrayPool<byte>.Shared.Rent(65535);
        byte[] full;
        try
        {
            var w = new BerWriter(rent);
            int message0 = w.Length;

            // --- msgData: the scoped PDU, enciphered (an OCTET STRING) or in the clear (a SEQUENCE) ---
            if (cipher is not null)
            {
                w.WriteOctetString(cipher);
            }
            else
            {
                int scoped0 = w.Length;
                PduCodec.WritePdu(ref w, scopedPdu.Pdu);
                w.WriteOctetString(AdminString.GetBytes(scopedPdu.ContextName));
                w.WriteOctetString((scopedPdu.ContextEngineId.Length > 0 ? scopedPdu.ContextEngineId : message.Security.EngineId).Span);
                w.WriteHeader(Seq, w.Length - scoped0);
            }

            // --- msgSecurityParameters: the USM SEQUENCE, itself wrapped in an OCTET STRING ---
            int usm0 = w.Length;
            w.WriteOctetString(privParams);
            Span<byte> authPlaceholder = stackalloc byte[48];   // ≤ SHA-512's HMAC; spliced with the real MAC below
            authPlaceholder[..authLen].Clear();
            w.WriteOctetString(authPlaceholder[..authLen]);
            w.WriteOctetString(AdminString.GetBytes(credentials.UserName));
            w.WriteSignedInteger(message.Security.EngineTime);
            w.WriteSignedInteger(message.Security.EngineBoots);
            w.WriteOctetString(message.Security.EngineId.Span);
            w.WriteHeader(Seq, w.Length - usm0);
            w.WriteHeader(OctetString, w.Length - usm0);

            // --- msgGlobalData ---
            int header0 = w.Length;
            w.WriteSignedInteger(UsmSecurityModel);
            w.WriteOctetString(stackalloc byte[] { flags });
            w.WriteSignedInteger(message.MaxSize);
            w.WriteSignedInteger(message.MessageId);
            w.WriteHeader(Seq, w.Length - header0);

            // --- msgVersion, then the outer SEQUENCE ---
            w.WriteSignedInteger(3);
            w.WriteHeader(Seq, w.Length - message0);
            full = w.Encoded.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rent);
        }

        if (auth)
        {
            (int offset, int length) = LocateAuthParams(full);
            byte[] mac = UsmCrypto.Authenticate(credentials.Auth, credentials.AuthKey.Span, full);
            if (mac.Length != length) throw new BerException("auth-parameters length mismatch");
            mac.CopyTo(full, offset);
        }
        return full;
    }

    /// <summary>
    /// Decode a v3 message. <paramref name="userLookup"/> supplies the credentials for the message's user
    /// (returning null if unknown). Reports whether authentication verified and whether the payload was
    /// decrypted; a payload that cannot be recovered (see <see cref="V3Message.ScopedPdu"/>) leaves it
    /// absent rather than throwing, so the envelope can still be answered.
    /// </summary>
    public static V3Message Decode(ReadOnlyMemory<byte> datagram, Func<string, UsmCredentials?> userLookup, out bool authenticated, out bool decrypted)
    {
        ArgumentNullException.ThrowIfNull(userLookup);
        return Decode(datagram, (_, name) => userLookup(name), out authenticated, out decrypted);
    }

    /// <summary>
    /// Decode with the credentials resolved from the message's own authoritative engine ID — the canonical
    /// form. For a request or an inform that engine is the receiver's; for a TRAP it is the <b>sender's</b>
    /// (RFC 3412 §6.4: the trap sender is authoritative), so keys must localize to an engine the receiver
    /// only learns from the datagram itself. The name-only overload above delegates here.
    /// </summary>
    /// <param name="datagram">The whole v3 message.</param>
    /// <param name="userLookup">Resolves (authoritativeEngineId, userName) to localized credentials, or null.</param>
    /// <param name="authenticated">Whether the message authenticated under the resolved key.</param>
    /// <param name="decrypted">Whether an encrypted scopedPDU was decrypted.</param>
    public static V3Message Decode(ReadOnlyMemory<byte> datagram, Func<ReadOnlyMemory<byte>, string, UsmCredentials?> userLookup, out bool authenticated, out bool decrypted)
    {
        ArgumentNullException.ThrowIfNull(userLookup);
        authenticated = false;
        decrypted = false;
        // Read the datagram WHERE IT IS. The transport already copied it out of the shared receive buffer,
        // and a second whole-message array here bought nothing — every read below is a slice.
        ReadOnlySpan<byte> bytes = datagram.Span;

        var reader = new BerReader(bytes);
        BerReader msg = reader.ReadConstructed(Seq);
        if (PduCodec.ReadInteger(ref msg) != 3) throw new BerException("not an SNMPv3 message");

        BerReader header = msg.ReadConstructed(Seq);
        int messageId = Bounded(PduCodec.ReadInteger(ref header), "msgID");
        int maxSize = Bounded(PduCodec.ReadInteger(ref header), "msgMaxSize");
        header.ReadTlv(out ReadOnlySpan<byte> flagsContent);
        byte flags = flagsContent.Length > 0 ? flagsContent[0] : (byte)0;
        // RFC 3412 §7.2 step 5: a msgSecurityModel this engine does not implement is counted
        // (snmpUnknownSecurityModels) and the message discarded — this codec IS the USM (3) codec, so any
        // other model is undecodable here, the same outcome as a malformed envelope.
        long securityModel = PduCodec.ReadInteger(ref header);
        if (securityModel != UsmSecurityModel)
            throw new FormatException($"msgSecurityModel {securityModel} is not USM (3) (RFC 3412 §7.2 step 5)");
        bool auth = (flags & 1) != 0;
        bool priv = (flags & 2) != 0;
        bool reportable = (flags & 4) != 0;
        if (priv && !auth) throw new FormatException("illegal msgFlags: privFlag without authFlag (RFC 3412 §7.2)");

        msg.ReadTlv(out ReadOnlySpan<byte> secContent);
        var usmReader = new BerReader(secContent);
        BerReader usm = usmReader.ReadConstructed(Seq);
        // The decode is the trust boundary, so each attacker-controlled USM field is read THROUGH its spec
        // length — the bound is part of the read, not a check bolted on after. Every USM security field has
        // the same shape: EMPTY (the optional/discovery form) or a length in [min,max] (see ReadUsmField),
        // so one primitive expresses all four and an oversized field can never reach an allocation or a
        // constant-time compare. engineID 5–32 (RFC 3411 §5), msgUserName ≤ 32 (RFC 3414 §2.4),
        // msgAuthenticationParameters ≤ 48 (SHA-512's HMAC), msgPrivacyParameters 8 (RFC 3826 §3.1.2.1).
        byte[] engineId = ReadUsmField(ref usm, 5, 32, "msgAuthoritativeEngineID").ToArray();
        int boots = Bounded(PduCodec.ReadInteger(ref usm), "msgAuthoritativeEngineBoots");
        int time = Bounded(PduCodec.ReadInteger(ref usm), "msgAuthoritativeEngineTime");
        string user = SnmpText.DecodeIdentity(ReadUsmField(ref usm, 1, 32, "msgUserName"), "msgUserName");
        byte[] authParams = ReadUsmField(ref usm, 1, 48, "msgAuthenticationParameters").ToArray();
        byte[] privParams = ReadUsmField(ref usm, 8, 8, "msgPrivacyParameters").ToArray();

        UsmCredentials? credentials = userLookup(engineId, user);

        if (auth && credentials is { Auth: not AuthProtocol.None })
        {
            (int offset, int length) = LocateAuthParams(bytes);
            // THIS copy is load-bearing and stays: RFC 3414 §6.3.2 computes the MAC over the message exactly
            // as received with msgAuthenticationParameters zeroed, so the digest needs a mutable copy of the
            // received bytes — it cannot be computed over a slice of the immutable original.
            byte[] copy = datagram.ToArray();
            Array.Clear(copy, offset, length);   // zero the auth field, as the sender did before signing
            byte[] mac = UsmCrypto.Authenticate(credentials.Auth, credentials.AuthKey.Span, copy);
            authenticated = UsmCrypto.VerifyMac(authParams, mac);
        }

        msg.ReadTlv(out ReadOnlySpan<byte> dataContent);
        ScopedPdu? scopedPdu = null;
        if (!priv)
        {
            var scoped = new BerReader(dataContent); // dataContent is the ScopedPDU SEQUENCE's content
            scopedPdu = ReadScopedPdu(ref scoped);
        }
        // RFC 3414 §3.2: authentication (step 6) precedes decryption (step 8). Ciphertext that did not
        // authenticate under the user's key is never opened — a forger must not be able to drive the cipher
        // with chosen input, and the payload is worthless without the MAC anyway — and a user without a
        // privacy key cannot open it at all (step 5, unsupportedSecLevels, is the engine's call). Both leave
        // the scoped PDU ABSENT rather than throwing, because the engine still needs the envelope to answer.
        else if (authenticated && credentials is { Priv: not PrivProtocol.None })
        {
            try
            {
                byte[] plaintext = credentials.Priv switch
                {
                    PrivProtocol.Aes128 or PrivProtocol.Aes192 or PrivProtocol.Aes256
                        or PrivProtocol.Aes192Reeder or PrivProtocol.Aes256Reeder
                        => UsmCrypto.DecryptAes(credentials.Priv, credentials.PrivKey.Span, boots, time, privParams, dataContent),
                    PrivProtocol.Des => UsmCrypto.DecryptDes(credentials.PrivKey.Span, privParams, dataContent),
                    _ => throw new BerException("unknown privacy protocol"),
                };
                var sp = new BerReader(plaintext);
                BerReader scoped = sp.ReadConstructed(Seq);
                scopedPdu = ReadScopedPdu(ref scoped);
                decrypted = true;
            }
            // Step 8's "decryption fails": a salt or key that does not open the payload, a ciphertext of the
            // wrong shape, or plaintext that is not a scoped PDU. The MAC verified, so the sender is who they
            // say — the engine answers usmStatsDecryptionErrors rather than dropping a message it can name.
            catch (Exception ex) when (ex is BerException or FormatException or ArgumentException
                                          or System.Security.Cryptography.CryptographicException)
            {
                scopedPdu = null;
            }
        }

        return new V3Message
        {
            MessageId = messageId,
            MaxSize = maxSize,
            Reportable = reportable,
            SecurityLevel = priv ? SnmpSecurityLevel.AuthPriv : auth ? SnmpSecurityLevel.AuthNoPriv : SnmpSecurityLevel.NoAuthNoPriv,
            Security = new UsmSecurityParameters
            {
                EngineId = engineId,
                EngineBoots = boots,
                EngineTime = time,
                UserName = user,
                AuthParameters = authParams,
                PrivParameters = privParams,
            },
            ScopedPdu = scopedPdu,
        };
    }

    // The scopedPDU SEQUENCE's content: contextEngineID, contextName, then the PDU (RFC 3412 §6.8).
    private static ScopedPdu ReadScopedPdu(ref BerReader scoped)
    {
        scoped.ReadTlv(out ReadOnlySpan<byte> ctxEngineSpan);
        byte[] contextEngineId = ctxEngineSpan.ToArray();
        scoped.ReadTlv(out ReadOnlySpan<byte> ctxNameSpan);
        string contextName = SnmpText.DecodeIdentity(ctxNameSpan, "contextName");
        if (!scoped.TryReadHeader(out AsnTag pduTag, out int pduLen)) throw new BerException("scopedPDU: missing PDU");
        Pdu pdu = PduCodec.ReadPdu(pduTag, scoped.ReadContent(pduLen));
        return new ScopedPdu { ContextEngineId = contextEngineId, ContextName = contextName, Pdu = pdu };
    }

    private static byte[] EncodeScopedPdu(ScopedPdu scoped, ReadOnlyMemory<byte> fallbackEngineId)
    {
        ReadOnlyMemory<byte> contextEngineId = scoped.ContextEngineId.Length > 0 ? scoped.ContextEngineId : fallbackEngineId;
        // Pooled, exactly like the v1/v2c encoder (BerSnmpCodec.Encode): a 64 KB scratch on every v3 encode
        // would be a fresh LOH allocation per request. The scoped PDU escapes as its own right-sized array.
        byte[] rent = ArrayPool<byte>.Shared.Rent(65535);
        try
        {
            var w = new BerWriter(rent);
            int mark = w.Length;
            PduCodec.WritePdu(ref w, scoped.Pdu);                   // last field → written first
            w.WriteOctetString(AdminString.GetBytes(scoped.ContextName));
            w.WriteOctetString(contextEngineId.Span);
            w.WriteHeader(Seq, w.Length - mark);
            return w.Encoded.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rent);
        }
    }

    // ---- index-based locator for the auth-parameters splice (exact byte offset) ----

    /// <summary>
    /// Read one USM security field through its spec length: the octet string is EMPTY (the discovery /
    /// optional form) or its length is in <c>[min,max]</c>; anything else is rejected here, at the decode,
    /// before the value can reach a lookup, an allocation, or a constant-time compare. The bound is part of
    /// the read, which is why the four fields share one primitive instead of four bolted-on length checks.
    /// </summary>
    /// <summary>
    /// An <c>INTEGER</c> the v3 header declares as an <see cref="int"/>, refused as a decode error when the
    /// wire says otherwise.
    /// </summary>
    /// <remarks>
    /// RFC 3412 bounds <c>msgID</c>, <c>msgMaxSize</c>, <c>msgAuthoritativeEngineBoots</c> and
    /// <c>msgAuthoritativeEngineTime</c> to 0..2³¹-1, so a larger value is a malformed message. It was read
    /// with <c>checked((int)…)</c>, which raises <see cref="OverflowException"/> — an arithmetic fault
    /// escaping a decoder, on the <b>pre-authentication</b> path, past a receive loop that catches decode
    /// errors (A18). The bound is the protocol's, so the refusal is the protocol's too.
    /// </remarks>
    /// <param name="value">The decoded integer.</param>
    /// <param name="field">The field's name, for the message.</param>
    private static int Bounded(long value, string field)
        => value is >= 0 and <= int.MaxValue
            ? (int)value
            : throw new BerException($"{field} is {value}, outside RFC 3412's 0..2147483647");

    private static ReadOnlySpan<byte> ReadUsmField(ref BerReader usm, int min, int max, string field)
    {
        usm.ReadTlv(out ReadOnlySpan<byte> span);
        if (span.Length != 0 && (span.Length < min || span.Length > max))
            throw new FormatException($"{field} must be empty or {min}–{max} octets, found {span.Length}");
        return span;
    }

    private static (int offset, int length) LocateAuthParams(ReadOnlySpan<byte> message)
    {
        int i = 0;
        (int msgContent, _) = ReadTagLen(message, ref i, Seq);
        int j = msgContent;
        SkipTlv(message, ref j);                                    // msgVersion
        SkipTlv(message, ref j);                                    // msgGlobalData
        (int secStart, _) = ReadTagLen(message, ref j, OctetString); // msgSecurityParameters
        int k = secStart;
        (int usmContent, _) = ReadTagLen(message, ref k, Seq);      // USM SEQUENCE
        int u = usmContent;                                         // descend into the USM fields
        SkipTlv(message, ref u);                                    // engineId
        SkipTlv(message, ref u);                                    // boots
        SkipTlv(message, ref u);                                    // time
        SkipTlv(message, ref u);                                    // userName
        return ReadTagLen(message, ref u, OctetString);            // authParameters content
    }

    private static (int contentStart, int contentLength) ReadTagLen(ReadOnlySpan<byte> b, ref int i, byte expectedTag)
    {
        if (i >= b.Length || b[i] != expectedTag) throw new BerException($"v3: expected tag 0x{expectedTag:X2} at offset {i}");
        i++;
        int length = ReadLength(b, ref i);
        int start = i;
        i += length;
        if (i > b.Length) throw new BerException("v3: TLV length exceeds buffer");
        return (start, length);
    }

    private static void SkipTlv(ReadOnlySpan<byte> b, ref int i)
    {
        i++;
        int length = ReadLength(b, ref i);
        i += length;
    }

    private static int ReadLength(ReadOnlySpan<byte> b, ref int i)
    {
        byte first = b[i++];
        if (first < 0x80) return first;
        int n = first & 0x7F;
        if (n is 0 or > 4) throw new BerException("v3: bad length form");
        int length = 0;
        for (int k = 0; k < n; k++) length = (length << 8) | b[i++];
        return length;
    }
}
