// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Fathom.Snmp;

/// <summary>The USM authentication protocol (RFC 3414 MD5/SHA-1, RFC 7860 SHA-2).</summary>
public enum AuthProtocol : byte
{
    /// <summary>No authentication.</summary>
    None = 0,
    /// <summary>HMAC-MD5-96 (RFC 3414).</summary>
    HmacMd5 = 1,
    /// <summary>HMAC-SHA-96 (RFC 3414).</summary>
    HmacSha1 = 2,
    /// <summary>usmHMAC128SHA224 (RFC 7860).</summary>
    HmacSha224 = 3,
    /// <summary>usmHMAC192SHA256 (RFC 7860).</summary>
    HmacSha256 = 4,
    /// <summary>usmHMAC256SHA384 (RFC 7860).</summary>
    HmacSha384 = 5,
    /// <summary>usmHMAC384SHA512 (RFC 7860).</summary>
    HmacSha512 = 6,
}

/// <summary>The USM privacy protocol (RFC 3414 DES, RFC 3826 AES-128-CFB).</summary>
public enum PrivProtocol : byte
{
    /// <summary>No privacy.</summary>
    None = 0,
    /// <summary>CBC-DES (RFC 3414).</summary>
    Des = 1,
    /// <summary>CFB128-AES-128 (RFC 3826).</summary>
    Aes128 = 2,
    /// <summary>CFB128-AES-192 (draft-blumenthal-aes-usm-04, §3.1.2.1 key extension — what net-snmp's <c>--enable-blumenthal-aes</c> build speaks).</summary>
    Aes192 = 3,
    /// <summary>CFB128-AES-256 (draft-blumenthal-aes-usm-04, §3.1.2.1 key extension).</summary>
    Aes256 = 4,
    /// <summary>CFB128-AES-192 with the Reeder key extension (re-localizing; what Cisco-class devices speak).</summary>
    Aes192Reeder = 5,
    /// <summary>CFB128-AES-256 with the Reeder key extension (re-localizing; what Cisco-class devices speak).</summary>
    Aes256Reeder = 6,
}

/// <summary>
/// The USM cryptographic core. Fathom owns only the RFC 3414/3826/7860 <i>wiring</i> — key localization,
/// HMAC truncation, IV/salt construction, DES/AES-CFB framing — and delegates every primitive to
/// <see cref="System.Security.Cryptography"/> (<see cref="IncrementalHash"/>, <see cref="Aes"/>,
/// <see cref="DES"/>). Verified against the RFC 3414 Appendix A.3 key-localization vectors.
/// </summary>
public static class UsmCrypto
{
    private readonly record struct AuthSpec(HashAlgorithmName Hash, int MacLength);

    private static AuthSpec Spec(AuthProtocol protocol) => protocol switch
    {
        AuthProtocol.HmacMd5 => new AuthSpec(HashAlgorithmName.MD5, 12),
        AuthProtocol.HmacSha1 => new AuthSpec(HashAlgorithmName.SHA1, 12),
        AuthProtocol.HmacSha224 => new AuthSpec(UsmDigest.Sha224Name, 16),
        AuthProtocol.HmacSha256 => new AuthSpec(HashAlgorithmName.SHA256, 24),
        AuthProtocol.HmacSha384 => new AuthSpec(HashAlgorithmName.SHA384, 32),
        AuthProtocol.HmacSha512 => new AuthSpec(HashAlgorithmName.SHA512, 48),
        _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, "no authentication protocol"),
    };

    /// <summary>The length of a key under <paramref name="protocol"/> — RFC 3414 §2.6's Ku, its hash's whole digest.</summary>
    /// <param name="protocol">The authentication protocol.</param>
    public static int KeyLength(AuthProtocol protocol) => Spec(protocol).Hash.Name switch
    {
        "MD5" => 16,
        "SHA1" => 20,
        "SHA224" => 28,
        "SHA256" => 32,
        "SHA384" => 48,
        _ => 64,
    };

    /// <summary>The truncated HMAC length (msgAuthenticationParameters size) for a protocol.</summary>
    public static int AuthParametersLength(AuthProtocol protocol) => Spec(protocol).MacLength;

    /// <summary>The hash a protocol is built on: what its keys are derived with and its MAC computed over.</summary>
    internal static HashAlgorithmName HashOf(AuthProtocol protocol) => Spec(protocol).Hash;

    /// <summary>
    /// Whether this host's cryptography provider offers the hash <paramref name="protocol"/> is built on. A
    /// FIPS-validated provider withholds MD5, so <see cref="AuthProtocol.HmacMd5"/> cannot be spoken there;
    /// <see cref="UsmUser.Validate(string)"/> refuses a user that needs it, by name.
    /// </summary>
    /// <param name="protocol">The authentication protocol.</param>
    public static bool IsSupported(AuthProtocol protocol) => UsmPrimitives.Host.Supports(protocol);

    /// <summary>
    /// Whether this host's cryptography provider offers the cipher <paramref name="protocol"/> is built on. A
    /// FIPS-validated provider withholds DES, so <see cref="PrivProtocol.Des"/> cannot be spoken there.
    /// </summary>
    /// <param name="protocol">The privacy protocol.</param>
    public static bool IsSupported(PrivProtocol protocol) => UsmPrimitives.Host.Supports(protocol);

    /// <summary>
    /// Derive a localized key from a passphrase and the authoritative engine ID (RFC 3414 §2.6): expand
    /// the password to 2^20 bytes and hash (Ku), then hash <c>Ku ‖ engineId ‖ Ku</c> (Kul). The same
    /// routine localizes both the auth and the privacy passphrase.
    /// </summary>
    public static byte[] PasswordToKey(AuthProtocol protocol, ReadOnlySpan<byte> password, ReadOnlySpan<byte> engineId)
    {
        if (password.IsEmpty) throw new ArgumentException("passphrase must not be empty", nameof(password));
        HashAlgorithmName hash = Spec(protocol).Hash;
        byte[] ku = ExpandPassword(hash, password);
        try { return Localize(hash, ku, engineId); }
        // Ku is the pre-localization password digest — a secret intermediate whose lifetime should be the
        // derivation, not the GC's whim (.NET secret-handling guidance: zero derived key material when done).
        finally { CryptographicOperations.ZeroMemory(ku); }
    }

    /// <summary>
    /// Derive a localized key from a passphrase <b>string</b> (RFC 3414 §2.6). SNMPv3 passphrases are
    /// character data, and every caller had to choose an encoding for them; when the answer is the same
    /// everywhere, it belongs here. It is UTF-8: the RFC hashes octets and says nothing about which, and
    /// UTF-8 is what a terminal hands a manager, so it is what net-snmp and every other agent hashes.
    /// Transcoding through ASCII first would map every non-ASCII character to '?', which does not merely
    /// mangle the passphrase — it makes distinct passphrases collide on one key.
    /// </summary>
    /// <param name="protocol">The authentication protocol whose hash localizes the key.</param>
    /// <param name="password">The passphrase, as the operator typed it.</param>
    /// <param name="engineId">The authoritative engine ID to localize to.</param>
    public static byte[] PasswordToKey(AuthProtocol protocol, string password, ReadOnlySpan<byte> engineId)
    {
        // The transcoded passphrase is a plaintext-secret copy: zero it the moment the key is derived,
        // rather than leaving it for the GC to move and eventually reclaim uncleared.
        byte[] octets = System.Text.Encoding.UTF8.GetBytes(password ?? string.Empty);
        try { return PasswordToKey(protocol, octets, engineId); }
        finally { CryptographicOperations.ZeroMemory(octets); }
    }

    private static byte[] ExpandPassword(HashAlgorithmName hash, ReadOnlySpan<byte> password)
    {
        using UsmDigest hasher = UsmDigest.CreateHash(hash);
        Span<byte> block = stackalloc byte[64];
        const int total = 1 << 20; // 1,048,576 bytes, a whole multiple of 64
        int p = 0;
        for (int produced = 0; produced < total; produced += 64)
        {
            for (int i = 0; i < 64; i++) block[i] = password[p++ % password.Length];
            hasher.AppendData(block);
        }
        // The block holds the repeated passphrase — zero the stack slot before returning so a passphrase
        // does not outlive the derivation in a reused stack frame.
        CryptographicOperations.ZeroMemory(block);
        return hasher.GetHashAndReset();
    }

    private static byte[] Hash(HashAlgorithmName hash, ReadOnlySpan<byte> data)
    {
        using UsmDigest hasher = UsmDigest.CreateHash(hash);
        hasher.AppendData(data);
        return hasher.GetHashAndReset();
    }

    private static byte[] Localize(HashAlgorithmName hash, byte[] ku, ReadOnlySpan<byte> engineId)
    {
        using UsmDigest hasher = UsmDigest.CreateHash(hash);
        hasher.AppendData(ku);
        hasher.AppendData(engineId);
        hasher.AppendData(ku);
        return hasher.GetHashAndReset();
    }

    // ---- Ku-based derivation (the engine-INDEPENDENT expansion cached, the per-engine step cheap) --------
    //
    // RFC 3414 §2.6 splits password-to-key into two steps: expand the passphrase to a 1 MB digest Ku (the
    // expensive part, dependent ONLY on the passphrase), then Localize(Ku, engineId) (a few hashes). A
    // caller that talks to many engine IDs with one passphrase — a trap receiver facing spoofed engine IDs,
    // above all — computes Ku ONCE and localizes per engine, so no engine ID (real or forged) can force the
    // 1 MB expansion for auth or for any standard privacy protocol. (The Reeder AES-192/256 extension is the
    // exception: it re-expands the engine-DEPENDENT running key, which no engine-independent cache can cover
    // — so UsmUserKeys.Localize leaves the privacy key underived until a message has authenticated, and a
    // forged engine ID never reaches it.) These expose the split; PasswordToKey/DerivePrivKey stay the
    // all-in-one form.

    /// <summary>
    /// <b>The key a passphrase means, before any engine sees it</b> — RFC 3414 §2.6's Ku. Store this instead
    /// of the passphrase: it authenticates as that user against every engine, and it is not the words somebody
    /// typed, which they may well have typed somewhere else too.
    /// </summary>
    /// <param name="protocol">The authentication protocol whose hash expands it.</param>
    /// <param name="passphrase">The passphrase.</param>
    public static byte[] Ku(AuthProtocol protocol, string passphrase)
    {
        ArgumentException.ThrowIfNullOrEmpty(passphrase);
        if (protocol is AuthProtocol.None) throw new ArgumentOutOfRangeException(nameof(protocol), "noAuthNoPriv has no key to derive");
        return ExpandKu(protocol, passphrase);
    }

    /// <summary>The engine-independent expanded key (RFC 3414 §2.6 Ku) — the 1 MB step, cache this per passphrase.</summary>
    internal static byte[] ExpandKu(AuthProtocol auth, ReadOnlySpan<byte> password)
    {
        if (password.IsEmpty) throw new ArgumentException("passphrase must not be empty", nameof(password));
        return ExpandPassword(Spec(auth).Hash, password);
    }

    /// <summary>Ku from a passphrase <b>string</b>, zeroing the transcoded octets (as <see cref="PasswordToKey(AuthProtocol, string, ReadOnlySpan{byte})"/> does).</summary>
    internal static byte[] ExpandKu(AuthProtocol auth, string password)
    {
        byte[] octets = System.Text.Encoding.UTF8.GetBytes(password ?? string.Empty);
        try { return ExpandKu(auth, octets); }
        finally { CryptographicOperations.ZeroMemory(octets); }
    }

    /// <summary>Localize a cached auth Ku to <paramref name="engineId"/> — the cheap per-engine step.</summary>
    internal static byte[] LocalizeAuthKey(AuthProtocol auth, byte[] ku, ReadOnlySpan<byte> engineId)
        => auth == AuthProtocol.None ? Array.Empty<byte>() : Localize(Spec(auth).Hash, ku, engineId);

    /// <summary>Derive the localized privacy key from a cached priv Ku — localize, then extend per protocol.</summary>
    internal static byte[] DerivePrivKeyFromKu(AuthProtocol auth, PrivProtocol priv, byte[] privKu, ReadOnlySpan<byte> engineId)
    {
        if (priv == PrivProtocol.None) return Array.Empty<byte>();
        byte[] key = Localize(Spec(auth).Hash, privKu, engineId);
        try { return ExtendPrivKey(auth, priv, key, engineId); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // The longest HMAC a protocol computes, SHA-512's, before it is truncated to the protocol's MacLength.
    private const int LongestHmac = 64;

    /// <summary>
    /// Compute the msgAuthenticationParameters: HMAC over the whole message (with the auth field zeroed)
    /// using the localized key, truncated to the protocol's length.
    /// </summary>
    public static byte[] Authenticate(AuthProtocol protocol, ReadOnlySpan<byte> localizedKey, ReadOnlySpan<byte> wholeMessage)
    {
        byte[] mac = new byte[Spec(protocol).MacLength];
        Authenticate(protocol, localizedKey, wholeMessage, mac);
        return mac;
    }

    /// <summary>
    /// Write the msgAuthenticationParameters of <paramref name="wholeMessage"/> into <paramref name="destination"/>, as
    /// <see cref="HMACSHA256.HashData(ReadOnlySpan{byte}, ReadOnlySpan{byte}, Span{byte})"/> writes a hash: nothing on
    /// the heap. The destination may be the message's own auth field: the HMAC is computed whole on the stack, over the
    /// field as zeros, and only then copied in.
    /// </summary>
    /// <param name="protocol">The user's authentication protocol.</param>
    /// <param name="localizedKey">The user's localized authentication key.</param>
    /// <param name="wholeMessage">The whole message, its auth field zeroed.</param>
    /// <param name="destination">Where the MAC goes; at least <see cref="AuthParametersLength"/> octets.</param>
    /// <returns>The octets written: the protocol's MAC length.</returns>
    public static int Authenticate(AuthProtocol protocol, ReadOnlySpan<byte> localizedKey, ReadOnlySpan<byte> wholeMessage, Span<byte> destination)
    {
        AuthSpec spec = Spec(protocol);
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, spec.MacLength, nameof(destination));
        Span<byte> full = stackalloc byte[LongestHmac];
        UsmDigest.HmacData(spec.Hash, localizedKey, wholeMessage, full);
        full[..spec.MacLength].CopyTo(destination);
        return spec.MacLength;
    }

    /// <summary>
    /// The msgAuthenticationParameters of a message as received: the HMAC over it with its own auth field read as zeros
    /// (RFC 3414 §6.3.2), appended in three pieces -- before the field, zeros, after it -- rather than over a copy of
    /// the datagram with the field cleared.
    /// </summary>
    /// <param name="protocol">The user's authentication protocol.</param>
    /// <param name="localizedKey">The user's localized authentication key.</param>
    /// <param name="message">The whole message, as it arrived.</param>
    /// <param name="field">Where msgAuthenticationParameters lies in it.</param>
    /// <param name="length">Its length; at most 48, SHA-512's HMAC.</param>
    public static byte[] Authenticate(AuthProtocol protocol, ReadOnlySpan<byte> localizedKey, ReadOnlySpan<byte> message, int field, int length)
    {
        byte[] mac = new byte[Spec(protocol).MacLength];
        Authenticate(protocol, localizedKey, message, field, length, mac);
        return mac;
    }

    /// <summary>
    /// Write the msgAuthenticationParameters of a message as received into <paramref name="destination"/>: the HMAC over
    /// it with its own auth field read as zeros (RFC 3414 §6.3.2), appended in three pieces, computed on the stack.
    /// </summary>
    /// <param name="protocol">The user's authentication protocol.</param>
    /// <param name="localizedKey">The user's localized authentication key.</param>
    /// <param name="message">The whole message, as it arrived.</param>
    /// <param name="field">Where msgAuthenticationParameters lies in it.</param>
    /// <param name="length">Its length; at most 48, SHA-512's HMAC.</param>
    /// <param name="destination">Where the MAC goes; at least <see cref="AuthParametersLength"/> octets.</param>
    /// <returns>The octets written: the protocol's MAC length.</returns>
    public static int Authenticate(AuthProtocol protocol, ReadOnlySpan<byte> localizedKey, ReadOnlySpan<byte> message, int field, int length, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, 48);
        AuthSpec spec = Spec(protocol);
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, spec.MacLength, nameof(destination));
        using UsmDigest hmac = UsmDigest.CreateHMAC(spec.Hash, localizedKey);
        hmac.AppendData(message[..field]);
        Span<byte> zeros = stackalloc byte[48];
        zeros.Clear();                                                   // stack memory is not zeroed under SkipLocalsInit
        hmac.AppendData(zeros[..length]);
        hmac.AppendData(message[(field + length)..]);
        Span<byte> full = stackalloc byte[LongestHmac];
        hmac.GetHashAndReset(full);
        full[..spec.MacLength].CopyTo(destination);
        return spec.MacLength;
    }

    /// <summary>Constant-time comparison of two MACs (never branch on secret-dependent content).</summary>
    public static bool VerifyMac(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
        => CryptographicOperations.FixedTimeEquals(expected, actual);

    // ---- privacy -------------------------------------------------------------------------------

    /// <summary>The cipher key length a privacy protocol needs from the localized key.</summary>
    public static int PrivKeyLength(PrivProtocol protocol) => protocol switch
    {
        PrivProtocol.Des => 16,                                   // 8 key + 8 pre-IV (RFC 3414 §8.1.1.1)
        PrivProtocol.Aes128 => 16,
        PrivProtocol.Aes192 or PrivProtocol.Aes192Reeder => 24,
        PrivProtocol.Aes256 or PrivProtocol.Aes256Reeder => 32,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, "no privacy protocol"),
    };

    /// <summary>
    /// Derive the localized <b>privacy</b> key for <paramref name="priv"/>: RFC 3414 §2.6 localization,
    /// then — when the auth hash is shorter than the cipher key (MD5/SHA-1 with AES-192/256) — the key
    /// extension the protocol names. Blumenthal (draft-blumenthal-aes-usm-04 §3.1.2.1) appends
    /// <c>Hash(K)</c> of the whole running key; Reeder re-runs the RFC 3414 password-to-key expansion on
    /// the running key and re-localizes with the engine ID. Both truncate to the cipher's length. The two
    /// do not interoperate — the protocol member records which dialect the peer speaks.
    /// </summary>
    public static byte[] DerivePrivKey(AuthProtocol auth, PrivProtocol priv, string password, ReadOnlySpan<byte> engineId)
    {
        byte[] key = PasswordToKey(auth, password, engineId);
        try { return ExtendPrivKey(auth, priv, key, engineId); }
        finally { CryptographicOperations.ZeroMemory(key); }   // the localized auth key was only the seed
    }

    /// <summary>
    /// <see cref="DerivePrivKey(AuthProtocol, PrivProtocol, string, ReadOnlySpan{byte})"/> from the passphrase's
    /// UTF-8 octets — the form a caller uses when it already holds the octets and will zero them itself.
    /// </summary>
    public static byte[] DerivePrivKey(AuthProtocol auth, PrivProtocol priv, ReadOnlySpan<byte> password, ReadOnlySpan<byte> engineId)
    {
        byte[] key = PasswordToKey(auth, password, engineId);
        try { return ExtendPrivKey(auth, priv, key, engineId); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // ---- from a sealed secret: reveal the octets, derive, zero — the passphrase is never a string -------
    //
    // ProtectedSecret.Reveal() hands back a string, and a string is immortal: it cannot be zeroed, the GC
    // moves it, and every derivation path that used it left a plaintext passphrase in the heap for the
    // process's lifetime. RevealBytes() hands back octets the caller owns; these three take that path and
    // zero them the moment the key exists, so the plaintext's lifetime is the derivation itself.

    /// <summary>Localize a sealed passphrase to <paramref name="engineId"/> (RFC 3414 §2.6), revealing it only as octets that are zeroed when the key exists.</summary>
    /// <param name="protocol">The authentication protocol whose hash localizes the key.</param>
    /// <param name="password">The sealed passphrase.</param>
    /// <param name="engineId">The authoritative engine ID to localize to.</param>
    public static byte[] PasswordToKey(AuthProtocol protocol, ProtectedSecret password, ReadOnlySpan<byte> engineId)
    {
        byte[] octets = password.RevealBytes();
        try { return PasswordToKey(protocol, octets, engineId); }
        finally { CryptographicOperations.ZeroMemory(octets); }
    }

    /// <summary>Derive the localized privacy key from a sealed passphrase — see <see cref="DerivePrivKey(AuthProtocol, PrivProtocol, string, ReadOnlySpan{byte})"/>; the octets are zeroed when the key exists.</summary>
    /// <param name="auth">The authentication protocol whose hash localizes the key.</param>
    /// <param name="priv">The privacy protocol the key is for.</param>
    /// <param name="password">The sealed privacy passphrase.</param>
    /// <param name="engineId">The authoritative engine ID to localize to.</param>
    public static byte[] DerivePrivKey(AuthProtocol auth, PrivProtocol priv, ProtectedSecret password, ReadOnlySpan<byte> engineId)
    {
        byte[] octets = password.RevealBytes();
        try { return DerivePrivKey(auth, priv, octets, engineId); }
        finally { CryptographicOperations.ZeroMemory(octets); }
    }

    /// <summary>Ku (RFC 3414 §2.6, the engine-independent expansion) from a sealed passphrase; the octets are zeroed when Ku exists.</summary>
    internal static byte[] ExpandKu(AuthProtocol auth, ProtectedSecret password)
    {
        byte[] octets = password.RevealBytes();
        try { return ExpandKu(auth, octets); }
        finally { CryptographicOperations.ZeroMemory(octets); }
    }

    // The localize-then-extend tail shared by DerivePrivKey (from a passphrase) and DerivePrivKeyFromKu
    // (from a cached Ku): <paramref name="localized"/> is the auth-localized key; extend it to the cipher's
    // length when the hash is shorter. <paramref name="localized"/> stays owned by the caller (zeroed there).
    private static byte[] ExtendPrivKey(AuthProtocol auth, PrivProtocol priv, byte[] localized, ReadOnlySpan<byte> engineId)
    {
        int needed = PrivKeyLength(priv);
        if (localized.Length >= needed) return localized[..needed];   // COPIES; the source is zeroed by the caller

        HashAlgorithmName hash = Spec(auth).Hash;
        // Extend into ONE fixed buffer, not a growable List: a List reallocates as it grows and scatters
        // uncleared copies of key material across the heap. This buffer is filled, copied out, then zeroed
        // whole — so no derived octet outlives the derivation.
        int rounded = ((needed + localized.Length - 1) / localized.Length) * localized.Length;
        byte[] extended = new byte[rounded];
        localized.CopyTo(extended, 0);
        int filled = localized.Length;
        try
        {
            while (filled < needed)
            {
                byte[] chunk = priv is PrivProtocol.Aes192Reeder or PrivProtocol.Aes256Reeder
                    ? Localize(hash, ExpandPassword(hash, extended.AsSpan(0, filled)), engineId)
                    : Hash(hash, extended.AsSpan(0, filled));
                chunk.CopyTo(extended, filled);
                filled += chunk.Length;
                CryptographicOperations.ZeroMemory(chunk);
            }
            return extended[..needed];
        }
        finally { CryptographicOperations.ZeroMemory(extended); }
    }

    /// <summary>Encrypt a scopedPDU with CFB128-AES at the protocol's key length (RFC 3826 IV shape for all of them).</summary>
    public static byte[] EncryptAes(PrivProtocol protocol, ReadOnlySpan<byte> privLocalizedKey, int engineBoots, int engineTime, ReadOnlySpan<byte> salt8, ReadOnlySpan<byte> scopedPdu)
    {
        Span<byte> iv = stackalloc byte[16];
        BuildAesIv(engineBoots, engineTime, salt8, iv);
        return AesCfb128(privLocalizedKey[..PrivKeyLength(protocol)], iv, scopedPdu, encrypting: true);
    }

    /// <summary>Decrypt a CFB128-AES scopedPDU at the protocol's key length.</summary>
    public static byte[] DecryptAes(PrivProtocol protocol, ReadOnlySpan<byte> privLocalizedKey, int engineBoots, int engineTime, ReadOnlySpan<byte> salt8, ReadOnlySpan<byte> cipher)
    {
        Span<byte> iv = stackalloc byte[16];
        BuildAesIv(engineBoots, engineTime, salt8, iv);
        return AesCfb128(privLocalizedKey[..PrivKeyLength(protocol)], iv, cipher, encrypting: false);
    }

    /// <summary>
    /// Encrypt a scopedPDU with CFB128-AES-128 (RFC 3826). The 16-byte IV is
    /// <c>engineBoots ‖ engineTime ‖ salt</c>; the AES-128 key is the first 16 bytes of the localized
    /// privacy key. AES-CFB is a stream cipher here, so the ciphertext matches the plaintext length.
    /// </summary>
    public static byte[] EncryptAes128(ReadOnlySpan<byte> privLocalizedKey, int engineBoots, int engineTime, ReadOnlySpan<byte> salt8, ReadOnlySpan<byte> scopedPdu)
    {
        Span<byte> iv = stackalloc byte[16];
        BuildAesIv(engineBoots, engineTime, salt8, iv);
        return AesCfb128(privLocalizedKey[..16], iv, scopedPdu, encrypting: true);
    }

    /// <summary>Decrypt a CFB128-AES-128 scopedPDU (RFC 3826).</summary>
    public static byte[] DecryptAes128(ReadOnlySpan<byte> privLocalizedKey, int engineBoots, int engineTime, ReadOnlySpan<byte> salt8, ReadOnlySpan<byte> cipher)
    {
        Span<byte> iv = stackalloc byte[16];
        BuildAesIv(engineBoots, engineTime, salt8, iv);
        return AesCfb128(privLocalizedKey[..16], iv, cipher, encrypting: false);
    }

    private static void BuildAesIv(int engineBoots, int engineTime, ReadOnlySpan<byte> salt8, Span<byte> iv)
    {
        if (salt8.Length != 8) throw new ArgumentException("AES salt must be 8 bytes", nameof(salt8));
        BinaryPrimitives.WriteInt32BigEndian(iv[..4], engineBoots);
        BinaryPrimitives.WriteInt32BigEndian(iv.Slice(4, 4), engineTime);
        salt8.CopyTo(iv.Slice(8, 8));
    }

    private static byte[] AesCfb128(ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv16, ReadOnlySpan<byte> input, bool encrypting)
    {
        // The framework's CFB128 (Aes.EncryptCfb/DecryptCfb, .NET 6+), which refuses a final partial block with
        // no padding. CFB is a stream mode, though: the final partial block is the input XOR the first bytes of
        // that block's keystream, and the keystream depends only on the previous ciphertext block -- so a final
        // block zero-padded to the block size yields exactly the same leading bytes, in both directions, and the
        // padding bytes feed nothing back. Pad, run the framework's mode, keep the input's length.
        // The feedback/segment size is 128 bits for every AES key length here (the draft keeps CFB128).
        using var aes = Aes.Create();
        aes.SetKey(key);   // from the span: no copy of the key left behind for the GC (.NET 9); Dispose zeroes the algorithm's own
        byte[] block = new byte[(input.Length + 15) / 16 * 16];
        input.CopyTo(block);
        try
        {
            byte[] output = encrypting
                ? aes.EncryptCfb(block, iv16, PaddingMode.None, feedbackSizeInBits: 128)
                : aes.DecryptCfb(block, iv16, PaddingMode.None, feedbackSizeInBits: 128);
            if (output.Length == input.Length) return output;
            try { return output.AsSpan(0, input.Length).ToArray(); }
            finally { CryptographicOperations.ZeroMemory(output); }
        }
        finally { CryptographicOperations.ZeroMemory(block); }
    }

    /// <summary>
    /// Encrypt a scopedPDU with CBC-DES (RFC 3414 §8.1.1.1). The DES key is the first 8 bytes of the
    /// localized privacy key; the IV is <c>preIV ⊕ salt</c> where preIV is the next 8 bytes. The
    /// plaintext is zero-padded to an 8-byte multiple (the BER length recovers the true size on decode).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms",
        Justification = "RFC 3414 §8 defines usmDESPrivProtocol as CBC-DES; an agent that must interoperate with a DES-only peer has no other cipher to offer, and the choice is the peer's config, not this code's")]
    public static byte[] EncryptDes(ReadOnlySpan<byte> privLocalizedKey, ReadOnlySpan<byte> salt8, ReadOnlySpan<byte> scopedPdu)
    {
        Span<byte> iv = stackalloc byte[8];
        BuildDesIv(privLocalizedKey, salt8, iv);
        int padded = (scopedPdu.Length + 7) & ~7;
        Span<byte> buffer = padded <= 512 ? stackalloc byte[padded] : new byte[padded];
        buffer.Clear();
        scopedPdu.CopyTo(buffer);
        try
        {
            using var des = DES.Create();
            des.SetKey(privLocalizedKey[..8]);
            return des.EncryptCbc(buffer, iv, PaddingMode.None);
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    /// <summary>Decrypt a CBC-DES scopedPDU (RFC 3414).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms",
        Justification = "RFC 3414 §8 defines usmDESPrivProtocol as CBC-DES; see EncryptDes")]
    public static byte[] DecryptDes(ReadOnlySpan<byte> privLocalizedKey, ReadOnlySpan<byte> salt8, ReadOnlySpan<byte> cipher)
    {
        if (cipher.Length % 8 != 0) throw new ArgumentException("DES ciphertext must be a multiple of 8 bytes", nameof(cipher));
        Span<byte> iv = stackalloc byte[8];
        BuildDesIv(privLocalizedKey, salt8, iv);
        using var des = DES.Create();
        des.SetKey(privLocalizedKey[..8]);   // from the span, as the AES path: no unzeroed copy of the key
        return des.DecryptCbc(cipher, iv, PaddingMode.None);
    }

    private static void BuildDesIv(ReadOnlySpan<byte> privLocalizedKey, ReadOnlySpan<byte> salt8, Span<byte> iv)
    {
        if (salt8.Length != 8) throw new ArgumentException("DES salt must be 8 bytes", nameof(salt8));
        for (int i = 0; i < 8; i++) iv[i] = (byte)(privLocalizedKey[8 + i] ^ salt8[i]);
    }
}

/// <summary>
/// <b>What a host's cryptography provider offers of the primitives USM's protocols are built on</b> — the one
/// place availability is asked. RFC 3414's own protocols are HMAC-MD5-96, HMAC-SHA-96 and CBC-DES, and a
/// FIPS-validated provider withholds MD5 and DES: there the first key derived for such a user raises the
/// provider's own <see cref="CryptographicException"/>, from inside whatever was deriving — on an agent, the
/// engine building every user's keys. Asked here instead, a user the host cannot serve is refused where it
/// is validated, by user and by protocol (<see cref="UsmUser.Validate(string)"/>).
/// </summary>
/// <remarks>
/// The BCL answers this question for the algorithms it added lately (<c>SHA3_256.IsSupported</c>,
/// <c>AesGcm.IsSupported</c>) and has no such member for MD5 or DES, so the probe is the operation itself:
/// a provider that withholds an algorithm says so by refusing it. AES is not asked about; every provider
/// .NET runs on offers it.
/// </remarks>
/// <param name="hash">Whether the provider offers a hash algorithm.</param>
/// <param name="des">Whether the provider offers DES.</param>
internal sealed class UsmPrimitives(Func<HashAlgorithmName, bool> hash, Func<bool> des)
{
    private static readonly ConcurrentDictionary<HashAlgorithmName, bool> Hashes = new();
    private static readonly Lazy<bool> Des = new(static () => Offers(OneDesBlock));

    /// <summary>This host. Each primitive is tried once: the answer is a fact about the provider, not about the moment.</summary>
    public static UsmPrimitives Host { get; } = new(
        // SHA-224 is computed here, not asked of the provider (UsmDigest), so it is offered wherever this code runs.
        static algorithm => algorithm == UsmDigest.Sha224Name
            || Hashes.GetOrAdd(algorithm, static name => Offers(() => CryptographicOperations.HashData(name, []))),
        static () => Des.Value);

    /// <summary>Whether the hash <paramref name="protocol"/> is built on is offered; no authentication needs none.</summary>
    /// <param name="protocol">The authentication protocol.</param>
    public bool Supports(AuthProtocol protocol) => protocol is AuthProtocol.None || hash(UsmCrypto.HashOf(protocol));

    /// <summary>Whether the cipher <paramref name="protocol"/> is built on is offered; only DES is ever withheld.</summary>
    /// <param name="protocol">The privacy protocol.</param>
    public bool Supports(PrivProtocol protocol) => protocol is not PrivProtocol.Des || des();

    // The refusal IS the answer, so it is returned rather than logged: a provider without the algorithm raises
    // CryptographicException (OpenSSL's FIPS provider, CNG under policy) or PlatformNotSupportedException.
    private static bool Offers(Action primitive)
    {
        try
        {
            primitive();
            return true;
        }
        catch (Exception refused) when (refused is CryptographicException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms",
        Justification = "RFC 3414 §8 defines usmDESPrivProtocol as CBC-DES; this asks only whether the host can speak it, over a constant block")]
    private static void OneDesBlock()
    {
        using var des = DES.Create();
        des.SetKey([0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF]);
        des.EncryptCbc(stackalloc byte[8], stackalloc byte[8], PaddingMode.None);
    }
}
