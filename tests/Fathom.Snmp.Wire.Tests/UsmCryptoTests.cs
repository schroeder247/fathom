// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

public sealed class UsmCryptoTests
{
    // RFC 3414 Appendix A.3: password "maplesyrup", authoritative engineID 0x00...0002.
    private static readonly byte[] EngineId = Convert.FromHexString("000000000000000000000002");
    private static readonly byte[] Password = Encoding.ASCII.GetBytes("maplesyrup");

    [Fact]
    public void PasswordToKey_matches_the_RFC3414_MD5_localized_key_vector()
    {
        byte[] kul = UsmCrypto.PasswordToKey(AuthProtocol.HmacMd5, Password, EngineId);
        Assert.Equal("526f5eed9fcce26f8964c2930787d82b", Convert.ToHexString(kul).ToLowerInvariant());
    }

    [Fact]
    public void PasswordToKey_matches_the_RFC3414_SHA1_localized_key_vector()
    {
        byte[] kul = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha1, Password, EngineId);
        Assert.Equal("6695febc9288e36282235fc7151f128497b38f3f", Convert.ToHexString(kul).ToLowerInvariant());
    }

    [Fact]
    public void PasswordToKey_is_engine_specific()
    {
        byte[] a = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha1, Password, EngineId);
        byte[] b = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha1, Password, Convert.FromHexString("000000000000000000000003"));
        Assert.NotEqual(Convert.ToHexString(a), Convert.ToHexString(b));   // localization binds the key to the engine
    }

    [Theory]
    [InlineData(AuthProtocol.HmacMd5, 12)]
    [InlineData(AuthProtocol.HmacSha1, 12)]
    [InlineData(AuthProtocol.HmacSha224, 16)]
    [InlineData(AuthProtocol.HmacSha256, 24)]
    [InlineData(AuthProtocol.HmacSha384, 32)]
    [InlineData(AuthProtocol.HmacSha512, 48)]
    public void Authenticate_truncates_the_hmac_to_the_protocol_length(AuthProtocol protocol, int expectedLength)
    {
        byte[] key = UsmCrypto.PasswordToKey(protocol, Password, EngineId);
        byte[] mac = UsmCrypto.Authenticate(protocol, key, Encoding.ASCII.GetBytes("the whole message"));
        Assert.Equal(expectedLength, mac.Length);
        Assert.Equal(expectedLength, UsmCrypto.AuthParametersLength(protocol));
    }

    [Fact]
    public void Authenticate_agrees_with_a_direct_bcl_hmac_oracle()
    {
        byte[] key = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha1, Password, EngineId);
        byte[] message = Encoding.ASCII.GetBytes("scoped pdu bytes go here");

        byte[] mac = UsmCrypto.Authenticate(AuthProtocol.HmacSha1, key, message);

        byte[] oracle = new HMACSHA1(key).ComputeHash(message)[..12];
        Assert.Equal(Convert.ToHexString(oracle), Convert.ToHexString(mac));
    }

    [Fact]
    public void VerifyMac_is_true_for_a_matching_tag_and_false_otherwise()
    {
        byte[] key = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, Password, EngineId);
        byte[] message = Encoding.ASCII.GetBytes("m");
        byte[] mac = UsmCrypto.Authenticate(AuthProtocol.HmacSha256, key, message);

        Assert.True(UsmCrypto.VerifyMac(mac, UsmCrypto.Authenticate(AuthProtocol.HmacSha256, key, message)));
        byte[] tampered = (byte[])mac.Clone();
        tampered[0] ^= 0xFF;
        Assert.False(UsmCrypto.VerifyMac(mac, tampered));
    }

    [Fact]
    public void Aes128_encrypt_decrypt_round_trips_arbitrary_lengths()
    {
        byte[] key = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha1, Password, EngineId); // 20 bytes; first 16 → AES key
        byte[] salt = Convert.FromHexString("0000000100000001");
        foreach (int length in new[] { 1, 15, 16, 17, 60, 255 })
        {
            byte[] plaintext = RandomNumberGenerator.GetBytes(length);
            byte[] cipher = UsmCrypto.EncryptAes128(key, engineBoots: 1, engineTime: 42, salt, plaintext);
            byte[] back = UsmCrypto.DecryptAes128(key, engineBoots: 1, engineTime: 42, salt, cipher);

            Assert.Equal(length, cipher.Length);                       // stream cipher: no expansion
            Assert.Equal(Convert.ToHexString(plaintext), Convert.ToHexString(back));
        }
    }

    [Fact]
    public void Aes128_is_bound_to_the_engine_boots_and_time_in_the_iv()
    {
        byte[] key = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha1, Password, EngineId);
        byte[] salt = Convert.FromHexString("00000001abcdef01");
        byte[] plaintext = Encoding.ASCII.GetBytes("scoped-pdu-payload");

        byte[] a = UsmCrypto.EncryptAes128(key, engineBoots: 1, engineTime: 100, salt, plaintext);
        byte[] b = UsmCrypto.EncryptAes128(key, engineBoots: 1, engineTime: 101, salt, plaintext);
        Assert.NotEqual(Convert.ToHexString(a), Convert.ToHexString(b));   // engineTime feeds the IV
    }

    [Fact]
    public void Des_encrypt_decrypt_round_trips_through_the_padding()
    {
        byte[] key = UsmCrypto.PasswordToKey(AuthProtocol.HmacMd5, Password, EngineId); // 16 bytes: key + preIV
        byte[] salt = Convert.FromHexString("00000001deadbeef");
        byte[] plaintext = Encoding.ASCII.GetBytes("thirteen bytes"); // not a multiple of 8

        byte[] cipher = UsmCrypto.EncryptDes(key, salt, plaintext);
        byte[] back = UsmCrypto.DecryptDes(key, salt, cipher);

        Assert.Equal(0, cipher.Length % 8);
        Assert.Equal(Convert.ToHexString(plaintext), Convert.ToHexString(back.AsSpan(0, plaintext.Length).ToArray()));
    }

    // The wiring Fathom owns — IV composition, key slicing, MAC truncation — checked against the BCL
    // primitive configured the way the RFC describes it. A round-trip proves encrypt and decrypt agree with
    // each other; only an independent oracle proves they agree with the RFC.

    [Fact]
    public void Aes128_cfb_agrees_with_the_bcl_cipher_under_the_composed_iv()
    {
        // RFC 3826 §3.1.2.1: IV = engineBoots ‖ engineTime ‖ salt (big-endian), CFB with a 128-bit segment.
        byte[] localized = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha1, Password, EngineId);
        byte[] salt = Convert.FromHexString("00000001abcdef01");
        byte[] plaintext = RandomNumberGenerator.GetBytes(48);                 // block-aligned so the oracle needs no padding
        const int boots = 7, time = 123456;

        byte[] cipher = UsmCrypto.EncryptAes128(localized, boots, time, salt, plaintext);

        byte[] iv = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(iv.AsSpan(0, 4), boots);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(iv.AsSpan(4, 4), time);
        salt.CopyTo(iv, 8);
        using var aes = Aes.Create();
        aes.Key = localized[..16];
        byte[] oracle = aes.EncryptCfb(plaintext, iv, PaddingMode.None, feedbackSizeInBits: 128);
        Assert.Equal(Convert.ToHexString(oracle), Convert.ToHexString(cipher));
    }

    [Fact]
    public void Hmac_sha256_authentication_is_the_bcl_hmac_truncated_to_24_bytes()
    {
        // RFC 7860 §4.2.2: usmHMAC192SHA256AuthProtocol — the leftmost 192 bits of HMAC-SHA-256.
        byte[] key = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, Password, EngineId);
        byte[] message = Encoding.ASCII.GetBytes("whole message with the auth field zeroed");

        byte[] mac = UsmCrypto.Authenticate(AuthProtocol.HmacSha256, key, message);

        byte[] oracle = HMACSHA256.HashData(key, message)[..24];
        Assert.Equal(Convert.ToHexString(oracle), Convert.ToHexString(mac));
    }

    [Fact]
    public void Des_cbc_agrees_with_the_bcl_cipher_under_iv_preIV_xor_salt()
    {
        // RFC 3414 §8.1.1.1: the 16-byte localized key is 8 bytes of DES key then 8 of pre-IV; the IV is
        // pre-IV XOR salt, and the plaintext is zero-padded to a block multiple.
        byte[] localized = UsmCrypto.PasswordToKey(AuthProtocol.HmacMd5, Password, EngineId);   // exactly 16 bytes
        byte[] salt = Convert.FromHexString("00000001deadbeef");
        byte[] plaintext = RandomNumberGenerator.GetBytes(24);

        byte[] cipher = UsmCrypto.EncryptDes(localized, salt, plaintext);

        byte[] iv = new byte[8];
        for (int i = 0; i < 8; i++) iv[i] = (byte)(localized[8 + i] ^ salt[i]);
        using var des = DES.Create();
        des.Key = localized[..8];
        byte[] oracle = des.EncryptCbc(plaintext, iv, PaddingMode.None);
        Assert.Equal(Convert.ToHexString(oracle), Convert.ToHexString(cipher));
    }

    // The AES-192/256 key extension, pinned to vectors: the first 16 bytes of every row are the PUBLISHED
    // RFC 3414 A.3 localized key for "maplesyrup" @ engine 00...02, and the extensions were computed by an
    // independent transcription of pysnmp's two published algorithms (AbstractAesBlumenthal /
    // AbstractAesReeder). Blumenthal appends Hash(runningKey); Reeder re-expands and re-localizes. The two
    // dialects must NOT agree past the hash length — that disagreement is each vector's last line of defence.
    [Theory]
    [InlineData(AuthProtocol.HmacMd5, PrivProtocol.Aes192, "526f5eed9fcce26f8964c2930787d82bfa24a92467426c2f")]
    [InlineData(AuthProtocol.HmacMd5, PrivProtocol.Aes256, "526f5eed9fcce26f8964c2930787d82bfa24a92467426c2f4b09192be10dfaec")]
    [InlineData(AuthProtocol.HmacMd5, PrivProtocol.Aes192Reeder, "526f5eed9fcce26f8964c2930787d82b79eff44a90650ee0")]
    [InlineData(AuthProtocol.HmacMd5, PrivProtocol.Aes256Reeder, "526f5eed9fcce26f8964c2930787d82b79eff44a90650ee0a3a40abfac5acc12")]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.Aes192, "6695febc9288e36282235fc7151f128497b38f3f505e07eb")]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.Aes256, "6695febc9288e36282235fc7151f128497b38f3f505e07eb9af25568fa1f5dbe")]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.Aes192Reeder, "6695febc9288e36282235fc7151f128497b38f3f9b8b6d78")]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.Aes256Reeder, "6695febc9288e36282235fc7151f128497b38f3f9b8b6d78936ba6e7d19dfd9c")]
    public void The_extended_privacy_key_matches_the_cross_implementation_vectors(AuthProtocol auth, PrivProtocol priv, string expectedHex)
    {
        byte[] engineId = Convert.FromHexString("000000000000000000000002");

        byte[] key = UsmCrypto.DerivePrivKey(auth, priv, "maplesyrup", engineId);

        Assert.Equal(expectedHex, Convert.ToHexString(key).ToLowerInvariant());
        Assert.Equal(UsmCrypto.PrivKeyLength(priv), key.Length);
    }

    [Theory]
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.Aes256)]
    [InlineData(AuthProtocol.HmacSha512, PrivProtocol.Aes256)]
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.Aes192)]
    public void A_hash_at_least_as_long_as_the_cipher_key_needs_no_extension(AuthProtocol auth, PrivProtocol priv)
    {
        // SHA-256's 32 bytes already cover AES-256, so the extended key is the plain localized key
        // truncated — both dialects converge and the dialect choice stops mattering, by construction.
        byte[] engineId = Convert.FromHexString("000000000000000000000002");
        byte[] plain = UsmCrypto.PasswordToKey(auth, "maplesyrup", engineId);
        byte[] derived = UsmCrypto.DerivePrivKey(auth, priv, "maplesyrup", engineId);

        Assert.Equal(plain.Take(UsmCrypto.PrivKeyLength(priv)), derived);
    }

    /// <summary>
    /// <b>A user's keys, expanded once and localized per engine, are the keys its passphrase means at that
    /// engine</b> — the split a trap receiver lives on (M1): it meets one user under every sender's engine ID,
    /// so the 1 MB expansion must not run per engine, and the cheap localization must give the same key the
    /// all-in-one derivation does, for every privacy protocol (the Reeder extension included).
    /// </summary>
    [Theory]
    [InlineData(PrivProtocol.None)]
    [InlineData(PrivProtocol.Des)]
    [InlineData(PrivProtocol.Aes128)]
    [InlineData(PrivProtocol.Aes192)]
    [InlineData(PrivProtocol.Aes256)]
    [InlineData(PrivProtocol.Aes192Reeder)]
    [InlineData(PrivProtocol.Aes256Reeder)]
    public void A_users_expanded_keys_localize_to_what_its_passphrase_means_at_each_engine(PrivProtocol priv)
    {
        UsmUser user = priv == PrivProtocol.None
            ? UsmUsers.Define("u", x => x.WithAuth(AuthProtocol.HmacSha1, "auth-pass-2026"))
            : UsmUsers.Define("u", x => x.WithAuth(AuthProtocol.HmacSha1, "auth-pass-2026").WithPriv(priv, "priv-pass-2026"));
        UsmUserKeys keys = user.ExpandKeys();

        foreach (byte[] engine in new[] { Convert.FromHexString("80001F8880AABBCCDD"), Convert.FromHexString("8000634B0401020304") })
        {
            UsmCredentials localized = keys.Localize(engine);
            Assert.Equal(user.LocalizedAuthKey(engine), localized.AuthKey.ToArray());
            Assert.Equal(user.LocalizedPrivKey(engine), localized.PrivKey.ToArray());
            Assert.Equal(priv, localized.Priv);
        }
    }

    // ── what the host's cryptography offers ────────────────────────────────────────────────────────

    /// <summary>A host whose provider withholds MD5 and DES, as a FIPS-validated one does.</summary>
    private static UsmPrimitives WithoutMd5OrDes() => new(hash => hash != HashAlgorithmName.MD5, des: () => false);

    /// <summary>
    /// <b>A protocol the host cannot speak is refused where the user is validated, by user and by protocol.</b>
    /// RFC 3414's own protocols are built on MD5 and DES, which a FIPS-validated provider withholds; there the
    /// first key derived for such a user raised the provider's own exception from inside the derivation — on
    /// an agent, the engine building every user's keys, so every v3 user went unanswered. No test host is
    /// such a host, so the question is asked through the one place it is asked.
    /// </summary>
    [Theory]
    [InlineData(AuthProtocol.HmacMd5, PrivProtocol.None, "Auth is HmacMd5")]
    [InlineData(AuthProtocol.HmacMd5, PrivProtocol.Aes128, "Auth is HmacMd5")]
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.Des, "Priv is Des")]
    public void A_user_on_a_protocol_the_host_does_not_offer_is_refused_by_user_and_protocol(AuthProtocol auth, PrivProtocol priv, string named)
    {
        var user = new UsmUser
        {
            UserName = "legacy",
            Auth = auth,
            AuthPassword = "auth-pass-2026",
            Priv = priv,
            PrivPassword = priv is PrivProtocol.None ? null : "priv-pass-2026",
        };

        ArgumentException refused = Assert.Throws<ArgumentException>(() => user.Validate("user", WithoutMd5OrDes()));

        Assert.Contains("'legacy'", refused.Message, StringComparison.Ordinal);
        Assert.Contains(named, refused.Message, StringComparison.Ordinal);
        Assert.Equal("user", refused.ParamName);
    }

    /// <summary>The same host serves every user on SHA-1, SHA-2 and AES: the refusal is of the protocol, not of v3.</summary>
    [Theory]
    [InlineData(AuthProtocol.None, PrivProtocol.None)]
    [InlineData(AuthProtocol.HmacSha1, PrivProtocol.Aes128)]
    [InlineData(AuthProtocol.HmacSha256, PrivProtocol.Aes256)]
    [InlineData(AuthProtocol.HmacSha512, PrivProtocol.Aes256Reeder)]
    public void A_user_on_protocols_the_host_offers_is_valid_there(AuthProtocol auth, PrivProtocol priv)
    {
        var user = new UsmUser
        {
            UserName = "ops",
            Auth = auth,
            AuthPassword = auth is AuthProtocol.None ? null : "auth-pass-2026",
            Priv = priv,
            PrivPassword = priv is PrivProtocol.None ? null : "priv-pass-2026",
        };

        user.Validate("user", WithoutMd5OrDes());
    }

    /// <summary>A passphrase no protocol uses was dropped without a word, and the user spoken to in clear (beta PSA-006).</summary>
    [Theory]
    [InlineData(AuthProtocol.None, "Auth is None")]
    [InlineData(AuthProtocol.HmacSha256, "Priv is None")]
    public void A_passphrase_without_the_protocol_that_would_use_it_is_refused(AuthProtocol auth, string said)
    {
        var user = new UsmUser { UserName = "ops", Auth = auth, AuthPassword = "auth-pass-2026", PrivPassword = "priv-pass-2026" };

        Assert.Contains(said, Assert.Throws<ArgumentException>(() => user.Validate("user")).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>What this host is said to offer is what it derives a key with.</b> The probe is the operation itself,
    /// so on whichever host runs this — one with every primitive, or one without MD5 — the answer and the
    /// derivation agree, and a user <see cref="UsmUser.Validate(string)"/> accepts is one the engine can localize.
    /// </summary>
    [Theory]
    [InlineData(AuthProtocol.HmacMd5)]
    [InlineData(AuthProtocol.HmacSha1)]
    [InlineData(AuthProtocol.HmacSha256)]
    [InlineData(AuthProtocol.HmacSha384)]
    [InlineData(AuthProtocol.HmacSha512)]
    public void An_authentication_protocol_is_supported_exactly_when_this_host_derives_its_key(AuthProtocol protocol)
    {
        bool derives;
        try
        {
            derives = UsmCrypto.PasswordToKey(protocol, Password, EngineId).Length == UsmCrypto.KeyLength(protocol);
        }
        catch (CryptographicException)
        {
            derives = false;
        }

        Assert.Equal(derives, UsmCrypto.IsSupported(protocol));
        Assert.True(UsmCrypto.IsSupported(AuthProtocol.None));
    }

    /// <summary>The privacy half of the same agreement: DES is supported exactly when this host encrypts a block with it.</summary>
    [Fact]
    public void Des_is_supported_exactly_when_this_host_encrypts_with_it()
    {
        bool encrypts;
        try
        {
            encrypts = UsmCrypto.EncryptDes(Convert.FromHexString("0123456789ABCDEF0011223344556677"), new byte[8], new byte[8]).Length == 8;
        }
        catch (CryptographicException)
        {
            encrypts = false;
        }

        Assert.Equal(encrypts, UsmCrypto.IsSupported(PrivProtocol.Des));
        Assert.True(UsmCrypto.IsSupported(PrivProtocol.None));
        Assert.True(UsmCrypto.IsSupported(PrivProtocol.Aes256));
    }

    /// <summary>
    /// <b>A received message is authenticated in place.</b> The MAC over it with its auth field read as zeros is the MAC
    /// over a copy with the field cleared (RFC 3414 §6.3.2), for every protocol, without the copy.
    /// </summary>
    [Theory]
    [InlineData(AuthProtocol.HmacMd5, 12)]
    [InlineData(AuthProtocol.HmacSha1, 12)]
    [InlineData(AuthProtocol.HmacSha256, 24)]
    [InlineData(AuthProtocol.HmacSha512, 48)]
    public void A_message_is_authenticated_with_its_field_zeroed_in_place(AuthProtocol protocol, int length)
    {
        byte[] key = [.. Enumerable.Range(1, 64).Select(i => (byte)i)];
        byte[] message = [.. Enumerable.Range(0, 160).Select(i => (byte)(i * 7))];
        const int Field = 57;
        byte[] cleared = [.. message];
        Array.Clear(cleared, Field, length);

        Assert.Equal(UsmCrypto.Authenticate(protocol, key, cleared), UsmCrypto.Authenticate(protocol, key, message, Field, length));
    }

    /// <summary>
    /// <b>An outgoing message's MAC goes straight into its own auth field.</b> Written there, it is the MAC of the message
    /// with that field still zeros, as a copy computed apart says: the HMAC is whole before a byte of the field changes.
    /// </summary>
    [Theory]
    [InlineData(AuthProtocol.HmacMd5, 12)]
    [InlineData(AuthProtocol.HmacSha1, 12)]
    [InlineData(AuthProtocol.HmacSha256, 24)]
    [InlineData(AuthProtocol.HmacSha384, 32)]
    [InlineData(AuthProtocol.HmacSha512, 48)]
    public void A_message_is_signed_into_its_own_field(AuthProtocol protocol, int length)
    {
        byte[] key = [.. Enumerable.Range(1, 64).Select(i => (byte)i)];
        byte[] message = [.. Enumerable.Range(0, 160).Select(i => (byte)(i * 7))];
        const int Field = 57;
        Array.Clear(message, Field, length);
        byte[] apart = UsmCrypto.Authenticate(protocol, key, message);

        int written = UsmCrypto.Authenticate(protocol, key, message, message.AsSpan(Field, length));

        Assert.Equal(length, written);
        Assert.Equal(apart, message.AsSpan(Field, length).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => UsmCrypto.Authenticate(protocol, key, message, new byte[length - 1]));
    }
}
