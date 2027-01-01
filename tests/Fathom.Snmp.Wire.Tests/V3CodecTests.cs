// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

public sealed class V3CodecTests
{
    private static readonly byte[] EngineId = Convert.FromHexString("80001f8880e9e5f0aabbccdd01");
    private static readonly byte[] Salt = Convert.FromHexString("00000001cafebabe");

    private static UsmCredentials Credentials(AuthProtocol auth, PrivProtocol priv) => new()
    {
        UserName = "fathom-admin",
        Auth = auth,
        AuthKey = auth == AuthProtocol.None ? Array.Empty<byte>() : UsmCrypto.PasswordToKey(auth, Encoding.ASCII.GetBytes("authpass-01"), EngineId),
        Priv = priv,
        PrivKey = priv == PrivProtocol.None ? Array.Empty<byte>() : UsmCrypto.PasswordToKey(auth, Encoding.ASCII.GetBytes("privpass-01"), EngineId),
    };

    private static V3Message SampleMessage() => new()
    {
        MessageId = 271828,
        Security = new UsmSecurityParameters { EngineId = EngineId, EngineBoots = 7, EngineTime = 123456, UserName = "fathom-admin" },
        ScopedPdu = new ScopedPdu
        {
            ContextEngineId = EngineId,
            Pdu = new Pdu
            {
                Type = PduType.GetRequest,
                RequestId = 55,
                Varbinds = new[] { new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null) },
            },
        },
    };

    // ─────────────────────────────────────────────────────────────────────────────────────────────
    // The decode is the trust boundary: every USM field an attacker controls is bounded to its spec
    // maximum BEFORE it is allocated, looked up, or fed to a compare. A field over the limit is a
    // malformed message (FormatException → the agent drops it), never a large-but-valid one.
    // ─────────────────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void An_over_length_user_name_is_rejected_at_decode_before_any_lookup()
    {
        // The wire username comes from the credentials, so that is where the over-length name goes.
        var creds = Credentials(AuthProtocol.None, PrivProtocol.None) with { UserName = new string('a', 33) };  // RFC 3414 §2.4: ≤ 32
        byte[] wire = V3Codec.Encode(SampleMessage(), creds, Salt);

        bool lookupRan = false;
        var ex = Assert.Throws<FormatException>(() =>
            V3Codec.Decode(wire, _ => { lookupRan = true; return null; }, out _, out _));
        Assert.Contains("msgUserName", ex.Message);
        Assert.False(lookupRan, "the oversized name was rejected before the credential lookup ran");
    }

    /// <summary>
    /// <b>The privacy salt is exactly eight octets, not at most eight.</b> RFC 3826 §3.1.2.1 fixes the
    /// length, and both the DES and AES constructions read all eight to build the IV — a shorter one is not
    /// a smaller salt, it is a message that cannot be decrypted as specified. The encoder refuses to build
    /// one, which is the right place for the rule on the way out.
    /// </summary>
    /// <remarks>
    /// The matching rule on the way <i>in</i> — the decoder's exactly-8 bound on
    /// <c>msgPrivacyParameters</c> — is **not** pinned by this test and could not be, because the encoder
    /// refuses to produce the malformed datagram it would need. Mutation shows that inbound bound is
    /// undefended: relaxing it to 0..64 breaks nothing. Reaching it needs a raw v3 datagram the fixture has
    /// no way to build, which is recorded as H18 in the September 2026 review — an inbound defence that only a
    /// hostile peer exercises cannot be tested by a fixture that can only speak correctly.
    /// </remarks>
    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(16)]
    public void A_privacy_salt_that_is_not_exactly_eight_octets_is_refused_at_encode(int saltLength)
    {
        UsmCredentials creds = Credentials(AuthProtocol.HmacSha1, PrivProtocol.Aes128);

        Assert.Throws<ArgumentException>(() => V3Codec.Encode(SampleMessage(), creds, new byte[saltLength]));
    }

    /// <summary>
    /// <b>G7 — the digest fields are decode outputs, and the type now says so.</b> The earlier form of this
    /// test asserted that a caller-supplied <c>AuthParameters</c> reached the wire. That would be the *worse*
    /// behaviour: msgAuthenticationParameters is an HMAC over the whole encoded message, so a value handed in
    /// before encoding cannot be correct, and honouring it would let a caller dictate the field that
    /// authenticates the message.
    /// <para>
    /// The defect was never "the codec ignores what it is given" — that part was right. It was that the type
    /// let a caller state something meaningless while its own documentation claimed the codec filled it. The
    /// setters are <see langword="internal"/> now, so the codec fills them and a caller cannot; this asserts
    /// the shape rather than a behaviour, because the behaviour is no longer reachable to test.
    /// </para>
    /// </summary>
    [Fact]
    public void The_security_parameters_are_decode_outputs_a_caller_cannot_supply()
    {
        System.Reflection.PropertyInfo auth = typeof(UsmSecurityParameters).GetProperty(nameof(UsmSecurityParameters.AuthParameters))!;
        System.Reflection.PropertyInfo priv = typeof(UsmSecurityParameters).GetProperty(nameof(UsmSecurityParameters.PrivParameters))!;

        Assert.False(auth.SetMethod!.IsPublic, "a caller must not be able to state the message's own HMAC");
        Assert.False(priv.SetMethod!.IsPublic, "a caller must not be able to state the privacy salt");
    }

    [Fact]
    public void An_over_length_engine_id_is_rejected_at_decode()
    {
        var oversized = SampleMessage() with
        {
            Security = new UsmSecurityParameters { EngineId = new byte[33], UserName = "fathom-admin" },   // RFC 3411 §5: ≤ 32
        };
        byte[] wire = V3Codec.Encode(oversized, Credentials(AuthProtocol.None, PrivProtocol.None), Salt);

        var ex = Assert.Throws<FormatException>(() => V3Codec.Decode(wire, _ => null, out _, out _));
        Assert.Contains("EngineID", ex.Message);
    }

    [Fact]
    public void A_short_but_non_empty_engine_id_is_rejected_not_treated_as_discovery()
    {
        // 1–4 octets is neither a discovery probe (0) nor a valid engine ID (5–32): malformed, dropped.
        var malformed = SampleMessage() with
        {
            Security = new UsmSecurityParameters { EngineId = new byte[2], UserName = "fathom-admin" },
        };
        byte[] wire = V3Codec.Encode(malformed, Credentials(AuthProtocol.None, PrivProtocol.None), Salt);

        Assert.Throws<FormatException>(() => V3Codec.Decode(wire, _ => null, out _, out _));
    }

    [Fact]
    public void A_zero_length_engine_id_still_decodes_because_discovery_sends_one()
    {
        // The empty-engineID discovery probe (RFC 3414 §4) is legitimate: the floor is checked only when
        // the field is non-empty, so a bound must not break discovery.
        var probe = SampleMessage() with
        {
            Security = new UsmSecurityParameters { EngineId = Array.Empty<byte>(), UserName = string.Empty },
        };
        byte[] wire = V3Codec.Encode(probe, Credentials(AuthProtocol.None, PrivProtocol.None), Salt);

        V3Message back = V3Codec.Decode(wire, _ => null, out _, out _);
        Assert.Equal(0, back.Security.EngineId.Length);
    }

    [Fact]
    public void The_bounds_do_not_reject_a_legitimate_maximum_length_name()
    {
        // Exactly 32 is valid — the bound rejects 33, not 32 (an off-by-one here would break real users).
        var creds = Credentials(AuthProtocol.None, PrivProtocol.None) with { UserName = new string('u', 32) };
        byte[] wire = V3Codec.Encode(SampleMessage(), creds, Salt);

        V3Message back = V3Codec.Decode(wire, _ => null, out _, out _);
        Assert.Equal(32, back.Security.UserName.Length);
    }

    [Theory]
    [InlineData(AuthProtocol.None, PrivProtocol.None)]     // noAuthNoPriv
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.None)] // authNoPriv
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.None)]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.Aes128)] // authPriv (AES)
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.Aes128)]
    [InlineData(AuthProtocol.HmacMd5, PrivProtocol.Des)]     // authPriv (DES)
    public void A_v3_message_round_trips_at_every_security_level(AuthProtocol auth, PrivProtocol priv)
    {
        UsmCredentials credentials = Credentials(auth, priv);
        byte[] wire = V3Codec.Encode(SampleMessage(), credentials, Salt);

        V3Message back = V3Codec.Decode(wire, _ => credentials, out bool authenticated, out bool decrypted);

        Assert.Equal(auth != AuthProtocol.None, authenticated);
        Assert.Equal(priv != PrivProtocol.None, decrypted);
        Assert.Equal(271828, back.MessageId);
        Assert.Equal("fathom-admin", back.Security.UserName);
        Assert.Equal(7, back.Security.EngineBoots);
        Assert.NotNull(back.ScopedPdu);
        Assert.Equal(PduType.GetRequest, back.ScopedPdu.Pdu.Type);
        Assert.Equal(55, back.ScopedPdu.Pdu.RequestId);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), back.ScopedPdu.Pdu.Varbinds[0].Oid);
    }

    [Fact]
    public void The_encrypted_payload_does_not_leak_the_plaintext_oid()
    {
        UsmCredentials credentials = Credentials(AuthProtocol.HmacSha1, PrivProtocol.Aes128);
        byte[] wire = V3Codec.Encode(SampleMessage(), credentials, Salt);

        // The sysName instance OID 1.3.6.1.2.1.1.5.0 encodes to 2b0601020101050 0; in an encrypted
        // message the scopedPDU (and thus this OID) must not appear in cleartext on the wire.
        byte[] plaintextOid = Convert.FromHexString("2b06010201010500");
        Assert.True(IndexOf(wire, plaintextOid) < 0);

        // Sanity: the SAME message sent noAuthNoPriv DOES expose the OID, so the check is meaningful.
        byte[] clear = V3Codec.Encode(SampleMessage(), Credentials(AuthProtocol.None, PrivProtocol.None), Salt);
        Assert.True(IndexOf(clear, plaintextOid) >= 0);
    }

    [Fact]
    public void Tampering_with_any_byte_fails_authentication()
    {
        UsmCredentials credentials = Credentials(AuthProtocol.HmacSha256, PrivProtocol.None);
        byte[] wire = V3Codec.Encode(SampleMessage(), credentials, Salt);

        wire[^3] ^= 0x01; // flip a bit in the scopedPDU

        V3Codec.Decode(wire, _ => credentials, out bool authenticated, out _);
        Assert.False(authenticated);
    }

    [Fact]
    public void An_unknown_user_does_not_authenticate_but_plaintext_still_parses()
    {
        UsmCredentials credentials = Credentials(AuthProtocol.HmacSha1, PrivProtocol.None);
        byte[] wire = V3Codec.Encode(SampleMessage(), credentials, Salt);

        V3Message back = V3Codec.Decode(wire, _ => null, out bool authenticated, out bool decrypted);

        Assert.False(authenticated);
        Assert.False(decrypted);
        Assert.Equal("fathom-admin", back.Security.UserName);   // header still readable
    }

    [Fact]
    public void An_encrypted_message_for_an_unknown_user_decodes_with_an_absent_scoped_pdu()
    {
        // The envelope is still needed (the engine answers usmStatsUnknownUserNames from it), so a payload
        // nobody can open is ABSENT, not an exception: RFC 3414 §3.2 step 4 wants a Report, not silence.
        UsmCredentials credentials = Credentials(AuthProtocol.HmacSha1, PrivProtocol.Aes128);
        byte[] wire = V3Codec.Encode(SampleMessage(), credentials, Salt);

        V3Message back = V3Codec.Decode(wire, _ => null, out bool authenticated, out bool decrypted);

        Assert.False(authenticated);
        Assert.False(decrypted);
        Assert.Null(back.ScopedPdu);
        Assert.Equal("fathom-admin", back.Security.UserName);
    }

    [Fact]
    public void Ciphertext_that_fails_authentication_is_never_decrypted()
    {
        // RFC 3414 §3.2: step 6 (authenticate) comes before step 8 (decrypt). The decoder holds the RIGHT
        // privacy key here — only the auth key is wrong — so the one thing standing between the ciphertext
        // and the plaintext is the step order. A decoder that decrypted first would hand back the PDU.
        UsmCredentials sender = Credentials(AuthProtocol.HmacSha256, PrivProtocol.Aes128);
        byte[] wire = V3Codec.Encode(SampleMessage(), sender, Salt);
        var wrongAuthKey = sender with { AuthKey = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, Encoding.ASCII.GetBytes("not-the-auth-pass"), EngineId) };

        V3Message back = V3Codec.Decode(wire, _ => wrongAuthKey, out bool authenticated, out bool decrypted);

        Assert.False(authenticated);
        Assert.False(decrypted);
        Assert.Null(back.ScopedPdu);
        Assert.Equal(SnmpSecurityLevel.AuthPriv, back.SecurityLevel);       // the flags are still read
    }

    /// <summary>
    /// <b>Nor is its key derived.</b> A trap receiver localizes a user's keys to whichever engine a datagram
    /// names before the MAC can be checked — checking it is what the localized key is for — and the privacy
    /// key was derived with them. Under the Reeder AES-192/256 extension over MD5 or SHA-1 that key re-runs
    /// RFC 3414's megabyte expansion per engine, so every forged trap naming a known user bought one. The
    /// privacy key is step 8's, and is derived when a message has got that far.
    /// </summary>
    /// <remarks>
    /// Stated without a stopwatch. The user's privacy protocol here is one nothing can derive a key for, so
    /// the derivation throws whenever it runs: a forged message still decodes — unauthenticated, unopened —
    /// and asking for the key shows the derivation it never reached is the throwing one.
    /// </remarks>
    [Fact]
    public void A_message_that_fails_authentication_never_derives_its_users_privacy_key()
    {
        var user = new UsmUser
        {
            UserName = "fathom-admin",
            Auth = AuthProtocol.HmacSha256,
            AuthPassword = "authpass-01",
            Priv = (PrivProtocol)99,
            PrivPassword = "privpass-01",
        };
        byte[] ku = UsmCrypto.Ku(AuthProtocol.HmacSha256, "authpass-01");
        var keys = new UsmUserKeys(user, authKu: ku, privKu: ku);
        UsmCredentials forger = Credentials(AuthProtocol.HmacSha256, PrivProtocol.Aes128) with
        {
            AuthKey = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, Encoding.ASCII.GetBytes("not-the-auth-pass"), EngineId),
        };
        byte[] wire = V3Codec.Encode(SampleMessage(), forger, Salt);

        V3Message back = V3Codec.Decode(wire, (engineId, _) => keys.Localize(engineId.Span), out bool authenticated, out bool decrypted);

        Assert.False(authenticated);
        Assert.False(decrypted);
        Assert.Null(back.ScopedPdu);
        Assert.Throws<ArgumentOutOfRangeException>(() => keys.Localize(EngineId).PrivKey);
    }

    [Fact]
    public void An_authenticated_message_whose_privacy_key_does_not_open_it_has_an_absent_scoped_pdu()
    {
        // Step 8's "decryption fails": the MAC verifies (the sender is who they say), the payload is noise.
        // Absent, not thrown — the engine answers usmStatsDecryptionErrors, which needs the envelope.
        UsmCredentials sender = Credentials(AuthProtocol.HmacSha256, PrivProtocol.Aes128);
        byte[] wire = V3Codec.Encode(SampleMessage(), sender, Salt);
        var wrongPrivKey = sender with { PrivKey = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, Encoding.ASCII.GetBytes("not-the-priv-pass"), EngineId) };

        V3Message back = V3Codec.Decode(wire, _ => wrongPrivKey, out bool authenticated, out bool decrypted);

        Assert.True(authenticated);
        Assert.False(decrypted);
        Assert.Null(back.ScopedPdu);
    }

    [Theory]
    [InlineData(AuthProtocol.None, PrivProtocol.None, SnmpSecurityLevel.NoAuthNoPriv)]
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.None, SnmpSecurityLevel.AuthNoPriv)]
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.Aes128, SnmpSecurityLevel.AuthPriv)]
    public void The_decoded_security_level_is_the_one_the_msgFlags_carry(AuthProtocol auth, PrivProtocol priv, SnmpSecurityLevel expected)
    {
        // RFC 3412 §6.4: securityLevel is a fact about the RECEIVED flags, which the engine needs before it
        // can judge (§3.2 step 5) whether the user is provisioned for it — independent of any lookup.
        UsmCredentials credentials = Credentials(auth, priv);
        byte[] wire = V3Codec.Encode(SampleMessage(), credentials, Salt);

        V3Message back = V3Codec.Decode(wire, _ => null, out _, out _);

        Assert.Equal(expected, back.SecurityLevel);
    }

    [Fact]
    public void A_message_whose_security_model_is_not_USM_is_rejected_at_decode()
    {
        // RFC 3412 §7.2 step 5: an unrecognized msgSecurityModel is discarded. msgFlags is the OCTET STRING
        // right before it in msgGlobalData, so the model's value byte is found by that anchor and patched.
        byte[] wire = V3Codec.Encode(SampleMessage(), Credentials(AuthProtocol.None, PrivProtocol.None), Salt);
        int flags = wire.AsSpan().IndexOf(new byte[] { 0x04, 0x01, 0x04, 0x02, 0x01, 0x03 });   // flags=reportable, model=3
        Assert.True(flags >= 0, "the msgGlobalData tail was not where RFC 3412 §6 puts it");
        wire[flags + 5] = 0x02;                                                                   // SNMPv2c's model, in a v3 envelope

        var ex = Assert.Throws<FormatException>(() => V3Codec.Decode(wire, _ => null, out _, out _));
        Assert.Contains("msgSecurityModel", ex.Message);
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
                if (haystack[i + j] != needle[j]) { match = false; break; }
            if (match) return i;
        }
        return -1;
    }

    [Fact]
    public void Usm_and_tsm_require_the_minimum_advertised_size_and_a_complete_message()
    {
        var credentials = Credentials(AuthProtocol.None, PrivProtocol.None);
        V3Message small = SampleMessage() with { MaxSize = 483 };
        Assert.Throws<Fathom.Asn.BerException>(() => V3Codec.Decode(V3Codec.Encode(small, credentials, Salt), _ => credentials, out _, out _));
        Assert.Throws<Fathom.Asn.BerException>(() => TsmCodec.Decode(TsmCodec.Encode(small)));
        V3Message minimum = small with { MaxSize = 484 };
        byte[] usm = V3Codec.Encode(minimum, credentials, Salt);
        byte[] tsm = TsmCodec.Encode(minimum);
        Assert.Equal(484, V3Codec.Decode(usm, _ => credentials, out _, out _).MaxSize);
        Assert.Equal(484, TsmCodec.Decode(tsm).MaxSize);
        Assert.Throws<Fathom.Asn.BerException>(() => V3Codec.Decode(usm.Append((byte)0).ToArray(), _ => credentials, out _, out _));
        Assert.Throws<Fathom.Asn.BerException>(() => TsmCodec.Decode(tsm.Append((byte)0).ToArray()));
    }

    [Fact]
    public void Tsm_requires_an_octet_string_for_flags_and_empty_security_parameters()
    {
        byte[] original = TsmCodec.Encode(SampleMessage() with { SecurityLevel = SnmpSecurityLevel.AuthPriv, Reportable = false });
        int flags = original.AsSpan().IndexOf(new byte[] { 4, 1, 3, 2, 1, 4, 4, 0 });
        Assert.True(flags > 0);
        foreach (int wrongTag in new[] { flags, flags + 6, flags + 8 })
        {
            byte[] encoded = (byte[])original.Clone();
            encoded[wrongTag] = 2;
            Assert.Throws<Fathom.Asn.BerException>(() => TsmCodec.Decode(encoded));
        }
    }

    [Fact]
    public void TruthValue_and_application_types_have_unambiguous_conversions()
    {
        Assert.Equal(2, SnmpValue.From(false, SmiType.Integer).As<int>());
        Assert.True(SnmpValue.From(true, SmiType.Integer).As<bool>());
        Assert.False(SnmpValue.Integer(2).As<bool>());
        Assert.Throws<InvalidCastException>(() => SnmpValue.Integer(0).As<bool>());
        Assert.Throws<InvalidCastException>(() => SnmpValue.OctetString([1, 2, 3, 4]).As<IpAddress>());
    }

    [Flags]
    private enum SignedMask : int { High = int.MinValue }

    [Fact]
    public void Signed_flags_keep_their_declared_width()
    {
        SnmpValue value = SnmpValue.From(SignedMask.High, SmiType.OctetString);
        Assert.Equal(new byte[] { 0, 0, 0, 1 }, value.As<byte[]>());
        Assert.Equal(SignedMask.High, value.As<SignedMask>());
        Assert.Throws<InvalidCastException>(() => SnmpValue.OctetString([0, 0, 0, 0, 0, 0, 0, 0, 1]).As<SignedMask>());
    }
}
