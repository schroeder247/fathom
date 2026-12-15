// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;

namespace Fathom.Snmp;

/// <summary>
/// <b>The <c>KeyChange</c> textual convention</b> (RFC 3414 §5): how a USM key is changed over SNMP without the new
/// key crossing the wire. The value is a random component followed by a delta, each as long as the key; the delta is
/// the new key masked by a chain of hashes seeded by the old key, so only a holder of the old key can recover the new.
/// </summary>
/// <remarks>
/// The hash is the user's authentication protocol's, for the privacy key as for the authentication key (RFC 3414 §5,
/// RFC 7860 §4 for the SHA-2 protocols), and each step is one <see cref="IncrementalHash"/> over
/// <c>temp || random</c>.
/// </remarks>
public static class UsmKeyChange
{
    /// <summary>
    /// The <c>KeyChange</c> value that changes <paramref name="oldKey"/> to <paramref name="newKey"/>, with a fresh
    /// random component.
    /// </summary>
    /// <param name="hash">The authentication protocol whose hash the convention runs on.</param>
    /// <param name="oldKey">The localized key in force.</param>
    /// <param name="newKey">The localized key to change to; as long as <paramref name="oldKey"/>.</param>
    public static byte[] Encode(AuthProtocol hash, ReadOnlySpan<byte> oldKey, ReadOnlySpan<byte> newKey)
    {
        byte[] random = RandomNumberGenerator.GetBytes(oldKey.Length);
        return Encode(hash, oldKey, newKey, random);
    }

    /// <summary>The <c>KeyChange</c> value with the random component given (for a test vector).</summary>
    /// <param name="hash">The authentication protocol whose hash the convention runs on.</param>
    /// <param name="oldKey">The localized key in force.</param>
    /// <param name="newKey">The localized key to change to; as long as <paramref name="oldKey"/>.</param>
    /// <param name="random">The random component; as long as <paramref name="oldKey"/>.</param>
    public static byte[] Encode(AuthProtocol hash, ReadOnlySpan<byte> oldKey, ReadOnlySpan<byte> newKey, ReadOnlySpan<byte> random)
    {
        if (oldKey.IsEmpty) throw new ArgumentException("there is no key to change", nameof(oldKey));
        if (newKey.Length != oldKey.Length) throw new ArgumentException($"the new key is {newKey.Length} octets and the old {oldKey.Length}; a KeyChange keeps the length", nameof(newKey));
        if (random.Length != oldKey.Length) throw new ArgumentException($"the random component is {random.Length} octets; it is the key's length, {oldKey.Length}", nameof(random));

        byte[] value = new byte[oldKey.Length * 2];
        random.CopyTo(value);
        Mask(hash, oldKey, random, newKey, value.AsSpan(oldKey.Length));
        return value;
    }

    /// <summary>
    /// The new key a <c>KeyChange</c> value carries, recovered with <paramref name="oldKey"/>; <see langword="null"/>
    /// when the value is not twice the key's length (RFC 3414 §5: <c>wrongLength</c>).
    /// </summary>
    /// <param name="hash">The authentication protocol whose hash the convention runs on.</param>
    /// <param name="oldKey">The localized key in force.</param>
    /// <param name="value">The <c>KeyChange</c> value: random component, then delta.</param>
    public static byte[]? Decode(AuthProtocol hash, ReadOnlySpan<byte> oldKey, ReadOnlySpan<byte> value)
    {
        if (oldKey.IsEmpty || value.Length != oldKey.Length * 2) return null;
        byte[] newKey = new byte[oldKey.Length];
        Mask(hash, oldKey, value[..oldKey.Length], value[oldKey.Length..], newKey);
        return newKey;
    }

    /// <summary><c>usmUserEntry</c> (RFC 3414 §5): the row of <c>usmUserTable</c>, indexed by engine ID and user name.</summary>
    public static readonly Oid UserEntry = Oid.Parse("1.3.6.1.6.3.15.1.2.2.1");

    /// <summary>The <c>usmUserEntry</c> column of a key change: who changes which key.</summary>
    /// <param name="privacy">The privacy key rather than the authentication key.</param>
    /// <param name="own">The user's own key, which only that user may change (<c>usmUserOwn*KeyChange</c>).</param>
    public static uint Column(bool privacy, bool own) => (privacy, own) switch
    {
        (false, false) => 6,   // usmUserAuthKeyChange
        (false, true) => 7,    // usmUserOwnAuthKeyChange
        (true, false) => 9,    // usmUserPrivKeyChange
        _ => 10,               // usmUserOwnPrivKeyChange
    };

    /// <summary>
    /// The instance of a <c>usmUserEntry</c> column for one user at one engine: the engine ID and the user name, each
    /// an OCTET STRING index with its length first (RFC 2578 §7.7).
    /// </summary>
    /// <param name="column">The column, as <see cref="Column"/> gives it.</param>
    /// <param name="engineId">The authoritative engine the user is localized to.</param>
    /// <param name="userName">The user.</param>
    public static Oid Instance(uint column, ReadOnlySpan<byte> engineId, string userName)
    {
        ArgumentNullException.ThrowIfNull(userName);
        byte[] name = System.Text.Encoding.UTF8.GetBytes(userName);
        var arcs = new List<uint>(UserEntry.Length + 3 + engineId.Length + name.Length);
        foreach (uint arc in UserEntry) arcs.Add(arc);
        arcs.Add(column);
        arcs.Add((uint)engineId.Length);
        foreach (byte octet in engineId) arcs.Add(octet);
        arcs.Add((uint)name.Length);
        foreach (byte octet in name) arcs.Add(octet);
        return new Oid([.. arcs]);
    }

    /// <summary>Read a <c>usmUserEntry</c> instance back into its column, engine ID and user name.</summary>
    /// <param name="instance">The instance OID.</param>
    /// <param name="column">The column.</param>
    /// <param name="engineId">The engine ID index.</param>
    /// <param name="userName">The user name index.</param>
    public static bool TryParseInstance(Oid instance, out uint column, out byte[] engineId, out string userName)
    {
        (column, engineId, userName) = (0, [], string.Empty);
        if (!instance.StartsWith(UserEntry) || instance.Length < UserEntry.Length + 3) return false;
        int at = UserEntry.Length;
        column = instance[at++];
        if (!TryOctets(instance, ref at, out byte[]? engine) || !TryOctets(instance, ref at, out byte[]? name) || at != instance.Length) return false;
        engineId = engine;
        try { userName = new System.Text.UTF8Encoding(false, true).GetString(name); }
        catch (System.Text.DecoderFallbackException) { return false; }
        return true;
    }

    private static bool TryOctets(Oid instance, ref int at, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? octets)
    {
        octets = null;
        if (at >= instance.Length) return false;
        uint length = instance[at++];
        if (length > 255 || at + length > instance.Length) return false;
        octets = new byte[length];
        for (int i = 0; i < length; i++)
        {
            if (instance[at] > 255) return false;
            octets[i] = (byte)instance[at++];
        }

        return true;
    }

    // RFC 3414 §5: temp = oldKey; for each hash-sized segment, temp = H(temp || random), out = temp XOR in. The last
    // segment takes as many octets of temp as remain.
    private static void Mask(AuthProtocol protocol, ReadOnlySpan<byte> oldKey, ReadOnlySpan<byte> random, ReadOnlySpan<byte> input, Span<byte> output)
    {
        using var hash = IncrementalHash.CreateHash(UsmCrypto.HashOf(protocol));
        byte[] temp = oldKey.ToArray();
        try
        {
            for (int at = 0; at < input.Length; at += temp.Length)
            {
                hash.AppendData(temp);
                hash.AppendData(random);
                CryptographicOperations.ZeroMemory(temp);
                temp = hash.GetHashAndReset();
                int take = Math.Min(temp.Length, input.Length - at);
                for (int i = 0; i < take; i++) output[at + i] = (byte)(temp[i] ^ input[at + i]);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(temp);
        }
    }
}
