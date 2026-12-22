// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Fathom.Snmp;

/// <summary>
/// Encrypts and decrypts a secret. Modelled on the .NET data-protection shape (<c>Protect</c>/<c>Unprotect</c>
/// over bytes): an implementation owns its own key management, and its ciphertext is self-contained (nonce, tag
/// and any salt embedded), so <see cref="Unprotect"/> needs only the ciphertext. Two implementations serve the
/// two lifetimes a secret has — <see cref="EphemeralSecretProtector"/> for values held in memory (a random
/// per-process key), and <see cref="FathomSecretProtector"/> for values that must cross the process boundary
/// (a credential-derived key). Composing the SDK with <c>Encrypt(...)</c> registers which one governs the
/// persistence boundary, and everything downstream resolves this interface rather than choosing a scheme.
/// </summary>
public interface IFathomSecretProtector
{
    /// <summary>Encrypt plaintext bytes to a self-contained ciphertext.</summary>
    byte[] Protect(ReadOnlySpan<byte> plaintext);

    /// <summary>Recover the plaintext from ciphertext this protector produced.</summary>
    /// <exception cref="CryptographicException">The ciphertext does not authenticate under this protector's key.</exception>
    byte[] Unprotect(ReadOnlySpan<byte> ciphertext);
}

/// <summary>
/// The in-memory protector: AES-256-GCM under a random key minted once per process and never persisted. It is
/// what keeps a secret from sitting in the clear on the managed heap — a heap dump, a core file or a swapped
/// page yields ciphertext, not the passphrase. It is deliberately <em>not</em> portable: the key dies with the
/// process, so its ciphertext is meaningless anywhere else, which is exactly right for a value that only ever
/// lives in this process's memory. (For a value that must survive to a file, use <see cref="FathomSecretProtector"/>.)
/// </summary>
public sealed class EphemeralSecretProtector : IFathomSecretProtector
{
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    /// <inheritdoc/>
    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        var output = new byte[NonceLength + TagLength + plaintext.Length];
        Span<byte> nonce = output.AsSpan(0, NonceLength);
        Span<byte> tag = output.AsSpan(NonceLength, TagLength);
        Span<byte> cipher = output.AsSpan(NonceLength + TagLength);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(_key, TagLength);
        gcm.Encrypt(nonce, plaintext, cipher, tag);
        return output;
    }

    /// <inheritdoc/>
    public byte[] Unprotect(ReadOnlySpan<byte> ciphertext)
    {
        if (ciphertext.Length < NonceLength + TagLength)
            throw new CryptographicException("ciphertext is too short to hold a nonce and tag");
        ReadOnlySpan<byte> nonce = ciphertext[..NonceLength];
        ReadOnlySpan<byte> tag = ciphertext.Slice(NonceLength, TagLength);
        ReadOnlySpan<byte> cipher = ciphertext[(NonceLength + TagLength)..];
        var plain = new byte[cipher.Length];
        using var gcm = new AesGcm(_key, TagLength);
        gcm.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }
}

/// <summary>
/// A secret value — a community string, a USM passphrase — held <b>encrypted in memory</b>. The plaintext is
/// never a field: it is AES-GCM ciphertext under a per-process key (<see cref="EphemeralSecretProtector"/>), so
/// the value that lives for the lifetime of an <see cref="SnmpTarget"/> or <see cref="UsmUser"/> is ciphertext,
/// not the passphrase. It reveals only transiently, at the moment of use (<see cref="Reveal"/> for text,
/// <see cref="RevealBytes"/> for a key derivation that zeroes them). A string converts implicitly, so config
/// binding and object initializers read naturally; there is deliberately <b>no</b> implicit conversion back to
/// string, so a plaintext copy is only ever made where a caller explicitly asks.
/// <para>
/// It carries value semantics without decrypting: equality and hashing compare a keyed fingerprint of the
/// plaintext, so two secrets of the same value are equal (keeping records that hold them usable as cache keys)
/// while the plaintext stays sealed. <see cref="ToString"/> is redacted.
/// </para>
/// </summary>
public readonly struct ProtectedSecret : IEquatable<ProtectedSecret>
{
    private static readonly EphemeralSecretProtector Protector = new();
    private static readonly byte[] FingerprintKey = RandomNumberGenerator.GetBytes(32);

    private readonly byte[]? _cipher;
    private readonly byte[]? _fingerprint;

    private ProtectedSecret(byte[] cipher, byte[] fingerprint)
    {
        _cipher = cipher;
        _fingerprint = fingerprint;
    }

    /// <summary>The empty/absent secret — what a null or omitted value binds to (distinct from a present "").</summary>
    public static ProtectedSecret None => default;

    /// <summary>Seal a plaintext secret (null or empty → <see cref="None"/>). The plaintext is encrypted and dropped.</summary>
    public static ProtectedSecret FromString(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return default;
        byte[] bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            return new ProtectedSecret(Protector.Protect(bytes), HMACSHA256.HashData(FingerprintKey, bytes));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>
    /// What tells this secret from another as text, for a key made of text: the keyed fingerprint equality compares, which
    /// says nothing of the plaintext and nothing in another process. Empty for the absent secret.
    /// </summary>
    internal string Fingerprint => _fingerprint is null ? string.Empty : Convert.ToHexString(_fingerprint);

    /// <summary>Whether this is the absent secret (no value sealed).</summary>
    public bool IsEmpty => _cipher is null;

    /// <summary>Reveal the plaintext transiently (empty string when <see cref="IsEmpty"/>). Keep the result short-lived.</summary>
    public string Reveal()
    {
        if (_cipher is null) return string.Empty;
        byte[] plain = Protector.Unprotect(_cipher);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>Reveal the plaintext as UTF-8 bytes for a key derivation — the caller owns them and should zero them.</summary>
    public byte[] RevealBytes() => _cipher is null ? Array.Empty<byte>() : Protector.Unprotect(_cipher);

    /// <summary>A string seals implicitly, so <c>Community = "public"</c> and config binding read naturally.</summary>
    public static implicit operator ProtectedSecret(string? plaintext) => FromString(plaintext);

    /// <inheritdoc/>
    public bool Equals(ProtectedSecret other) => (_fingerprint, other._fingerprint) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        var (a, b) => CryptographicOperations.FixedTimeEquals(a, b),
    };

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ProtectedSecret other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _fingerprint is null ? 0 : BinaryPrimitives.ReadInt32LittleEndian(_fingerprint);

    /// <summary>Redacted — the plaintext never renders. Use <see cref="Reveal"/> to obtain it deliberately.</summary>
    public override string ToString() => _cipher is null ? string.Empty : "***";

    /// <summary>Value equality — equal plaintexts (by keyed fingerprint), the plaintext never exposed.</summary>
    public static bool operator ==(ProtectedSecret left, ProtectedSecret right) => left.Equals(right);

    /// <summary>The negation of <see cref="op_Equality"/>.</summary>
    public static bool operator !=(ProtectedSecret left, ProtectedSecret right) => !left.Equals(right);
}
